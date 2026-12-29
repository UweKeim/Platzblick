using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static T? Child<T>(DependencyObject? element, string name) where T : FrameworkElement
    {
        if (element == null) return null;
        if (element is T found && found.Name == name) return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (Child<T>(VisualTreeHelper.GetChild(element, i), name) is { } result) return result;
        return null;
    }

    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static async Task WhileScanning(string temp, string folder, long after = 0)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var window = Open(Path.GetPathRoot(path)!, Path.Join(temp, "prefs"));
        var chain = new Stack<string>();
        for (DirectoryInfo? step = new(path); step?.Parent != null; step = step.Parent) chain.Push(step.FullName);
        while (chain.TryPop(out var part))
        {
            Row? Target() => window.Rows.Items.Cast<Row>().FirstOrDefault(row => row.FullPath == part);
            await Until(() => Target()?.HasChildren == true, "Ordner im laufenden Scan", TimeSpan.FromMinutes(8));
            if (part == path && after > 0)
                await Until(() => window.Current!.Root.FileCount >= after || !window.Current.Scanning, "Erfasste Dateien", TimeSpan.FromMinutes(12));
            var row = Target()!;
            window.Rows.SelectedItem = row;
            window.Rows.ScrollIntoView(row);
            Button? Arrow() => Child<Button>(window.Rows.ItemContainerGenerator.ContainerFromItem(Target()!), "Toggle");
            await Until(() => Arrow()?.IsVisible == true, "Winkel");
            var watch = Stopwatch.StartNew();
            Press(Arrow()!);
            await Until(() => Target()?.Expanded == true, "Pfeilklick", TimeSpan.FromSeconds(60));
            var ms = watch.Elapsed.TotalMilliseconds;
            var target = Target()!;
            var children = window.Rows.Items.Cast<Row>().SkipWhile(r => r != target).Skip(1).TakeWhile(r => r.Depth > target.Depth).Count();
            Console.WriteLine($"Tiefe {target.Depth}, {target.FileCount} Dateien, {children} Zeilen, {ms:F1} ms, Scan läuft={window.Current!.Scanning}, bisher {window.Current.Root.FileCount} Dateien.");
            if (part != path) continue;
            Check(children > 0, "Kein Inhalt");
            await Task.Delay(1800);
            Check(Target()?.Expanded == true, "Ordner beim Aktualisieren wieder geschlossen");
        }
        window.Close();
    }
}
