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

    internal static bool HasLanguage(string code)
    {
        if (code == "de") return true; // Neutral resources are part of the executable.
        var language = CultureInfo.GetCultureInfo(code);
        return Strings.GetResourceSet(language, true, false) != null &&
            Actions.GetResourceSet(language, true, false) != null;
    }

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
    internal static AppLanguage Language { get; private set; } = LanguageCatalog.Current.Resolve(UiLanguage.Auto, CultureInfo.CurrentUICulture);
    public static CultureInfo Culture => Language.Culture;
    static string[] Units = TextExtension.T("SizeUnits").Split('|');

    internal static void SetLanguage(AppLanguage language)
    {
        Language = language;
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

    // Nur Originalzeichen prüfen. Die für die Leserichtung ergänzten Marken sind kein Teil des Dateinamens.
    static readonly System.Buffers.SearchValues<char> Hidden = System.Buffers.SearchValues.Create(
        "\u00AD\u061C\u180E\u200B\u200C\u200D\u200E\u200F\u2028\u2029\u202A\u202B\u202C\u202D\u202E" +
        "\u2060\u2061\u2062\u2063\u2064\u2066\u2067\u2068\u2069\u206A\u206B\u206C\u206D\u206E\u206F\uFEFF");

    internal static string FileLabel(string text) => FileLabel(text, out _);

    internal static string FileLabel(string text, out bool hasHidden, bool isolate = true)
    {
        hasHidden = false;
        var chars = text.AsSpan();
        if (System.Text.Ascii.IsValid(chars)) return text;

        bool rtl = isolate && HasRtl(chars);
        if (!rtl && !chars.ContainsAny(Hidden)) return text;

        const char leftToRight = '\u200E';
        var label = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (Hidden.Contains(c) && !IsJoining(text, i))
            {
                // In Windows-Dateinamen sind < und > nicht zulässig. Die Markierung ist damit eindeutig.
                if (rtl) label.Append(leftToRight);
                label.Append($"<U+{(int)c:X4}>");
                if (rtl) label.Append(leftToRight);
                hasHidden = true;
                continue;
            }

            // An neutralen Zeichen kann WPF benachbarte RTL-Ordner zusammenziehen.
            bool separator = c is '\\' or '/' or '.' or '-';
            if (rtl && (separator || c is '(' or '[')) label.Append(leftToRight);
            label.Append(c);
            if (rtl && (separator || c is ')' or ']')) label.Append(leftToRight);
        }
        return label.ToString();
    }

    static bool HasRtl(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
            if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC') return true;
        return false;
    }

    // Verbindungszeichen innerhalb von Schriften wie Persisch und von Emoji-Folgen beibehalten.
    static bool IsJoining(string text, int i) =>
        text[i] is '\u200C' or '\u200D' && i > 0 && i + 1 < text.Length &&
        CanJoin(text[i - 1]) && CanJoin(text[i + 1]);

    static bool CanJoin(char c) =>
        char.IsSurrogate(c) || c is '\uFE0F' or (>= '\u2300' and <= '\u27FF') ||
        c >= '\u0590' && (char.IsLetter(c) || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark);

    internal static string Files(long count) => count switch
    {
        0 => TextExtension.T("ZeroFile"),
        1 => TextExtension.T("OneFile"),
        2 or 3 or 4 when Language.Profile == UiLanguage.Czech => TextExtension.T("FileCountFew", count),
        _ when Language.Profile == UiLanguage.Romanian && count % 100 is >= 1 and <= 19
            => TextExtension.T("FileCountFew", count),
        _ when Language.Profile is UiLanguage.Ukrainian or UiLanguage.Russian && count % 10 == 1 && count % 100 != 11
            => TextExtension.T("FileCountOne", count),
        _ when Language.Profile is UiLanguage.Polish or UiLanguage.Ukrainian or UiLanguage.Russian &&
            count % 10 is >= 2 and <= 4 && count % 100 is not (>= 12 and <= 14)
            => TextExtension.T("FileCountFew", count),
        _ => TextExtension.T("FileCount", count)
    };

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

    static WindowsFile SystemFile(Row row) => row.IsGroup || row.Page != null
        ? WindowsFile.None : RecycleTarget.Classify(row.FullPath, row.IsFolder);

    internal static string? Protection(Row row)
    {
        if (RecycleTarget.IsRecyclePath(row.FullPath)) return TextExtension.T("ErrorProtected");
        string? key = SystemFile(row) switch
        {
            WindowsFile.PageFile => "SystemPageFile",
            WindowsFile.Hibernate => "SystemHibernate",
            WindowsFile.SwapFile => "SystemSwapFile",
            WindowsFile.Boot => "SystemBoot",
            WindowsFile.Registry => "SystemRegistry",
            _ => null
        };
        return key == null ? null : TextExtension.T("ErrorSystemProtected") + " " + TextExtension.T(key);
    }

    static string PageOwner(PageInfo page, string groupName)
    {
        if (page.Parent.StartsWith('\0')) return groupName.Length > 0 ? FileLabel(groupName) : TextExtension.T("PageGroup");
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(page.Parent));
        return FileLabel(name.Length == 0 ? page.Parent : name);
    }

    static string PageNumber(PageInfo page) => TextExtension.T("PageNumber",
        page.Offset / PageInfo.Limit + 1, (page.Total - 1) / PageInfo.Limit + 1);

    static string PageRange(PageInfo page) => TextExtension.T(page.FilesOnly ? "PageFiles" : "PageEntries",
        page.Offset + 1, page.End, page.Total);

    static string PageDescription(PageInfo page, string groupName)
    {
        var path = FileLabel(page.Parent.TrimStart('\0'));
        if (page.Parent.StartsWith('\0')) path += " · " + PageOwner(page, groupName);
        var others = TextExtension.T("Others", page.Total - (page.End - page.Offset), Size(page.OtherBytes));
        return $"{path}\n{PageNumber(page)} · {PageRange(page)}\n{others}";
    }

    internal static string? AllocationHint(Row row) => row.AllocatedTo is not { } path ? null :
        row.FullPath == path ? TextExtension.T("LinkOwner") : TextExtension.T("AllocatedTo", FileLabel(path));

    static string RowStatus(Row row)
    {
        if (row.Page != null) return "";
        var status = row.UnknownAllocation ? "—" : $"{Size(row.Bytes)}, {TextExtension.T("Share")} {Share(row.Fraction)}";
        if (row.IsAllocated) status = TextExtension.T("DiskSpace") + " " + status;
        if (AllocationHint(row) is { } hint) status += ", " + hint;
        if (row.IsFolder) status += ", " + Files(row.FileCount);
        if (row.Skipped > 0) status += ", " + TextExtension.T("Ignored", row.Skipped);
        if (row.HasChildren) status = TextExtension.T(row.Expanded ? "TreeExpanded" : "TreeCollapsed") + ", " + status;
        if (row.Depth > 0) status = TextExtension.T("TreeLevel", row.Depth + 1) + ", " + status;
        var kind = TextExtension.T(row.IsGroup ? "PageGroup" : row.IsFolder ? "Folder" : "MapFile");
        return kind + ", " + status;
    }

    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not Row row) return DependencyProperty.UnsetValue;
        return parameter switch
        {
            "itemStatus" => RowStatus(row),
            "compactIndent" => new Thickness(5 + Math.Min(6, row.Depth) * 9, 0, 0, 0),
            "indent" => new Thickness(6 + Math.Min(8, row.Depth) * 18, 0, 0, 0),
            "toggle" => row.Expanded ? "\uE70D" : "\uE76C",
            "protected" => SystemFile(row) != WindowsFile.None,
            "path" or "range" when Protection(row) is string reason => FileLabel(row.FullPath) + "\n" + reason,
            "pageOwner" when row.Page is { } p => PageOwner(p, row.Name),
            "pageNumber" when row.Page is { } p => PageNumber(p),
            "pageRange" when row.Page is { } p => PageRange(p),
            "range" when row.Page is { } p => PageDescription(p, row.Name),
            "name" or "path" or "range" when row.IsGroup => Language.Profile is UiLanguage.Arabic or UiLanguage.Czech or UiLanguage.Romanian or UiLanguage.Polish or UiLanguage.Ukrainian or UiLanguage.Russian
                ? $"{FileLabel(row.Name)}: {row.FileCount.ToString("N0", Culture)}"
                : $"{row.FileCount.ToString("N0", Culture)} {FileLabel(row.Name)}",
            "band" => Band(row.Fraction),
            "bytes" or "share" when row.UnknownAllocation => "—",
            "bytes" => Size(row.Bytes),
            "files" => row.IsFolder || row.IsGroup ? row.FileCount.ToString("N0", Culture) : "—",
            "skipped" => row.IsFolder ? row.Skipped.ToString("N0", Culture) : "—",
            "share" => Share(row.Fraction),
            "parent" => FileLabel(Path.GetDirectoryName(row.FullPath) ?? ""),
            "path" => FileLabel(row.FullPath) + (row.Skipped > 0 ? "\n" + TextExtension.T("Ignored", row.Skipped) : ""),
            _ => FileLabel(row.Name)
        };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

