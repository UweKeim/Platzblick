using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task FolderRefreshTests(string temp)
    {
        const string output = "artifacts/screenshots/refresh";
        var root = Directory.CreateDirectory(Path.Join(temp, "Ordner neu einlesen")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var other = Directory.CreateDirectory(Path.Join(root, "Fotos alt")).FullName;
        var file = Path.Join(root, "Plan.pdf");
        File.WriteAllBytes(file, [1]);
        var outside = Path.Join(other, "Skizze");
        File.WriteAllBytes(outside, [1, 2]);
        await Task.Run(() =>
        {
            for (int i = 0; i < 165; i++)
            {
                string child = Directory.CreateDirectory(Path.Join(folder, $"Reise {i:D3}")).FullName;
                File.WriteAllBytes(Path.Join(child, "Bild"), [1]);
            }
        });

        bool low = false;
        var profile = Path.Join(temp, "Refresh.txt");
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false, MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var rows = w.Rows;
        Row Find(string path) => rows.Items.Cast<Row>().Single(r => r.FullPath == path);
        MenuItem ActionFor(string path)
        {
            rows.SelectedItem = Find(path);
            Check(w.PrepareRowMenu(), "Ordnermenü");
            var menu = rows.ContextMenu!;
            Check(menu.Items.OfType<Separator>().Count() == 2, "Gruppierung der Ordneraktionen");
            return menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T("RefreshFolder")));
        }
        async Task MenuShot(string name)
        {
            var menu = rows.ContextMenu!;
            menu.PlacementTarget = rows;
            menu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(menu.IsOpen && menu.IsVisible, "Kontextmenü geöffnet");
            var commandItem = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T("RefreshFolder")));
            var key = Child<TextBlock>(commandItem, "Shortcut")!;
            Check(key.Text == commandItem.InputGestureText && key.FontSize == commandItem.FontSize &&
                key.ActualWidth + 26 < commandItem.ActualWidth && menu.ActualWidth <= w.ActualWidth,
                "Tastenkürzel folgt der Menüschrift und passt ins Fenster");
            Snapshot(menu, name, 1, output);
            menu.IsOpen = false;
        }
        async Task Completed(long after, RefreshStatus status)
        {
            await Until(() => w.Current?.Refresh is { } result && result.Id > after && result.Status == status &&
                w.Compare.IsEnabled, "Ordneraktualisierung " + status);
        }

        await Until(() => w.Current is { Scanning: false, Watching: true } && rows.Items.Count == 3, "Drei Einträge");
        var worker = w.WorkerId;
        var binding = rows.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.F5 && b.Modifiers == ModifierKeys.Shift);
        var command = (RoutedCommand)binding.Command;
        rows.SelectedItem = Find(file);
        Check(w.PrepareRowMenu() && !command.CanExecute(null, rows) &&
            !rows.ContextMenu!.Items.OfType<MenuItem>().Any(item => Equals(item.Header, TextExtension.T("RefreshFolder"))),
            "Keine Teilaktualisierung für Dateien");
        var stale = ActionFor(folder);
        rows.SelectedItem = Find(other);
        Choose(stale);
        Check(w.Compare.IsEnabled, "Veraltetes Menü ignorieren");
        w.Toggle(Find(other));
        await Until(() => Find(other).Expanded, "Nachbar öffnen");
        w.Toggle(Find(folder));
        await Until(() => Find(folder).Expanded, "Teilbaum öffnen");
        rows.SelectedItem = rows.Items.Cast<Row>().Single(r => r.Page != null);
        Check(!command.CanExecute(null, rows) && !w.PrepareRowMenu(), "Keine Aktion für Seitenkopf");
        Check(KeyDown(rows, Key.Right), "Zweite Seite öffnen");
        await Until(() => rows.Items.Cast<Row>().Any(r => r.Page?.Offset == 100), "Zweite Seite");
        rows.SelectedIndex = 43;
        rows.ScrollIntoView(rows.SelectedItem);
        var scroll = Child<ScrollViewer>(rows, "")!;
        await Until(() => scroll.VerticalOffset > 0, "In die Liste scrollen");
        double offset = scroll.VerticalOffset;
        string selected = ((Row)rows.SelectedItem).FullPath;
        Check(command.CanExecute(null, rows), "Tastaturaktion für Teilbaum");
        command.Execute(null, rows);
        Check(w.Status.Text.Contains(Path.GetFileName(selected)) && !command.CanExecute(null, rows) && !w.Compare.IsEnabled,
            "Sofortige Rückmeldung und keine zweite Anforderung");
        await Completed(0, RefreshStatus.Complete);
        Check(w.WorkerId == worker && (rows.SelectedItem as Row)?.FullPath == selected &&
            Math.Abs(scroll.VerticalOffset - offset) < 2 && Find(other).Expanded && Find(folder).Expanded &&
            rows.Items.Cast<Row>().Any(r => r.Page?.Offset == 100), "Ansicht nach Tastaturbefehl unverändert");
        long first = w.Current!.Refresh!.Id;
        w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
        var action = ActionFor(folder);
        Check(action.IsEnabled && action.InputGestureText == "Umschalt+F5", "Deutsches Tastenkürzel");
        await MenuShot("Ordner");
        Choose(action);
        Choose(action);
        void StatusShot(string name)
        {
            var bar = (Border)((DockPanel)w.Status.Parent).Parent;
            bar.UpdateLayout();
            Snapshot(bar, name, w.Scale.ScaleX, output);
        }
        StatusShot("Start");
        Check(!ActionFor(other).IsEnabled, "Paralleler Menüaufruf gesperrt");
        w.Search.Text = "Fo";
        w.Search.Text = "Fotos";
        Press(w.ByName);
        await Completed(first, RefreshStatus.Complete);
        await Until(() => w.Count.Text == "2 Treffer" && rows.Items.Count == 2, "Suche nach Auftrag");
        Check(w.Current!.Refresh!.Id == first + 1 && w.WorkerId == worker && w.Status.Text.Contains("Fotos"),
            "Schnelle Suche und Sortierung wiederholen den Auftrag nicht");
        StatusShot("Abschluss");
        long second = w.Current.Refresh.Id;
        var missing = Path.Join(folder, "Platzhalter");
        File.WriteAllBytes(missing, [1]);
        File.SetAttributes(missing, FileAttributes.Offline);
        await Until(() => Find(folder).Skipped == 1, "Platzhalter wird ausgelassen");
        Choose(ActionFor(folder));
        await Completed(second, RefreshStatus.Partial);
        Check(w.Status.Text.Contains("übersprungen") && w.Search.Text == "Fotos" &&
            (rows.SelectedItem as Row)?.FullPath == folder && w.Current!.Root.Skipped == 1, "Teilergebnis in der Suche");
        StatusShot("Teilweise");
        File.SetAttributes(missing, FileAttributes.Normal);
        await Until(() => Find(folder).Skipped == 0, "Überwachung nach Teilaktualisierung");
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        foreach (var (language, theme, name) in new[]
        {
            (UiLanguage.German, Scheme.Light, "Hell-160"),
            (UiLanguage.English, Scheme.Light, "Light-160")
        })
        {
            w.Apply(new(theme, 160, language));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ActionFor(folder);
            await MenuShot(name);
        }
        w.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var english = ActionFor(folder);
        Check(english.Header.Equals("Refresh folder") && english.InputGestureText == "Shift+F5", "English menu");
        await MenuShot("Folder");
        long third = w.Current!.Refresh!.Id;
        Choose(english);
        Check(w.Status.Text.Contains("Refreshing") && w.Status.Text.Contains("Fotos"), "English progress");
        await Task.WhenAll(File.WriteAllBytesAsync(outside, [1, 2, 3, 4]),
            File.WriteAllBytesAsync(Path.Join(folder, "Reise 000", "Bild"), new byte[25]));
        await Completed(third, RefreshStatus.Complete);
        await Until(() => w.Current!.Root.Bytes == 195 && Find(other).Bytes == 4 && Find(folder).Bytes == 190,
            "Parallele Änderungen innerhalb und außerhalb");
        Check(w.Status.Text.Contains("Refreshed") && w.Current!.Root.FileCount == 168 &&
            Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length) == 195,
            "Gesamtsumme und Dateizahl");
        Choose(ActionFor(folder));
        w.Stop();
        Check(!ActionFor(folder).IsEnabled && !command.CanExecute(null, rows), "Nach Abbruch deaktiviert");
        await Until(() => w.Status.Text == TextExtension.T("Incomplete"), "Angehalten statt alter Rückmeldung");
        Check(KeyDown(rows, Key.F5), "F5 verarbeitet");
        await Until(() => w.WorkerId != worker && w.Current is { Scanning: false, Watching: true, Refresh: null } &&
            rows.Items.Count == 3 && w.Search.Text == "", "F5 liest ganzes Ziel neu");
        Choose(ActionFor(folder));
        w.Start(other);
        await Until(() => w.Current is { Scanning: false, Watching: true, Refresh: null } && rows.Items.Count == 1 &&
            w.Current.Root.Name == other, "Zielwechsel");
        Check(w.Status.Text == TextExtension.T("Live") && w.Current!.Root.Bytes == 4, "Keine alte Rückmeldung");
        w.Start(root);
        await Until(() => w.Current is { Scanning: false, Watching: true } && rows.Items.Count == 3, "Erneuter Scan");
        Choose(ActionFor(folder));
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze");
        Check(!command.CanExecute(null, rows) && w.Status.Text.Contains("low memory"), "Speicherhinweis statt Erfolg");
        w.Close();
        await w.Saving;
        Console.WriteLine("Teilaktualisierung, Tastatur, Status, Teilfehler, Suche, parallele Änderungen, F5 und Zielwechsel geprüft.");
    }
}
