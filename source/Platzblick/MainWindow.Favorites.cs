using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static Platzblick.TextExtension;

namespace Platzblick;

internal static class Favorites
{
    const int Capacity = 8;
    static readonly UTF8Encoding Utf8 = new(false, true);

    static bool Valid(string path) => path.Length is > 0 and <= 32767 &&
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\?\") && !path.StartsWith(@"\\.\") &&
        !path.Any(char.IsControl) && WindowInstances.Normalize(path) == path;

    internal static string[]? Read(string profile)
    {
        try
        {
            using var stream = File.Open(profile + ".favorites", FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1024 * 1024) return null;
            using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false);
            var paths = new List<string>();
            while (reader.ReadLine() is { } path)
            {
                if (paths.Count == Capacity || !Valid(path) || paths.Contains(path)) return null;
                paths.Add(path);
            }
            return paths.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string Edit(string profile, string path, bool pin)
    {
        try
        {
            path = WindowInstances.Normalize(path);
            if (!Valid(path)) return "PinError";
            var file = profile + ".favorites";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            using var guard = Preferences.LockProfile(file + ".lock");
            var list = Read(profile)?.ToList();
            if (list == null) return "PinError";
            string result = pin ? "FolderPinned" : "FolderUnpinned";
            if (list.Contains(path) == pin) return result;
            if (pin && list.Count == Capacity) return "PinLimit";
            if (pin) list.Add(path);
            else list.Remove(path);
            string temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllLines(temp, list, Utf8);
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return "PinError"; }
    }
}

public partial class MainWindow
{
    async void PinFolder(string path, bool pin)
    {
        var previous = Saving;
        string result = "PinError";
        Saving = Task.Run(async () =>
        {
            await previous;
            result = Favorites.Edit(settingsFile, path, pin);
            return result is "FolderPinned" or "FolderUnpinned";
        });
        bool saved = await Saving;
        if (!closed) Notify(T(result), !saved);
    }

    async void DriveMenu(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Drives);
        menu.MaxHeight = Math.Max(200, Math.Min(ActualHeight, SystemParameters.WorkArea.Height * .7));
        string current = target;
        var pendingSave = Saving;
        var paths = await Task.Run(async () => { await pendingSave; return Favorites.Read(settingsFile); });
        if (closed || Drives.ContextMenu != menu || target != current || !Drives.IsEnabled) return;
        menu.Resources[MenuItem.SeparatorStyleKey] = FindResource("MenuSeparator");
        if (paths == null) AddItem(menu, T("PinError"), () => { }).IsEnabled = false;
        else
        {
            foreach (string path in paths)
            {
                string label = Display.FileLabel(path);
                var item = AddItem(menu, label, () => Start(path), path == current, "\uE735");
                item.Header = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = Math.Min(520 * Scale.ScaleX, ActualWidth * .65), FlowDirection = FlowDirection.LeftToRight };
                item.ToolTip = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 540,
                    FlowDirection = FlowDirection.LeftToRight };
                AutomationProperties.SetName(item, label);
            }
            bool pinned = paths.Contains(current);
            if (current.Length > 0)
                AddItem(menu, T(pinned ? "UnpinCurrent" : "PinCurrent"), () => PinFolder(current, !pinned),
                    icon: pinned ? "\uE77A" : "\uE718").ToolTip = Display.FileLabel(current);
        }
        try
        {
            var drives = await Task.Run(Directory.GetLogicalDrives);
            var unpinned = drives.Except(paths ?? [], StringComparer.OrdinalIgnoreCase).ToArray();
            if (menu.Items.Count > 0 && unpinned.Length > 0) menu.Items.Add(new Separator());
            foreach (var drive in unpinned)
                AddItem(menu, drive, () => Start(drive), drive == current, "\uEDA2");
        }
        catch (IOException) { Notify(T("NoDrives")); }
        if (!closed && Drives.ContextMenu == menu && target == current && Drives.IsEnabled)
            menu.IsOpen = true;
    }
}