internal enum Scheme { Auto, Light, Dark }

internal enum UiLanguage { Auto, German, English, French, Spanish, PortugueseBR, Italian, Dutch, Polish, Ukrainian, Turkish, Russian, Swedish, Czech, Romanian, Greek, Indonesian, Malay, Vietnamese, Thai, Japanese, Korean, SimpChinese, TradChinese, Arabic, Hebrew }

internal record Preferences(Scheme Theme = Scheme.Auto, int Zoom = 100, UiLanguage Language = UiLanguage.Auto, string? Columns = null,
    long GroupBelow = 0, bool ReadOnly = false)
{
    internal static readonly Dictionary<string, long> GroupSizes = new()
    {
        ["GroupOff"] = 0, ["Group100K"] = 100 * 1024, ["Group1M"] = 1 << 20,
        ["Group10M"] = 10 << 20, ["Group100M"] = 100 << 20
    };

    internal string GroupOption => GroupSizes.Single(s => s.Value == GroupBelow).Key;

    internal static string DefaultFile(bool official) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), official ? "Platzblick" : "Platzblick.Dev", "Anzeige.txt");

    internal static Preferences Read(string file)
    {
        try
        {
            using var profileLock = LockProfile(file + ".lock", allowReadWithoutLock: true);
            return ReadProfile(file);
        }
        catch (DirectoryNotFoundException) { return new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ReadOnly: true); }
    }

    static Preferences ReadProfile(string file)
    {
        try
        {
            using var reader = File.OpenText(file);
            bool themeValid = Enum.TryParse<Scheme>(reader.ReadLine(), out var mode) && Enum.IsDefined(mode);
            bool zoomValid = int.TryParse(reader.ReadLine(), out var zoom) && zoom is >= 90 and <= 160;
            var language = LanguageCatalog.Current.ReadProfile(reader.ReadLine());
            string? columns = reader.ReadLine();
            long group = GroupSizes.GetValueOrDefault(reader.ReadLine() ?? "");
            // Alte Profile enden vor Zeile sechs. Auch bei defekten Anzeigewerten die Sperre beachten.
            bool readOnly = !string.IsNullOrEmpty(reader.ReadLine());
            if (!themeValid || !zoomValid) return new(ReadOnly: readOnly);
            return new(mode, zoom, language,
                ColumnSpec.Encode(ColumnSpec.Decode(columns)), group, readOnly);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        return new();
    }

    internal bool Save(string file) => Edit(file, _ => this);

    internal static bool Edit(string file, Func<Preferences, Preferences> edit)
    {
        try
        {
            file = Path.GetFullPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var profileLock = LockProfile(file + ".lock");
            var next = edit(ReadProfile(file));
            string temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                var lines = new List<string> { next.Theme.ToString(), next.Zoom.ToString(CultureInfo.InvariantCulture), next.Language.ToString() };
                if (next.Columns != null || next.GroupBelow > 0 || next.ReadOnly) lines.Add(next.Columns ?? "");
                if (next.GroupBelow > 0 || next.ReadOnly) lines.Add(next.GroupOption);
                if (next.ReadOnly) lines.Add("ReadOnly");
                File.WriteAllLines(temp, lines);
                File.Move(temp, file, overwrite: true);
                return true;
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // Unter Windows kann auch ein offener Leser den Austausch der Profildatei verhindern.
    internal static FileStream? LockProfile(string file, bool allowReadWithoutLock = false)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        long start = Environment.TickCount64;
        while (true)
        {
            try { return File.Open(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (UnauthorizedAccessException) when (allowReadWithoutLock) { return null; }
            catch (IOException e) when (e.HResult == sharingViolation && Environment.TickCount64 - start < 2000)
            {
                Thread.Sleep(20);
            }
        }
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

    internal sealed record Contrast(Color Canvas, Color Text, Color Highlight, Color HighlightText)
    {
        internal static Contrast? Current => SystemParameters.HighContrast
            ? new(SystemColors.WindowColor, SystemColors.WindowTextColor,
                SystemColors.HighlightColor, SystemColors.HighlightTextColor)
            : null;

        // A selected row has several text and icon brushes. Keep the system ink
        // and tint its background instead of placing it directly on Highlight.
        Color Tint(int percent)
        {
            byte Mix(byte back, byte front) => (byte)((back * (100 - percent) + front * percent) / 100);
            return Color.FromRgb(Mix(Canvas.R, Text.R), Mix(Canvas.G, Text.G), Mix(Canvas.B, Text.B));
        }

        internal Color For(string key) => key switch
        {
            "Surface" or "Bar" or "Track" => Canvas,
            "Primary" or "Danger" => Highlight,
            "OnPrimary" => HighlightText,
            "Hover" => Tint(9),
            "Selected" => Tint(16),
            "QuietLine" => Tint(38),
            "Line" => Tint(60),
            "ButtonHover" or "ButtonPressed" => Colors.Transparent,
            _ => Text
        };
    }

    internal static void Apply(Window window, bool dark, Contrast? contrast)
    {
        void Color(string name, string light, string night)
        {
            var brush = new SolidColorBrush(contrast?.For(name) ?? (Color)ColorConverter.ConvertFromString(dark ? night : light));
            brush.Freeze();
            window.Resources[name] = brush;
        }

        window.Resources["ColorMode"] = contrast == null ? "Standard" : "Contrast";
        Color("Danger", "#B42636", "#B42636");
        Color("FolderBack", "#D79417", "#D79417");
        Color("FolderFront", "#FFC757", "#FFC757");
        Color("ButtonHover", "#17658AC0", "#17658AC0");
        Color("ButtonPressed", "#43658AC0", "#43658AC0");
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
        if (contrast != null)
            dark = 299 * contrast.Canvas.R + 587 * contrast.Canvas.G + 114 * contrast.Canvas.B < 128000;
        int enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle, 20, ref enabled, sizeof(int));
    }
}
