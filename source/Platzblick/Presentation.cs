using System.Collections;
using System.Globalization;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Platzblick.Core;

namespace Platzblick;

internal static class TextExtension
{
    internal static readonly ResourceManager Strings = new("Platzblick.Strings", typeof(Bootstrap).Assembly);
    private static readonly ResourceManager Actions = new("Platzblick.Actions", typeof(Bootstrap).Assembly);

    internal static void LoadTexts(ResourceDictionary resources)
    {
        foreach (var source in new[] { Strings, Actions })
            foreach (DictionaryEntry item in source.GetResourceSet(Display.Culture, true, true)!)
                resources["Text." + item.Key] = item.Value;
    }

    public static string T(string key) => Strings.GetString(key, Display.Culture) ??
        Actions.GetString(key, Display.Culture) ?? throw new ArgumentException(key);

    public static string T(string key, params object[] args) => string.Format(Display.Culture, T(key), args);
}

public class Display : IValueConverter
{
    public static CultureInfo Culture { get; private set; } = Resolve(UiLanguage.Auto, CultureInfo.CurrentUICulture);
    static string[] Units = TextExtension.T("SizeUnits").Split('|');

    internal static CultureInfo Resolve(UiLanguage language, CultureInfo system) =>
        CultureInfo.GetCultureInfo(language == UiLanguage.German ||
            language == UiLanguage.Auto && system.TwoLetterISOLanguageName == "de" ? "de-DE" : "en-US");

    internal static void SetCulture(CultureInfo culture)
    {
        Culture = culture;
        Units = TextExtension.T("SizeUnits").Split('|');
    }

    internal static string Error(Exception ex)
    {
        // Die Dateisystem-API des Kerns liefert deutsche Fehlermeldungen.
        foreach (DictionaryEntry entry in TextExtension.Strings.GetResourceSet(CultureInfo.InvariantCulture, true, false)!)
        {
            string key = (string)entry.Key;
            if (key.StartsWith("Error", StringComparison.Ordinal) && ex.Message == (string?)entry.Value)
                return TextExtension.T(key);
        }
        return TextExtension.T(ex switch
        {
            UnauthorizedAccessException => "ErrorAccess",
            FileNotFoundException or DirectoryNotFoundException => "ErrorRemoved",
            _ => "ErrorFallback"
        });
    }

    internal static string Size(long bytes)
    {
        if (bytes == 1) return TextExtension.T("OneByte");
        double n = bytes;
        int i = 0;
        while (n >= 1024 && i < Units.Length - 1) { n /= 1024; i++; }
        return n.ToString(i == 0 ? "N0" : "N1", Culture) + " " + Units[i];
    }

    internal static string Share(double fraction) =>
        fraction is > 0 and < .001 ? "< " + .001.ToString("P1", Culture) : fraction.ToString("P1", Culture);

    internal static string Band(double fraction) => fraction >= .5 ? "Hot" : fraction >= .2 ? "Warm" : "Fill";

    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not Row row) return DependencyProperty.UnsetValue;
        return parameter switch
        {
            "compactIndent" => new Thickness(5 + Math.Min(6, row.Depth) * 9, 0, 0, 0),
            "pageIndent" => new Thickness(6 + Math.Min(3, row.Depth) * 9, 0, 0, 0),
            "indent" => new Thickness(6 + Math.Min(8, row.Depth) * 18, 0, 0, 0),
            "toggle" => row.Expanded ? "\uE70D" : "\uE76C",
            "range" when row.Page is { } p => TextExtension.T(p.FilesOnly ? "FileRange" : "EntryRange", p.Offset + 1, p.End, p.Total),
            "others" when row.Page is { } p => TextExtension.T("Others", p.Total - (p.End - p.Offset), Size(p.OtherBytes)),
            "band" => Band(row.Fraction),
            "bytes" => Size(row.Bytes),
            "files" => row.IsFolder ? row.FileCount.ToString("N0", Culture) : "—",
            "share" => Share(row.Fraction),
            "parent" => Path.GetDirectoryName(row.FullPath) ?? "",
            "path" => row.FullPath + (row.Skipped > 0 ? "\n" + TextExtension.T("Ignored", row.Skipped) : ""),
            _ => row.Name
        };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

internal enum Scheme { Auto, Light, Dark }

internal enum UiLanguage { Auto, German, English }

internal record Preferences(Scheme Theme = Scheme.Auto, int Zoom = 100, UiLanguage Language = UiLanguage.Auto)
{
    internal static string DefaultFile(bool official) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), official ? "Platzblick" : "Platzblick.Dev", "Anzeige.txt");

    internal static Preferences Read(string file)
    {
        try
        {
            var lines = File.ReadAllLines(file);
            if (lines is [var theme, var size, ..] &&
                Enum.TryParse<Scheme>(theme, out var mode) && Enum.IsDefined(mode) &&
                int.TryParse(size, out var zoom) && zoom is >= 90 and <= 160)
                return new(mode, zoom, lines.Length >= 3 && Enum.TryParse<UiLanguage>(lines[2], out var language)
                    && Enum.IsDefined(language) ? language : UiLanguage.Auto);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new();
    }

    internal bool Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllLines(file, [Theme.ToString(), Zoom.ToString(CultureInfo.InvariantCulture), Language.ToString()]);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

static class Palette
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int length);

    internal static bool IsDark(Scheme choice) => choice == Scheme.Dark ||
        (choice == Scheme.Auto && Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0);

    internal static void Apply(Window window, bool dark)
    {
        void Color(string name, string light, string night)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
            brush.Freeze();
            window.Resources[name] = brush;
        }

        Color("OnPrimary", "#FFFFFF", "#FFFFFF");
        Color("Surface", "#FFFFFF", "#1B1F27");
        Color("Bar", "#F5F7FA", "#232933");
        Color("Ink", "#19283C", "#EDF2FC");
        Color("Muted", "#536478", "#B6C2D3");
        Color("Line", "#DCE3EB", "#37404C");
        Color("QuietLine", "#EDF0F4", "#2B323D");
        Color("Hover", "#EBF2FA", "#303C4D");
        Color("Selected", "#DDEBFF", "#233F65");
        Color("Focus", "#165CC8", "#87B9FC");
        Color("Primary", "#1B5CBD", "#245DB6");
        Color("Fill", "#2975D9", "#65A8FF");
        Color("Hot", "#CB3943", "#FF7878");
        Color("Warm", "#C36408", "#FFAE56");
        Color("Track", "#E6EDF6", "#374252");
        Color("Live", "#108665", "#58CEAD");
        Color("Caution", "#995100", "#F4BD6F");
        Color("Page", "#657B96", "#9CB1CC");
        int enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle, 20, ref enabled, sizeof(int));
    }
}
