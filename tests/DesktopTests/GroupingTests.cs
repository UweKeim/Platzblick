using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task GroupingTests(string temp)
    {
        const int mb = 1 << 20;
        const string german = "Dateien unter 1 MB", english = "files under 1 MB";
        var root = Directory.CreateDirectory(Path.Join(temp, "Gruppen")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Pläne")).FullName;
        var empty = Path.Join(root, "Leer.txt");
        var small = Path.Join(root, "Skizze.png");
        var large = Path.Join(root, german);
        var single = Path.Join(folder, "Plan.pdf");
        File.WriteAllBytes(empty, []);
        File.WriteAllBytes(small, new byte[mb - 1]);
        File.WriteAllBytes(large, new byte[mb]);
        File.WriteAllBytes(single, [1, 2, 3]);
        var profile = Path.Join(temp, "Gruppen.txt");
        var w = Open(root, profile);
        IEnumerable<Row> Rows() => w.Rows.Items.Cast<Row>();
        Row? Find(string path) => Rows().SingleOrDefault(r => r.FullPath == path);
        Row? Group(string parent) => Rows().SingleOrDefault(r => r.IsGroup && r.GroupParent == parent);
        bool Ready() => w.Current is { Scanning: false, Watching: true } && w.Compare.IsEnabled;
        await Until(() => Ready() && w.Rows.Items.Count == 4, "Ungruppierter Start");
        Check(Rows().All(r => !r.IsGroup) && Find(empty) != null && Find(small) != null, "Gruppierung ab Werk aus");
        var worker = w.WorkerId;
        Choose(MenuCommand(w, "Settings"));
        Check(w.GroupOff.Background == w.Resources["Primary"], "Aus markiert");
        foreach (var (button, bytes) in new[] { (w.Group100K, 100 * 1024), (w.Group10M, 10 * mb),
            (w.Group100M, 100 * mb), (w.Group1M, mb) })
        {
            Press(button);
            Check(await w.Saving && Preferences.Read(profile).GroupBelow == bytes &&
                button.Background == w.Resources["Primary"] && w.GroupOff.Background != button.Background &&
                AutomationProperties.GetItemStatus(button) == TextExtension.T("Selected"), "Schwelle speichern " + bytes);
        }
        Press(w.Back);
        await Until(() => Group(root) is { Expanded: false, FileCount: 2, HasChildren: true, IsFolder: false,
            FullPath: "", Name: german } && w.Rows.Items.Count == 3, "Zwei kleine Dateien zusammengefasst");
        var group = Group(root)!;
        Check(w.WorkerId == worker && group.Bytes == mb - 1 && Find(large)?.Bytes == mb &&
            Rows().Sum(r => r.Bytes) == 2 * mb + 2 && w.Current!.Root.FileCount == 4 &&
            Math.Abs(group.Fraction - (mb - 1.0) / (2 * mb + 2)) < 1e-10, "Grenze, Anteil und Summe ohne neuen Scan");
        w.Close();
        await w.Saving;

        int launches = 0;
        bool low = false;
        w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false, Launch = _ => Interlocked.Increment(ref launches), MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var rows = w.Rows;
        await Until(() => Ready() && Group(root)?.Name == german, "Gespeicherte Schwelle nach Neustart");
        worker = w.WorkerId;
        DependencyObject Container(Row row) => rows.ItemContainerGenerator.ContainerFromItem(row)!;
        var item = Container(Group(root)!);
        Check(Child<TextBlock>(item, "FileName")?.Text == "2 " + german, "Anzahl in der Gruppenzeile");
        Check(AutomationProperties.GetName(item) == "2 " + german, "Zugängliche Gruppenbezeichnung");
        Press(Child<Button>(item, "Toggle")!);
        await Until(() => Group(root)?.Expanded == true && Find(small)?.Depth == 1 && Find(empty)?.Depth == 1,
            "Gruppe per Winkel öffnen");
        Check(rows.SelectedItem as Row == Group(root) && !w.PrepareRowMenu(), "Gruppe ohne Kontextmenü");
        Check(KeyDown(rows, Key.Delete) && !w.RecyclePanel.IsVisible, "Kein Papierkorb für Gruppen");
        ShiftDelete(w);
        Check(!w.RecyclePanel.IsVisible, "Keine endgültige Löschung für Gruppen");
        rows.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent, Source = Container(Group(root)!) });
        await Until(() => Group(root)?.Expanded == false, "Gruppe per Doppelklick schließen");
        Check(KeyDown(rows, Key.Right), "Gruppe per Tastatur öffnen");
        await Until(() => Find(small)?.Depth == 1, "Einzeldatei sichtbar");
        Check(Volatile.Read(ref launches) == 0, "Kein Explorer für Gruppen");
        rows.SelectedItem = Find(small);
        Check(w.PrepareRowMenu() && KeyDown(rows, Key.Delete), "Dateiaktionen in der Gruppe");
        await Until(() => w.ConfirmRecycle.IsEnabled && w.RecyclePath.Text == small, "Löschvorschau der Einzeldatei");
        Press(w.CancelRecycle);
        Check(File.Exists(small), "Einzeldatei erhalten");

        w.Search.Text = "Skizze";
        await Until(() => rows.Items.Count == 1 && Find(small)?.Depth == 0, "Gruppenmitglied in der Suche");
        Press(w.Clear);
        await Until(() => Group(root)?.Expanded == true, "Baum nach Suche");
        rows.SelectedItem = Group(root);
        Press(w.Largest);
        await Until(() => rows.Items.Count == 4 && Find(small) != null && Find(empty) != null &&
            Rows().All(r => !r.IsGroup && !r.IsFolder), "Alle Dateien in Größte Dateien");
        Press(w.FileBack);
        await Until(() => Group(root)?.Expanded == true && rows.SelectedItem as Row == Group(root), "Gruppe nach Rückkehr");
        Press(w.Compare);
        ChangeRow? Direct() => w.CompareRows.Items.Cast<ChangeRow>().SingleOrDefault(r => r.IsFiles);
        await Until(() => w.CompareRows.Items.Count == 2 && Direct()?.Before == 2 * mb - 1, "Direkte Dateisumme im Vergleich");
        File.WriteAllBytes(empty, [7]);
        await Until(() => Direct()?.Change == 1, "Änderung eines Gruppenmitglieds im Vergleich");
        Press(w.CompareBack);
        await Until(() => Group(root) is { Expanded: true, Bytes: mb } && rows.SelectedItem as Row == Group(root),
            "Aktualisierte Gruppe nach Vergleich");
        w.Toggle(Find(folder)!);
        await Until(() => Find(single)?.Depth == 1 && Group(folder) == null, "Einzeldatei direkt im Unterordner");
        rows.SelectedItem = Group(root);
        File.AppendAllText(small, "x");
        await Until(() => Group(root) == null && Find(small) is { Depth: 0, Bytes: mb } && Find(empty)?.Depth == 0,
            "Bei Erreichen der Grenze löst sich die Gruppe auf");
        Check(rows.SelectedItem == null, "Auswahl nicht auf gleichnamige Datei übertragen");
        File.WriteAllBytes(small, [8, 9]);
        await Until(() => Group(root) is { Bytes: 3, FileCount: 2 }, "Unterhalb der Grenze erneut gruppiert");
        var moved = Path.Join(folder, "Skizze.png");
        File.Move(small, moved);
        await Until(() => Group(root) == null && Find(empty)?.Depth == 0 && Group(folder) is { Bytes: 5, FileCount: 2 },
            "Gruppierung nach Verschieben");
        w.Toggle(Group(folder)!);
        await Until(() => Group(folder)?.Depth == 1 && Find(moved)?.Depth == 2 && Find(single)?.Depth == 2,
            "Gruppe im Unterordner");
        rows.SelectedItem = Find(folder);
        Check(w.PrepareRowMenu(), "Ordnermenü");
        Choose(rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T("RefreshFolder"))));
        await Until(() => w.Current?.Refresh?.Status == RefreshStatus.Complete &&
            Group(folder)?.Depth == 1 && Find(moved)?.Depth == 2 && Ready(),
            "Ordner neu einlesen mit geöffneter Gruppe");
        Check(w.WorkerId == worker, "Gleicher Scanprozess");

        var many = Directory.CreateDirectory(Path.Join(temp, "Gruppenseiten")).FullName;
        await Task.Run(() =>
        {
            for (int i = 0; i < 100; i++) Directory.CreateDirectory(Path.Join(many, $"Ordner {i:D3}"));
            for (int i = 0; i <= 100; i++) File.WriteAllBytes(Path.Join(many, $"Bild {i:D3}"), new byte[i]);
        });
        w.Start(many);
        Row? Page(string parent) => Rows().SingleOrDefault(r => r.Page?.Parent == parent);
        await Until(() => Ready() && Group(many) is { Expanded: false, FileCount: 101, Bytes: 5050 } &&
            Page(many)?.Page?.Total == 101, "Neues Ziel mit 101 Einträgen nach Gruppierung");
        Check(rows.SelectedItem == null && Group(folder) == null && rows.Items.Count == 101, "Kein alter Zweig im neuen Ziel");
        rows.SelectedItem = Page(many);
        KeyDown(rows, Key.Right);
        await Until(() => Page(many)?.Page?.Offset == 100 && rows.Items.Count == 2, "Zweite Ordnerseite");
        KeyDown(rows, Key.Left);
        await Until(() => Group(many) != null, "Erste Ordnerseite");
        var key = Group(many)!.Key;
        w.Toggle(Group(many)!);
        await Until(() => Page(key)?.Page is { Offset: 0, Total: 101 } && Rows().Count(r => r.Depth == 1 && r.Page == null) == 100,
            "Erste Gruppenseite");
        Press(Child<Button>(Container(Page(key)!), "NextPage")!);
        var last = Path.Join(many, "Bild 000");
        await Until(() => Page(key)?.Page?.Offset == 100 && Find(last)?.Depth == 1, "Zweite Gruppenseite");
        Check(Page(many)?.Page?.Offset == 0 && rows.SelectedItem as Row == Page(key), "Unabhängige Seitennavigation");
        rows.SelectedItem = Find(last);
        File.Delete(last);
        await Until(() => Group(many) is { Expanded: true, FileCount: 100 } && Page(key) == null &&
            Rows().Count(r => r.Depth == 1) == 100, "Letzte Gruppenseite entfällt");
        Check(rows.SelectedItem == null && Page(many)?.Page?.Total == 101, "Gelöschte Auswahl entfernt, Ordnerseite erhalten");

        w.Stop();
        await Until(() => w.Status.Text == TextExtension.T("Incomplete") && !w.Compare.IsEnabled && Group(many)?.FileCount == 100, "Gruppierter Stand nach Abbruch");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && rows.Items.Count == 0, "Speichergrenze ohne alte Gruppen");
        Volatile.Write(ref low, false);
        Press(w.Restart);
        await Until(() => Ready() && Group(many) is { Expanded: false, FileCount: 100 }, "Gruppierter Neustart");
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        w.Apply(new(Scheme.Light, 160, UiLanguage.English, GroupBelow: mb));
        await Until(() => Group(many)?.Name == english && Math.Abs(w.ActualWidth - w.MinWidth) < 2, "Englisch bei 160 %");
        rows.ScrollIntoView(Group(many)!);
        await Until(() => Child<Button>(Container(Group(many)!), "Toggle")?.IsVisible == true, "Winkel im schmalen Fenster");
        Press(Child<Button>(Container(Group(many)!), "Toggle")!);
        await Until(() => Group(many)?.Expanded == true && Rows().Any(r => r.Depth == 1), "Öffnen bei 160 %");
        Choose(MenuCommand(w, "Settings"));
        w.GroupOff.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.PageScroll.ScrollableWidth == 0 && (string)w.GroupOff.Content == "Off" &&
            w.GroupOff.TranslatePoint(new Point(0, 0), w.PageScroll).Y >= 0, "Schmale Einstellungen");
        Press(w.GroupOff);
        Press(w.Back);
        await Until(() => Page(many)?.Page?.Total == 200 && Rows().All(r => !r.IsGroup), "Gruppierung wieder aus");
        Check(await w.Saving && Preferences.Read(profile).GroupBelow == 0, "Aus gespeichert");

        const string output = "artifacts/screenshots/group";
        w.Width = 1050;
        w.Height = 760;
        foreach (var (language, theme, name) in new[] {
            (UiLanguage.German, Scheme.Dark, "Baum"), (UiLanguage.English, Scheme.Light, "Tree") })
        {
            bool de = language == UiLanguage.German;
            w.Apply(new(theme, 100, language, GroupBelow: mb));
            await Until(() => Group(many)?.Name == (de ? german : english) && Math.Abs(w.ActualWidth - 1050) < 2,
                "Gruppenname nach Sprachwechsel");
            var media = new Folder(de ? "Fotos" : "Photos", [], [new("Panorama.jpg", 12 * mb)], 12 * mb, 1, 0);
            DiskFile[] files = [new(de ? "Entwurf.zip" : "Draft.zip", 8 * mb), new("Poster.pdf", 3 * mb),
                new("Logo.png", 820 * 1024), new("Flyer.pdf", 730 * 1024), new("Budget.xlsx", 180 * 1024),
                new(de ? "Notizen.txt" : "Notes.txt", 24 * 1024)];
            var demo = new Folder(de ? @"D:\Ausstellung" : @"D:\Exhibition", [media], files,
                media.Bytes + files.Sum(f => f.Bytes), files.Length + 1, 0);
            double Left(Row row) => Child<TextBlock>(Container(row), "FileName")!.TranslatePoint(new(), rows).X;
            var groupLabel = Group(many)!.Name;
            var photoPath = Path.Join(demo.Name, media.Name);
            var nested = new Folder(media.Name, [], [media.Files[0], .. files[2..]],
                media.Bytes + files.Skip(2).Sum(f => f.Bytes), 5, 0);
            var alternative = demo with { Folders = [nested], Files = files[..2] };
            var nestedView = Views.Build(alternative, [photoPath, "\0" + photoPath], "", Order.Size, true, default,
                groupBelow: mb, groupName: groupLabel);
            w.ShowFrame(new(1, new(alternative, false, true), nestedView, 0));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var parentX = Left(Find(photoPath)!);
            var groupX = Left(Group(photoPath)!);
            var childX = Left(Find(Path.Join(photoPath, "Logo.png"))!);
            Check(Group(demo.Name) == null && groupX > parentX && childX > groupX &&
                Math.Abs(groupX - Left(Find(Path.Join(photoPath, "Panorama.jpg"))!)) < 1 &&
                Math.Abs((groupX - parentX) - (childX - groupX)) < 1, "Einrückung im Unterordner");
            Snapshot(w.Body, de ? "Unterordner" : "Subfolder", 1, output);
            var view = Views.Build(demo, ["\0" + demo.Name], "", Order.Size, true, default,
                groupBelow: mb, groupName: groupLabel);
            w.ShowFrame(new(1, new(demo, false, true), view, 0));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.Location.Text == demo.Name && Group(demo.Name)?.Expanded == true &&
                Rows().All(r => r.IsGroup || r.FullPath.StartsWith(demo.Name, StringComparison.Ordinal)), "Nur Beispieldaten");
            Check(Math.Abs(Left(Group(demo.Name)!) - Left(Find(photoPath)!)) < 1 &&
                Math.Abs(Left(Find(Path.Join(demo.Name, "Logo.png"))!) - groupX) < 1,
                "Gruppe neben dem Ordner, Dateien eine Ebene tiefer");
            Snapshot(w.Body, name, 1, output);
            if (de)
            {
                Choose(MenuCommand(w, "Settings"));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(w.Settings.IsVisible && w.Group1M.Background == w.Resources["Primary"], "Einstellungen mit 1 MB");
                Snapshot(w.Body, "Einstellungen", 1, output);
                Press(w.Back);
                w.Width = w.MinWidth;
                w.Apply(new(theme, 160, language, GroupBelow: mb));
                await Until(() => Math.Abs(w.ActualWidth - w.MinWidth) < 2, "Schmale Vorschau");
                rows.ScrollIntoView(Group(demo.Name)!);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(w.Location.Text == demo.Name && Group(demo.Name)?.Expanded == true, "Vorschau mit großer Schrift");
                var label = Child<TextBlock>(Container(Group(demo.Name)!), "FileName")!;
                Check(label.Text == "4 Dateien unter 1 MB" && label.TextWrapping == TextWrapping.Wrap &&
                    label.IsVisible && label.ActualWidth > 0, "Anzahl bei großer Schrift sichtbar");
                var count = new TextBlock { Text = "24.000.000 Dateien", FontFamily = w.Count.FontFamily, FontSize = w.Count.FontSize };
                count.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                Check(w.Location.ActualWidth >= count.DesiredSize.Width && w.Types.IsVisible && w.Largest.IsVisible &&
                    w.Map.IsVisible && w.Compare.IsVisible && w.Rows.ActualHeight > 48, "Dateizahl neben allen vier Aktionen bei 160 %");
                Snapshot(w.Body, "Schmal", 1.6, output);
                w.Width = 1050;
            }
        }
        w.Close();
        await w.Saving;
        Console.WriteLine("Dateigruppen, Einstellungen, Aktionen, Ansichtswechsel, Live-Änderungen und Seiten geprüft.");
    }
}
