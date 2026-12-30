using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task ResultJumpDuringScan(string temp, string root, string name, bool bookmark = false)
    {
        var profile = Path.Join(temp, "Scan.txt");
        Check(new Preferences(ReadOnly: true).Save(profile), "Lesemodus beim Start");
        var empty = Directory.CreateDirectory(Path.Join(temp, "Start")).FullName;
        var w = new MainWindow(empty, Prepared(profile), profile) { ShowActivated = false, Elevated = true };
        w.Show();
        await Until(() => w.Current is { Scanning: false } && w.ReadMode.IsEnabled, "Start für laufenden Scan");
        var full = Path.Join(root, name);
        w.Start(root);
        w.Search.Text = name;
        Press(w.ByName);
        await Until(() => w.Rows.Tag is "Search" && w.Rows.Items.Cast<Row>().Any(r => r.FullPath == full),
            "Treffer beim Einlesen", TimeSpan.FromMinutes(1));
        var worker = w.WorkerId;
        bool scanning = w.Current!.Scanning;
        w.Rows.SelectedItem = w.Rows.Items.Cast<Row>().Single(r => r.FullPath == full);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (bookmark)
        {
            ModifiedKey(w, ModifierKeys.Control, Key.M);
            ModifiedKey(w, ModifierKeys.Control | ModifierKeys.Shift, Key.M);
            await Until(() => w.BookmarkDetails.IsVisible && w.BookmarkRows.SelectedItem is BookmarkRow row &&
                row.Target.Path == full && row.Bytes == new FileInfo(full).Length && w.BookmarkJump.IsEnabled,
                "Größe und Auswahl im laufenden Scan");
            Press(w.BookmarkJump);
        }
        else ControlEnter(w);
        bool AtTarget() => w.Rows.Tag is "" && w.Rows.SelectedItem is Row r && r.FullPath == full;
        await Until(AtTarget, "Fundstelle im Baum");
        Console.WriteLine($"Scan beim Aufruf {scanning}, beim Ziel {w.Current!.Scanning}. Sprung bis zum UI-Leerlauf {watch.Elapsed.TotalMilliseconds:F1} ms.");
        await Until(() => !w.Current!.Scanning, "Scan abgeschlossen", TimeSpan.FromMinutes(2));
        Check(AtTarget() && w.WorkerId == worker && w.ReadMode.IsChecked == true && w.Elevated, "Ziel nach Scanende");
        w.Close();
        await w.Saving;
    }

    static async Task ResultJumpScreenshots(string temp)
    {
        const string output = "artifacts/screenshots/jump";
        const long mb = 1 << 20;
        var empty = Directory.CreateDirectory(Path.Join(temp, "Vorschau")).FullName;
        var profile = Path.Join(temp, "Vorschau.txt");
        var w = new MainWindow(empty, Prepared(profile), profile) { ShowActivated = false, Elevated = true };
        w.Show();
        var rows = w.Rows;
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.ReadMode.IsEnabled, "Vorschaufenster");

        foreach (var (language, theme, zoom, name) in new[]
        {
            (UiLanguage.German, Scheme.Dark, 100, "Deutsch"),
            (UiLanguage.English, Scheme.Light, 100, "English"),
            (UiLanguage.German, Scheme.Light, 160, "Schmal"),
            (UiLanguage.English, Scheme.Dark, 160, "Narrow")
        })
        {
            bool de = language == UiLanguage.German;
            w.Width = zoom == 100 ? 1040 : w.MinWidth;
            w.Height = zoom == 100 ? 666 : w.MinHeight;
            w.Apply(new(theme, zoom, language));
            string file = "Trailer 4K.mp4";
            var films = new Folder(de ? "Filme" : "Videos", [], [
                new(file, 860 * mb), new("Trailer HD.mp4", 307 * mb), new("Intro.mp4", 125 * mb)
            ], 1292 * mb, 3, 0);
            var project = new Folder(de ? "Ausstellung" : "Exhibition", [films],
                [new("Poster.tif", 450 * mb), new(de ? "Katalog.pdf" : "Catalog.pdf", 215 * mb)], 1957 * mb, 5, 0);
            var root = new Folder(de ? @"D:\Projekte" : @"D:\Projects", [project],
                [new("Trailer 2025.mp4", 310 * mb), new("Trailer 2024.mp4", 170 * mb)], 2437 * mb, 7, 0);
            var path = Path.Join(root.Name, project.Name, films.Name, file);
            var location = Views.LocateEntry(root, path, false, Order.Size, true, default)!;
            async Task Show(string text)
            {
                w.Search.Text = text;
                await Until(() => w.Location.Text == empty && rows.Tag is string tag && tag == (text == "" ? "" : "Search") &&
                    rows.Items.Count == 0, "Leere Ansichtsgrundlage");
                var view = Views.Build(root, [.. location.Keys], text, Order.Size, true, default, location);
                w.ShowFrame(new(1, new(root, false, true), view, 0));
                rows.SelectedItem = view.Rows.Single(r => r.FullPath == path);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                rows.ScrollIntoView(rows.SelectedItem);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(w.Location.Text == root.Name && (rows.SelectedItem as Row)?.FullPath == path &&
                    rows.Items.Cast<Row>().All(r => r.FullPath.StartsWith(root.Name, StringComparison.Ordinal)) &&
                    rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem) is ListBoxItem { IsVisible: true },
                    "Nur sichtbare Beispieldaten " + name);
            }
            await Show("Trailer");
            Check(w.PrepareRowMenu(), "Treffermenü in Vorschau");
            var menu = rows.ContextMenu!;
            menu.PlacementTarget = rows;
            menu.Placement = PlacementMode.Relative;
            menu.HorizontalOffset = 230;
            menu.VerticalOffset = 36;
            menu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(menu.IsVisible && menu.Items[0] is MenuItem { IsEnabled: true } item &&
                item.Header.Equals(de ? "Im Baum anzeigen" : "Show in tree") &&
                item.InputGestureText == (de ? "Strg+Eingabe" : "Ctrl+Enter") && menu.ActualWidth <= w.ActualWidth,
                "Menüeintrag mit Tastenkürzel " + name);
            if (zoom == 100) SnapshotPopup(w, menu, name + "-Menu", output);
            else Snapshot(menu, name + "-Menu", 1, output);
            menu.IsOpen = false;
            await Show("");
            Snapshot(w.Body, name, w.Scale.ScaleX, output);
        }
        w.Close();
        await w.Saving;
    }

    static async Task ResultJumpTests(string temp)
    {
        const int mb = 1 << 20;
        var root = Directory.CreateDirectory(Path.Join(temp, "Fundstellen")).FullName;
        var branch = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(branch, "Reise")).FullName;
        var sibling = Directory.CreateDirectory(Path.Join(root, "Archiv")).FullName;
        var file = Path.Join(folder, "Ziel.jpg");
        var copy = Path.Join(sibling, "Ziel.jpg");
        await Task.Run(() =>
        {
            for (int i = 0; i < 114; i++) Directory.CreateDirectory(Path.Join(branch, $"Album {i:D3}"));
            for (int i = 0; i < 237; i++) File.WriteAllBytes(Path.Join(folder, $"Bild {i:D3}.jpg"), [1]);
            File.WriteAllBytes(file, []);
            File.WriteAllBytes(copy, [1, 2]);
        });
        var profile = Path.Join(temp, nameof(ResultJumpTests) + ".txt");
        var prefs = new Preferences(Scheme.Dark, 100, UiLanguage.German, GroupBelow: mb);
        Check(prefs.Save(profile), "Testprofil für Treffer");
        var client = Prepared(profile);
        client.Install = (_, token) => Task.Delay(-1, token);
        Check(UpdateSettings.Edit(profile, s => s with { Available = new Version(100, 0, 0) }), "Testupdate");
        var explorer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool low = false;
        var w = new MainWindow(root, client, profile)
        {
            Elevated = false, ShowActivated = false, Launch = info => explorer.TrySetResult(info.Arguments),
            MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var rows = w.Rows;
        var menu = rows.ContextMenu!;
        IEnumerable<Row> All() => rows.Items.Cast<Row>();
        Row? Find(string path) => All().SingleOrDefault(r => r.FullPath == path);
        MenuItem Command(string key) => menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, T(key)));
        MenuItem ActionFor(string path, bool enabled = true)
        {
            rows.SelectedItem = Find(path);
            Check(w.PrepareRowMenu(), "Kontextmenü für Treffer");
            var item = Command("SkipJump");
            Check(item == menu.Items[0] && item.IsEnabled == enabled && item.InputGestureText == T("JumpKey") &&
                Command("Go").IsEnabled, "Baum und Explorer getrennt aufrufbar");
            return item;
        }
        async Task Search(string term, int count)
        {
            w.Search.Text = term;
            await Until(() => rows.Tag is "Search" && rows.Items.Count == count &&
                All().All(r => r.Name.Contains(term, StringComparison.OrdinalIgnoreCase)), "Suchergebnis " + term);
        }
        bool Ready(string path) => w.Current is { Scanning: false, Watching: true } && w.Current.Root.Name == path;
        await Until(() => Ready(root) && w.Current!.Root.FileCount == 239 && w.InstallUpdate.IsVisible, "Start mit Testupdate");
        var worker = w.WorkerId;
        async Task Destination(string path, bool directory)
        {
            await Until(() => rows.Tag is "" && rows.SelectedItem is Row target && target.FullPath == path &&
                target.IsFolder == directory && rows.ItemContainerGenerator.ContainerFromItem(target) is ListBoxItem,
                "Sichtbares Ziel " + Path.GetFileName(path));
            var scroll = Child<ScrollViewer>(rows, "")!;
            var item = (ListBoxItem)rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem);
            Check(item != null && (rows.SelectedItem as Row)?.FullPath == path,
                $"Ziel nach Layout verloren · {rows.SelectedIndex}/{rows.Items.Count}, Offset {scroll.VerticalOffset}/{scroll.ScrollableHeight}, Fokus {Keyboard.FocusedElement}, {rows.IsFocused}.");
            var position = item!.TranslatePoint(new Point(), rows);
            Check(position.Y >= -1 && position.Y + item.ActualHeight <= rows.ActualHeight + 1,
                $"Zeile im sichtbaren Bereich ({position.Y}, {item.ActualHeight}, {rows.ActualHeight})");
            Check(rows.IsKeyboardFocusWithin || rows.IsFocused || item.IsFocused, "Fokus im Baum");
            Check(w.WorkerId == worker && w.Location.Text == root && w.Search.Text == "" &&
                !w.FileSummary.IsVisible && !w.TypeDetails.IsVisible && w.FileExtension.Text == "" &&
                w.FileMinimum.Text == "" && !w.Kinds.IsVisible, "Derselbe Scan ohne Filter");
            Check(w.PrepareRowMenu() && !menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, T("SkipJump"))),
                "Kein Sprung aus dem Baum");
        }

        Press(w.ByName);
        await Until(() => All().First().FullPath == sibling, "Nach Namen sortieren");
        w.Toggle(Find(sibling)!);
        await Until(() => Find(copy) != null, "Nachbarzweig geöffnet");
        await Search("Ziel", 2);
        var stale = ActionFor(copy);
        var container = (ListBoxItem)rows.ItemContainerGenerator.ContainerFromItem(Find(file));
        container.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Check((rows.SelectedItem as Row)?.FullPath == file && w.PrepareRowMenu(), "Rechtsklick wechselt zum richtigen Treffer");
        Choose(stale);
        Check(w.Status.Text != T("Locating"), "Veralteter Menübefehl ignoriert");
        Choose(Command("SkipJump"));
        Check(w.Status.Text == T("Locating"), "Sofortige Rückmeldung");
        await Destination(file, false);
        Check(Find(sibling)!.Expanded && Find(copy) != null && Find(branch)!.Expanded && Find(folder)!.Expanded &&
            All().Single(r => r.GroupParent == folder).Expanded &&
            All().Any(r => r.Page is { Offset: 100 } p && p.Parent == branch) &&
            All().Any(r => r.Page is { Offset: 200 } p && p.Parent == "\0" + folder), "Beide Seiten und anderer Zweig erhalten");
        ControlEnter(w);
        await Task.Delay(150);
        Check(!explorer.Task.IsCompleted && rows.Tag is "", "Keine Explorer-Aktion bei erneutem Strg+Eingabe im Baum");
        Choose(Command("Go"));
        Check(await explorer.Task.WaitAsync(Limit) == $"/select,\"{file}\"", "Explorer für das exakte Ziel");
        Choose(Command("RecycleMenu"));
        await Until(() => w.ConfirmRecycle.IsEnabled && w.RecyclePath.Text == file, "Bestätigung am richtigen Ziel");
        Press(w.CancelRecycle);
        Check(File.Exists(file) && File.Exists(copy), "Abbruch ändert beide Dateien nicht");
        rows.SelectedItem = All().First(r => r.IsGroup);
        Check(!w.PrepareRowMenu(), "Kein Sprung für die Gruppe");
        rows.SelectedItem = All().First(r => r.Page != null);
        Check(!w.PrepareRowMenu(), "Kein Sprung für die Seitenzeile");

        await Search("kein-einziger-Treffer", 0);
        Check(rows.SelectedIndex == -1 && !w.PrepareRowMenu(), "Kein Befehl für leere Treffer");
        await Search("Ziel", 2);
        Choose(ActionFor(file));
        rows.SelectedItem = Find(copy);
        await Until(() => w.Status.Text != T("Locating"), "Andere Auswahl während Sprung");
        Check(rows.Tag is "Search" && rows.SelectedItem as Row == Find(copy), "Neue Auswahl hat Vorrang");
        Choose(ActionFor(file));
        Choose(Command("RecycleMenu"));
        await Until(() => w.ConfirmRecycle.IsEnabled && w.Status.Text != T("Locating"), "Löschvorschau während Sprung");
        Check(w.RecyclePath.Text == file && w.Search.Text == "Ziel" && w.RecyclePanel.IsVisible, "Vorschau unverändert");
        Press(w.CancelRecycle);
        Check(File.Exists(file), "Abbruch der Vorschau");

        // Der Index kann sich zwischen dem Auflösen des Pfads und der neuen Baumansicht ändern.
        Choose(ActionFor(file));
        w.ShowFrame(new(1, w.Current!, new([], 0), 0));
        Check(w.Search.Text == "Ziel" && w.Status.Text == T("FolderMissing", "Ziel.jpg"), "Fehlende Fundstelle gemeldet");
        var replaced = Find(file)! with { IsFolder = true };
        Choose(ActionFor(file));
        w.ShowFrame(new(2, w.Current!, new([], 0), 0, Location: new() { [root] = 0 }));
        w.ShowFrame(new(3, w.Current!, new([replaced], 1), 0));
        Check(rows.SelectedIndex == -1 && rows.Tag is "" && w.Status.Text == T("FolderMissing", "Ziel.jpg"),
            "Kein gleichnamiger Ersatz beim Einblenden der Baumseite");

        await Search("Reise", 1);
        Choose(ActionFor(folder));
        Check(KeyDown(rows, Key.Escape), "Nur den Sprung abbrechen");
        await Until(() => w.Status.Text != T("Locating"), "Abbruch bestätigt");
        Check(w.Search.Text == "Reise" && rows.Tag is "Search", "Suchansicht nach Esc beibehalten");
        ControlEnter(w);
        await Destination(folder, true);

        await Search("Ziel", 2);
        Choose(ActionFor(file));
        Choose(ActionFor(copy));
        await Destination(copy, false);
        await Search("Ziel", 2);
        Choose(ActionFor(file));
        await Search("Archiv", 1);
        Check(Find(sibling) != null && rows.SelectedIndex == -1, "Neue Eingabe hat Vorrang");
        Choose(ActionFor(sibling));
        Check(KeyDown(rows, Key.F1), "F1 während Sprung");
        await Until(() => w.About.IsVisible && !rows.IsVisible, "Hilfe während Sprung");
        Press(w.Back);
        await Until(() => w.Status.Text != T("Locating") && rows.IsVisible, "Zurück aus Hilfe");
        Check(w.Search.Text == "Archiv", "Keine nachträgliche Navigation");
        Choose(ActionFor(sibling));
        Press(w.InstallUpdate);
        await Until(() => client.Installs == 1, "Update während Sprung");
        Choose(ActionFor(sibling, false));
        ControlEnter(w);
        Check(w.Search.Text == "Archiv" && w.Status.Text != T("Locating"), "Kein Sprung während Aktualisierung");
        Press(w.DismissUpdate);
        await Until(() => w.Hamburger.IsEnabled, "Testupdate abgebrochen");
        Press(w.DismissUpdate);
        Press(w.Clear);
        await Until(() => rows.Tag is "" && Find(folder) != null, "Baum vor Dateifiltern");

        w.Apply(prefs with { Language = UiLanguage.English, Theme = Scheme.Light, ReadOnly = true });
        Press(w.Largest);
        w.FileExtension.Text = ".jpg";
        w.FileMinimum.Text = "0";
        w.Search.Text = "Ziel";
        await Until(() => rows.Tag is "Largest" && rows.Items.Count == 2, "Größte Dateien mit drei Filtern");
        var english = ActionFor(file);
        Check(english.Header.Equals("Show in tree") && english.InputGestureText == "Ctrl+Enter", "English menu");
        ControlEnter(w);
        await Destination(file, false);
        Check(!Command("PermanentMenu").IsEnabled && !Command("RecycleMenu").IsEnabled && KeyDown(rows, Key.Delete) &&
            w.Status.Text == T("ReadModeBlocked"), "Lesemodus nach Sprung");
        Press(w.Types);
        await Until(() => w.TypeRows.Items.Count == 1 && w.TypeOpen.IsEnabled, "Dateityp gewählt");
        Press(w.TypeOpen);
        w.Search.Text = "Ziel";
        await Until(() => rows.Tag is "Largest" && !w.FileExtension.IsVisible && rows.Items.Count == 2, "Dateien nach Typ");
        Choose(ActionFor(copy));
        await Destination(copy, false);
        Press(w.Largest);
        await Until(() => rows.Tag is "Largest" && w.FileExtension.IsVisible, "Kein alter Typfilter");
        Press(w.FileBack);
        await Until(() => rows.Tag is "" && (rows.SelectedItem as Row)?.FullPath == copy, "Rückkehr zur Fundstelle");

        await Search("Ziel", 2);
        var old = ActionFor(file);
        var moved = Path.Join(folder, "Umbenannt.jpg");
        File.Move(file, moved);
        await Until(() => Find(file) == null && rows.Items.Count == 1, "Verschwundener Treffer");
        Choose(old);
        Check(rows.SelectedIndex == -1 && w.Search.Text == "Ziel" && w.Status.Text != T("Locating"), "Kein Sprung zum Nachbarn");
        Directory.CreateDirectory(file);
        await Until(() => Find(file)?.IsFolder == true, "Gleicher Name, andere Art");
        rows.SelectedItem = Find(file);
        Choose(old);
        Check(w.Status.Text != T("Locating"), "Alter Dateibefehl gilt nicht für den Ordner");
        Choose(ActionFor(file));
        await Destination(file, true);
        Directory.Delete(file);
        File.Move(moved, file);
        await Until(() => Find(file) is { IsFolder: false } && Find(moved) == null,
            "Datei wiederhergestellt");
        Check(rows.SelectedIndex == -1, "Typwechsel darf keine Datei auswählen");

        w.Stop();
        await Search("Reise", 1);
        Choose(ActionFor(folder));
        await Destination(folder, true);
        Check(w.Status.Text == T("Incomplete"), "Angehaltener Scan bleibt angehalten");
        await Search("Ziel", 2);
        Choose(ActionFor(file));
        w.Start(sibling);
        await Until(() => Ready(sibling) && rows.Items.Count == 1, "Neues Ziel während Sprung");
        Check(rows.SelectedIndex == -1 && w.WorkerId != worker && Find(copy) != null, "Kein alter Auftrag im neuen Scan");
        await Search("Ziel", 1);
        Volatile.Write(ref low, true);
        Choose(ActionFor(copy));
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Abbruch wegen Speichermangel");
        Check(rows.Items.Count == 0 && !w.PrepareRowMenu() && !w.Search.IsEnabled, "Keine veraltete Aktion");
        Volatile.Write(ref low, false);
        Press(w.Restart);
        await Until(() => Ready(sibling) && w.WorkerId != null && rows.Items.Count == 1, "Neustart");
        Check(File.ReadAllBytes(copy).SequenceEqual(new byte[] { 1, 2 }) && new FileInfo(file).Length == 0,
            "Unveränderte Testdateien");
        w.Close();
        await w.Saving;
        Console.WriteLine("Treffer aus Suche, größten Dateien und Dateitypen über Tastatur und Menü im Baum gefunden.");
    }
}
