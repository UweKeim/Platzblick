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
    static async Task ComparisonTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Vergleich")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var other = Directory.CreateDirectory(Path.Join(root, "Fotos alt")).FullName;
        var day = Directory.CreateDirectory(Path.Join(scope, "Reise")).FullName;
        var move = Directory.CreateDirectory(Path.Join(scope, "Entwurf")).FullName;
        var gone = Directory.CreateDirectory(Path.Join(scope, "Papier")).FullName;
        var loose = Path.Join(scope, "Liste.txt");
        var nested = Path.Join(day, "Bild.jpg");
        File.WriteAllBytes(nested, [1]);
        File.WriteAllBytes(Path.Join(move, "Daten"), [1, 2]);
        File.WriteAllBytes(Path.Join(gone, "Notiz"), [1, 2, 3]);
        File.WriteAllBytes(loose, [1, 2, 3, 4]);
        var profile = Path.Join(temp, "Compare.txt");
        bool low = false;
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false, MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var rows = w.CompareRows;
        ChangeRow? Match(string name) => rows.Items.Cast<ChangeRow>().SingleOrDefault(r => r.Name == name);
        async Task Tree(int count)
        {
            await Until(() => w.Current is { Scanning: false, Watching: true } && w.Compare.IsEnabled &&
                w.Rows.IsVisible && w.Rows.Items.Count == count, "Baum für Vergleich");
        }
        void EnterBranch()
        {
            w.Rows.SelectedItem = w.Rows.Items.Cast<Row>().Single(r => r.FullPath == scope);
            Check(w.PrepareRowMenu(), "Ordnermenü für Vergleich");
            var item = w.Rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T("Compare")));
            Check(item.IsEnabled, "Vergleich auswählbar");
            Choose(item);
        }

        await Tree(2);
        var worker = w.WorkerId;
        Check(w.Compare.IsVisible && AutomationProperties.GetName(w.Compare).Length > 0, "Vergleich zugänglich");
        w.Search.Text = "Fotos";
        await Until(() => w.Count.Text == "2 Treffer", "Suche vor dem Vergleich");
        EnterBranch();
        await Until(() => w.Comparison.IsVisible && rows.Items.Count == 4 && Match("Reise")?.Change == 0, "Ausgangswerte");
        Check(w.CompareSince.Text.Length > 0 && w.ComparePath.Text == scope && !w.Rows.IsVisible, "Zeit und Ordner im Vergleich");
        var second = Open(root, Path.Join(temp, "Parallel.txt"));
        await Until(() => second.Current is { Scanning: false, Watching: true } && second.Compare.IsEnabled, "Zweites Fenster");
        File.WriteAllBytes(nested, new byte[11]);
        await Until(() => Match("Reise")?.Change == 10 && second.Current!.Root.Bytes == 20, "Erste Änderung");
        Press(second.Compare);
        await Until(() => second.CompareRows.Items.Count == 2 &&
            second.CompareRows.Items.Cast<ChangeRow>().All(row => row.Change == 0), "Unabhängiger Start");
        await Task.WhenAll(
            File.WriteAllBytesAsync(nested, new byte[21]),
            File.WriteAllBytesAsync(loose, [1]),
            File.WriteAllBytesAsync(Path.Join(other, "Fremd"), new byte[50]),
            Task.Run(() => Directory.Move(move, Path.Join(scope, "Fertig"))),
            Task.Run(() => { File.Delete(Path.Join(gone, "Notiz")); Directory.Delete(gone); }));
        await Until(() => Match("Reise")?.Change == 20 && Match("Papier") is { IsRemoved: true, Change: -3 } &&
            Match("Entwurf") is { IsRemoved: true, Change: -2 } && Match("Fertig") is { IsNew: true, Change: 2 } &&
            rows.Items.Cast<ChangeRow>().Any(r => r.IsFiles && r.Change == -3), "Änderungen und Dateisumme");
        var actual = Directory.EnumerateFiles(scope, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length);
        Check(rows.Items.Count == 5 && actual == 24 && rows.Items.Cast<ChangeRow>().Sum(r => r.Change) == actual - 10 &&
            w.CompareTotal.Text.Contains("14"), "Gegenprobe ohne Nachbarordner");
        await Until(() => second.CompareRows.Items.Cast<ChangeRow>().Any(r => r.Name == "Fotos" && r.Change == actual - 20)
            && second.CompareRows.Items.Cast<ChangeRow>().Any(r => r.Name == "Fotos alt" && r.Change == 50), "Unabhängige Bezugswerte");
        Check(second.WorkerId != worker, "Getrennte Scanprozesse");
        second.Close();
        await second.Saving;
        Check(((ChangeRow)rows.Items[0]).Change == 20, "Größtes Wachstum zuerst");
        Press(w.ByChange);
        await Until(() => rows.Items.Count == 5 && ((ChangeRow)rows.Items[0]).Change == -3, "Größte Abnahme zuerst");
        rows.SelectedItem = Match("Papier");
        KeyDown(rows, Key.Delete);
        KeyDown(rows, Key.Enter);
        Check(!w.RecyclePanel.IsVisible && rows.ContextMenu == null && w.Comparison.IsVisible, "Keine Aktionen auf alten Daten");
        Directory.CreateDirectory(gone);
        File.WriteAllBytes(Path.Join(gone, "Neu"), new byte[7]);
        await Until(() => Match("Papier") is { IsRemoved: false, IsNew: false, Change: 4 }, "Pfad wieder vorhanden");
        Check(KeyDown(rows, Key.Escape), "Vergleich per Esc verlassen");
        await Until(() => w.Rows.IsVisible && (w.Rows.SelectedItem as Row)?.FullPath == scope && w.Search.Text == "Fotos" &&
            w.Current?.Root.Bytes == 81, "Suche und Auswahl wiederhergestellt");
        Check(w.WorkerId == worker, "Kein neuer Scan");
        Press(w.Clear);
        await Tree(2);
        Press(w.Compare);
        await Until(() => rows.Items.Count == 2 && rows.Items.Cast<ChangeRow>().All(r => r.Change == 0), "Neuer Start");
        Press(w.CompareBack);
        await Tree(2);
        EnterBranch();
        await Until(() => rows.Items.Count == 4 && Match("Papier")?.Change == 0, "Neue Basis im selben Ordner");
        Directory.Move(scope, Path.Join(root, "Reisen"));
        await Until(() => rows.Items.Count == 0 && w.CompareMessage.IsVisible && w.CompareMessage.Text.Length > 0, "Verschwundenes Ziel");
        w.Start(other);
        await Tree(1);
        Check(!w.Comparison.IsVisible && w.Current?.Root.Name == other, "Zielwechsel beendet Vergleich");
        Press(w.Compare);
        await Until(() => rows.Items.Count == 1, "Vergleich vor Speichergrenze");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze");
        Check(!w.Comparison.IsVisible && !w.Compare.IsEnabled, "Kein veralteter Vergleich bei Speichermangel");
        Volatile.Write(ref low, false);
        await ComparisonPaging(w, temp);
        await ComparisonScreenshots(w);
        w.Close();
        await w.Saving;
        Check(!File.Exists(profile) || !File.ReadAllText(profile).Contains(root), "Kein Pfad im Profil");
        Console.WriteLine("Vergleich, parallele Änderungen, unabhängige Fenster, Sortierung, Rückkehr, Zielwechsel und Speichergrenze geprüft.");
        await SavedComparisonTests(temp);
    }

    static async Task SavedComparisonTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Historie")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Prüfzweig")).FullName;
        var empty = Directory.CreateDirectory(Path.Join(root, "Anderes Ziel")).FullName;
        var photos = Directory.CreateDirectory(Path.Join(scope, "Fotos")).FullName;
        var gone = Directory.CreateDirectory(Path.Join(scope, "Alt")).FullName;
        var kept = Path.Join(photos, "Bild.bin");
        var direct = Path.Join(scope, "Privater Dateiname.txt");
        File.WriteAllBytes(kept, new byte[7]);
        File.WriteAllBytes(Path.Join(gone, "Alt.bin"), new byte[3]);
        File.WriteAllBytes(direct, new byte[5]);
        var profile = Path.Join(temp, "Gespeichert.txt");
        var history = new ScanHistory(profile + ".scans");

        var first = Open(root, profile);
        await Until(() => first.Compare.IsEnabled && first.Current?.Root.Bytes == 15, "Live-Stand vor dem Speichern");
        Check(history.List(default).Length == 0 && !Directory.Exists(profile + ".scans"), "Kein automatischer Speicherstand");
        first.ShowComparison(scope);
        await Until(() => first.CompareRows.Items.Count == 3 && first.HistoryForScope.IsVisible, "Zweig für gespeicherten Stand");
        Press(first.HistoryForScope);
        await Until(() => first.HistorySave.IsEnabled && first.HistoryNotice.Text == TextExtension.T("HistoryEmpty"), "Leere Historie");
        string output = Path.Join(temp, "Ordner.csv");
        MenuItem[] ExportChoices()
        {
            Press(first.HistoryCsv);
            var menu = first.HistoryCsv.ContextMenu!;
            menu.UpdateLayout();
            Check(menu.IsOpen && menu.Items.Count == 7, "CSV-Menü mit Pfaden und Tiefen");
            var choices = menu.Items.OfType<MenuItem>().ToArray();
            menu.IsOpen = false;
            return choices;
        }
        foreach (var language in LanguageCatalog.Current.Options)
        {
            first.Width = first.MinWidth;
            first.Apply(new(Scheme.Dark, 160, language.Profile, ReadOnly: true));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(first.HistoryCsv.IsEnabled && first.HistoryCsv.ActualWidth <= first.ActualWidth &&
                first.HistoryCsv.TranslatePoint(new Point(), first).Y + first.HistoryCsv.ActualHeight <= first.ActualHeight,
                "CSV im schmalen Fenster " + language.Code);
            var choices = ExportChoices();
            Check(choices.Length == 6 && choices.Select(i => i.Header).Distinct().Count() == 6,
                "Sechs eindeutige Exportoptionen " + language.Code);
        }
        first.Width = 1050;
        first.Apply(new(Scheme.Light, 100, UiLanguage.German, ReadOnly: true));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Press(first.HistoryCsv);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var popup = first.HistoryCsv.ContextMenu!;
        Snapshot(popup, "CsvMenu", 1.25);
        var entry = popup.Items.OfType<MenuItem>().First();
        int dialogs = 0;
        first.ChooseCsvPath = () => { dialogs++; return null; };
        entry.Focus();
        entry.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(entry), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent });
        await Until(() => dialogs == 1, "CSV per Tastatur auswählen");
        popup.IsOpen = false;
        first.ChooseCsvPath = () => null;
        Choose(ExportChoices()[0]);
        Check(first.HistoryCsv.IsEnabled && !File.Exists(output), "Abbruch im Dateidialog");
        first.ChooseCsvPath = () => throw new UnauthorizedAccessException();
        Choose(ExportChoices()[2]);
        Check(first.HistoryNotice.Text == TextExtension.T("CsvFailed") && !File.Exists(output), "Dialogfehler gemeldet");
        first.ChooseCsvPath = () => output;
        Choose(ExportChoices()[0]);
        await Until(() => first.HistoryNotice.Text == TextExtension.T("CsvSaved"), "Export über den Scanprozess");
        var lines = File.ReadAllLines(output);
        Check(lines.Length == 4 && lines[1] == "\".\";0;15;3;0" && lines.Contains("\".\\Fotos\";1;7;1;0") &&
            !File.ReadAllText(output).Contains(scope), "Relativ zum Vergleichszweig");
        Choose(ExportChoices()[5]);
        await Until(() => first.HistoryNotice.Text == TextExtension.T("CsvFailed"), "Bereits vorhandene Datei");
        Check(File.ReadAllLines(output).SequenceEqual(lines), "Vorhandene Datei bleibt unberührt");
        File.Delete(output);
        Choose(ExportChoices()[5]);
        await Until(() => first.HistoryNotice.Text == TextExtension.T("CsvSaved"), "Export wiederholen");
        Check(File.ReadAllLines(output).Contains($"\"{photos}\";1;7;1;0") && first.HistoryList.Items.Count == 0,
            "Vollständige Pfade, keine Speicherung im Verlauf");
        first.ChooseCsvPath = null;
        Press(first.HistorySave);
        await Until(() => first.HistoryList.Items.Count == 1 && first.HistoryNotice.Text == TextExtension.T("HistorySaved"), "Stand gespeichert");
        var original = (HistoryItem)first.HistoryList.SelectedItem;
        var payload = Path.Join(profile + ".scans", original.Id.ToString("N") + ".scan");
        Check(original.Info is { Total: 15, Count: 3 } info && info.Target == root && info.Scope == scope &&
            original.StorageBytes == new FileInfo(payload).Length && !File.ReadAllText(payload).Contains(Path.GetFileName(direct)),
            "Metadaten und gespeicherter Umfang");
        Press(first.HistorySave);
        await Until(() => first.HistoryList.Items.Count == 2 && first.HistorySave.IsEnabled, "Zwei getrennte Speicherstände");
        var otherId = ((HistoryItem)first.HistoryList.SelectedItem).Id;
        first.Close();
        await first.Saving;

        File.WriteAllBytes(kept, new byte[11]);
        File.WriteAllBytes(direct, new byte[2]);
        Directory.Delete(gone, recursive: true);
        File.WriteAllBytes(Path.Join(Directory.CreateDirectory(Path.Join(scope, "Neu")).FullName, "Heute"), new byte[13]);
        int launches = 0;
        var second = new MainWindow(empty, Prepared(profile), profile) { ShowActivated = false, Launch = _ => launches++ };
        second.Show();
        await Until(() => second.Compare.IsEnabled, "Anderes Ziel nach erneutem Start");
        Choose(MenuCommand(second, "SavedScans"));
        await Until(() => second.HistoryList.Items.Count == 2, "Gespeicherte Stände nach erneutem Start");
        void Select(Guid id) => second.HistoryList.SelectedItem = second.HistoryList.Items.Cast<HistoryItem>().Single(item => item.Id == id);
        Select(original.Id);
        Check(second.HistoryOpen.IsEnabled && !second.HistoryCompare.IsEnabled && second.HistoryReason.Text == TextExtension.T("HistoryTarget"),
            "Öffnen bei abweichendem Ziel, kein Abgleich mit fremdem Bestand");
        Press(second.HistoryOpen);
        await Until(() => second.HistoryEntries.IsVisible && second.HistoryEntries.Items.Count == 3, "Alter Stand schreibgeschützt geöffnet");
        var entries = second.HistoryEntries.Items.Cast<KeyValuePair<string, long?>>().ToDictionary();
        Check(entries["Fotos"] == 7 && entries["Alt"] == 3 && entries[""] == 5 && second.HistoryPath.Text == scope,
            "Alte Größen trotz geändertem Bestand unverändert sichtbar");
        second.HistoryEntries.SelectedIndex = 0;
        KeyDown(second.HistoryEntries, Key.Delete);
        KeyDown(second.HistoryEntries, Key.Enter);
        Check(!second.Browser.IsVisible && !second.RecyclePanel.IsVisible && File.Exists(kept) && launches == 0 &&
            second.HistoryEntries.ContextMenu == null, "Keine Dateiaktionen im gespeicherten Stand");
        Press(second.HistoryBack);
        await Until(() => second.HistoryList.IsVisible && second.HistoryList.Items.Count == 2 && second.HistorySave.IsEnabled, "Zurück zur Historie");
        second.Start(root);
        await Until(() => second.Compare.IsEnabled && second.Current?.Root.Bytes == 26, "Geänderter Live-Stand");
        Choose(MenuCommand(second, "SavedScans"));
        await Until(() => second.HistoryList.Items.Count == 2 && second.HistorySave.IsEnabled, "Gespeicherte Stände am passenden Ziel");
        Select(original.Id);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(second.Body, "staende", second.Scale.ScaleX, "artifacts/screenshots/usage");
        Press(second.HistoryCompare);
        await Until(() => second.CompareRows.Items.Count == 4, "Abgleich mit gespeichertem Stand");
        var changes = second.CompareRows.Items.Cast<ChangeRow>().ToDictionary(row => row.Name);
        Check(changes["Fotos"].Change == 4 && changes[""].Change == -3 && changes["Alt"] is { IsRemoved: true, Change: -3 } &&
            changes["Neu"] is { IsNew: true, Change: 13 } && second.CompareTotal.Text == ChangeText.Signed(11), "Abgleich mit echtem Endzustand");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(second.Body, "vergleich", second.Scale.ScaleX, "artifacts/screenshots/usage");
        Press(second.CompareBack);
        await Until(() => second.HistoryList.IsVisible && second.HistorySave.IsEnabled, "Zurück aus historischem Vergleich");
        Select(otherId);
        var damaged = Path.Join(profile + ".scans", otherId.ToString("N") + ".scan");
        File.WriteAllText(damaged, File.ReadLines(damaged).First() + "\n{}");
        Press(second.HistoryOpen);
        await Until(() => second.HistoryNotice.Text == TextExtension.T("HistoryInvalid"), "Beschädigter Stand wird abgefangen");
        Check(second.HistoryList.IsVisible && !second.HistoryEntries.IsVisible, "Keine alten Daten nach Lesefehler");
        Press(second.HistoryRemove);
        Check(second.HistoryConfirmation.IsVisible && second.HistoryKeep.IsFocused && File.Exists(damaged), "Rückfrage mit sicherer Vorauswahl");
        Check(KeyDown(second.HistoryKeep, Key.Escape) && File.Exists(damaged) && !second.HistoryConfirmation.IsVisible, "Entfernen abgebrochen");
        Press(second.HistoryRemove);
        Press(second.HistoryConfirm);
        await Until(() => second.HistoryList.Items.Count == 1 && second.HistoryNotice.Text == TextExtension.T("HistoryRemoved"), "Gezielt entfernt");
        Check(!File.Exists(damaged) && history.List(default) is [{ Id: var retained }] && retained == original.Id && File.Exists(direct),
            "Nur der ausgewählte gespeicherte Stand ist entfernt");
        second.Close();
        await second.Saving;
        Console.WriteLine("Gespeicherter Scanstand mit Neustart, Schutz bei Zielabweichung, Vergleich, Lesefehler und gezieltem Entfernen geprüft.");
    }

    static async Task ComparisonPaging(MainWindow w, string temp)
    {
        var wide = Directory.CreateDirectory(Path.Join(temp, "Viele Ordner")).FullName;
        await Task.Run(() =>
        {
            for (int i = 0; i < 180; i++) Directory.CreateDirectory(Path.Join(wide, $"Stand {i:D3}"));
        });
        w.Start(wide);
        var tree = w.Rows;
        var list = w.CompareRows;
        await Until(() => w.Current is { Scanning: false, Watching: true } && tree.Items.Count == 101, "Breiter Baum");
        tree.SelectedIndex = 0;
        Check(KeyDown(tree, Key.Right), "Zweite Baumseite");
        await Until(() => tree.Items.Count == 81 && ((Row)tree.Items[0]).Page?.Offset == 100, "Baumseite 2");
        tree.SelectedIndex = 48;
        var path = ((Row)tree.SelectedItem).FullPath;
        tree.ScrollIntoView(tree.SelectedItem);
        var scroll = Child<ScrollViewer>(tree, "")!;
        await Until(() => scroll.VerticalOffset > 0, "In Baumseite scrollen");
        double offset = scroll.VerticalOffset;

        Press(w.Compare);
        await Until(() => list.Items.Count == 100 && w.CompareNext.IsEnabled, "Erste Vergleichsseite");
        Press(w.CompareNext);
        await Until(() => list.Items.Count == 80 && !w.CompareNext.IsEnabled, "Zweite Vergleichsseite");
        Check(((ChangeRow)list.Items[0]).Name == "Stand 100" && w.ComparePrevious.IsEnabled, "Seitengrenze");
        File.WriteAllBytes(Path.Join(wide, "Stand 179", "Neu"), [1, 2]);
        await Until(() => list.Items.Count == 80 && ((ChangeRow)list.Items[0]).Name == "Stand 099", "Umsortierung durch Zuwachs");
        Press(w.ComparePrevious);
        await Until(() => list.Items.Count == 100 && ((ChangeRow)list.Items[0]).Change == 2, "Basis über Seiten erhalten");
        Press(w.CompareBack);
        await Until(() => tree.Items.Count == 81 && ((Row)tree.Items[0]).Page?.Offset == 100 &&
            (tree.SelectedItem as Row)?.FullPath == path, "Baumseite mit Auswahl wiederhergestellt");
        Check(Math.Abs(scroll.VerticalOffset - offset) < 2, "Scrollposition wiederhergestellt");

        Press(w.Compare);
        Press(w.CompareBack);
        await Until(() => tree.IsVisible && tree.Items.Count == 81, "Sofort zurück");
        Press(w.Compare);
        await Until(() => list.Items.Count == 100 && list.Items.Cast<ChangeRow>().All(row => row.Change == 0),
            "Neuer Start ohne Altwerte");
        Check(KeyDown(w.CompareBack, Key.F1), "F1 im Vergleich");
        await Until(() => w.About.IsVisible && !w.Comparison.IsVisible, "Über im Vergleich");
        File.WriteAllBytes(Path.Join(wide, "Stand 179", "Neu"), [1, 2, 3]);
        await Until(() => w.Current!.Root.Bytes == 3, "Live-Änderung während Über");
        Press(w.Back);
        await Until(() => w.Comparison.IsVisible && ((ChangeRow)list.Items[0]).Change == 1, "Vergleich nach Über erhalten");
        var oldWorker = w.WorkerId;
        Check(KeyDown(w.CompareBack, Key.F5), "F5 im Vergleich");
        await Until(() => w.WorkerId != oldWorker && w.Current is { Scanning: false, Watching: true } &&
            tree.IsVisible && w.Compare.IsEnabled && tree.Items.Count == 101, "Neuer Scan nach F5");
        var deep = Path.Join(temp, new string('A', 140), new string('B', 140));
        w.Start(Directory.CreateDirectory(deep).FullName);
        Check(!w.Compare.IsEnabled && !w.Comparison.IsVisible, "Kein Vergleich vor dem ersten vollständigen Stand");
        await Until(() => w.Current is { Scanning: false, Watching: true } && tree.Items.Count == 0 && w.Compare.IsEnabled,
            "Leerer Ordner");
        Press(w.Compare);
        await Until(() => w.Comparison.IsVisible && w.CompareMessage.IsVisible && w.CompareMessage.Text.Length > 0 &&
            w.CompareTotal.Text.Contains('0'), "Leerer Vergleich");
        Check(list.Items.Count == 0 && w.ComparePath.Text == deep && Equals(w.ComparePath.ToolTip, deep),
            "Leere Liste und vollständiger langer Pfad im Tooltip");
        Press(w.CompareBack);
        await Until(() => tree.IsVisible && tree.ItemsSource != null && w.Compare.IsEnabled, "Zurück zum leeren Baum");
    }

    static async Task ComparisonScreenshots(MainWindow w)
    {
        const long mb = 1024 * 1024;
        const string output = "artifacts/screenshots/compare";
        const string scope = @"D:\Projekte";
        var before = new Folder(scope, [F("Videos", 840), F("Bilder", 2740), F("Entwürfe", 117),
            F("Archiv", 1450), F("Vorlagen", 86)], [new("Plan.pdf", 4 * mb)], 5237 * mb, 6, 0);
        var after = new Folder(scope, [F("Videos", 2260), F("Bilder", 2930), F("Export", 624),
            F("Archiv", 910), F("Vorlagen", 86)], [new("Plan.pdf", 16 * mb)], 6826 * mb, 6, 0);
        static Folder F(string name, int size) => new(name, [], [new("Datei", size * mb)], size * mb, 1, 0);
        var model = new FolderComparison();
        var request = new CompareRequest(1, scope);
        model.Build(new(before, false, true), request, default);
        var now = new Platzblick.Core.Snapshot(after, false, true);
        var result = model.Build(now, request, default);
        Check(result.Change == result.Rows.Sum(r => r.Change), "Beispielsummen");
        w.Apply(new(Scheme.Light, 100, UiLanguage.German));
        w.ShowFrame(new(1, now, Views.Build(after, [], "", Order.Size, true, default), 0));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.Location.Text == scope && w.Compare.IsVisible && w.Compare.IsEnabled, "Einstieg über die Werkzeugleiste");
        Snapshot(w.Body, "Einstieg", w.Scale.ScaleX, output);
        Press(w.Compare);
        await Until(() => w.Comparison.IsVisible && w.CompareMessage.Text == TextExtension.T("CompareMissing") && w.ComparePath.Text == scope,
            "Vorschau vorbereiten");
        async Task Capture(string name, Scheme theme, int zoom, UiLanguage language, ComparePage page)
        {
            w.Width = zoom == 100 ? 1040 : w.MinWidth;
            w.Height = zoom == 100 ? 650 : w.MinHeight;
            w.Apply(new(theme, zoom, language));
            await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2 && Math.Abs(w.ActualHeight - w.Height) < 2,
                "Vorschaugröße");
            w.ShowFrame(new(1, now, new([], 0), 0, page));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.Comparison.IsVisible && w.ComparePath.Text == scope && w.CompareRows.Items.Count == page.Rows.Length &&
                w.CompareBack.IsVisible && w.CompareRows.ActualHeight >= 32, "Sichtbare Beispieldaten");
            Snapshot(w.Body, name, w.Scale.ScaleX, output);
        }

        await Capture("Vergleich", Scheme.Light, 100, UiLanguage.German, result);
        await Capture("Dunkel", Scheme.Dark, 100, UiLanguage.German, result);
        await Capture("English", Scheme.Light, 100, UiLanguage.English, result);
        await Capture("Italiano", Scheme.Light, 100, UiLanguage.Italian, result);
        var italian = System.Globalization.CultureInfo.GetCultureInfo("it-IT");
        Check(w.CompareSince.Text == "Variazioni dal " + result.Started.LocalDateTime.ToString("G", italian),
            "Datum und Uhrzeit des Vergleichs auf Italienisch");
        await Capture("Nederlands", Scheme.Light, 100, UiLanguage.Dutch, result);
        var dutch = System.Globalization.CultureInfo.GetCultureInfo("nl-NL");
        Check(w.CompareSince.Text == "Wijzigingen sinds " + result.Started.LocalDateTime.ToString("G", dutch),
            "Datum und Uhrzeit des Vergleichs auf Niederländisch");
        await Capture("Polski", Scheme.Light, 100, UiLanguage.Polish, result);
        var polish = System.Globalization.CultureInfo.GetCultureInfo("pl-PL");
        Check(w.CompareSince.Text == "Zmiany od " + result.Started.LocalDateTime.ToString("G", polish),
            "Datum und Uhrzeit des Vergleichs auf Polnisch");
        await Capture("Ukrainian", Scheme.Light, 100, UiLanguage.Ukrainian, result);
        var ukrainian = System.Globalization.CultureInfo.GetCultureInfo("uk-UA");
        Check(w.CompareSince.Text == "Зміни з " + result.Started.LocalDateTime.ToString("G", ukrainian),
            "Datum und Uhrzeit des Vergleichs auf Ukrainisch");
        await Capture("Turkish", Scheme.Light, 100, UiLanguage.Turkish, result);
        var turkish = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        Check(w.CompareSince.Text == result.Started.LocalDateTime.ToString("G", turkish) + " sonrası değişiklikler",
            "Datum und Uhrzeit des Vergleichs auf Türkisch");
        await Capture("Swedish", Scheme.Light, 100, UiLanguage.Swedish, result);
        var swedish = System.Globalization.CultureInfo.GetCultureInfo("sv-SE");
        Check(w.CompareSince.Text == "Ändringar sedan " + result.Started.LocalDateTime.ToString("G", swedish),
            "Datum und Uhrzeit des Vergleichs auf Schwedisch");
        await Capture("Romanian", Scheme.Light, 100, UiLanguage.Romanian, result);
        var romanian = System.Globalization.CultureInfo.GetCultureInfo("ro-RO");
        Check(w.CompareSince.Text == "Modificări din " + result.Started.LocalDateTime.ToString("G", romanian),
            "Datum und Uhrzeit des Vergleichs auf Rumänisch");
        await Capture("Indonesian", Scheme.Light, 100, UiLanguage.Indonesian, result);
        var indonesian = System.Globalization.CultureInfo.GetCultureInfo("id-ID");
        Check(w.CompareSince.Text == "Perubahan sejak " + result.Started.LocalDateTime.ToString("G", indonesian),
            "Datum und Uhrzeit des Vergleichs auf Indonesisch");
        await Capture("Greek", Scheme.Light, 100, UiLanguage.Greek, result);
        var greek = System.Globalization.CultureInfo.GetCultureInfo("el-GR");
        Check(w.CompareSince.Text == "Αλλαγές από " + result.Started.LocalDateTime.ToString("G", greek),
            "Datum und Uhrzeit des Vergleichs auf Griechisch");
        await Capture("Malay", Scheme.Light, 100, UiLanguage.Malay, result);
        var malay = System.Globalization.CultureInfo.GetCultureInfo("ms-MY");
        Check(w.CompareSince.Text == "Perubahan sejak " + result.Started.LocalDateTime.ToString("G", malay),
            "Datum und Uhrzeit des Vergleichs auf Malaiisch");
        await Capture("Thai", Scheme.Light, 100, UiLanguage.Thai, result);
        var thai = System.Globalization.CultureInfo.GetCultureInfo("th-TH");
        Check(w.CompareSince.Text == "การเปลี่ยนแปลงตั้งแต่ " + result.Started.LocalDateTime.ToString("G", thai),
            "Datum und Uhrzeit des Vergleichs auf Thai");
        await Capture("SimpChinese", Scheme.Light, 100, UiLanguage.SimpChinese, result);
        var simplified = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");
        Check(w.CompareSince.Text == "自 " + result.Started.LocalDateTime.ToString("G", simplified) + " 以来的变化",
            "Datum und Uhrzeit des Vergleichs auf vereinfachtem Chinesisch");
        await Capture("Korean", Scheme.Light, 100, UiLanguage.Korean, result);
        var korean = System.Globalization.CultureInfo.GetCultureInfo("ko-KR");
        Check(w.CompareSince.Text == result.Started.LocalDateTime.ToString("G", korean) + " 이후 변경 사항",
            "Datum und Uhrzeit des Vergleichs auf Koreanisch");
        await Capture("Arabic", Scheme.Light, 100, UiLanguage.Arabic, result);
        var arabic = System.Globalization.CultureInfo.GetCultureInfo("ar-EG");
        Check(w.CompareSince.Text == "التغييرات منذ " + result.Started.LocalDateTime.ToString("G", arabic),
            "Datum und Uhrzeit des Vergleichs auf Arabisch");
        await Capture("Hebrew", Scheme.Light, 100, UiLanguage.Hebrew, result);
        var hebrew = System.Globalization.CultureInfo.GetCultureInfo("he-IL");
        Check(w.CompareSince.Text == "שינויים מאז " + result.Started.LocalDateTime.ToString("G", hebrew),
            "Datum und Uhrzeit des Vergleichs auf Hebräisch");
        await Capture("TradChinese", Scheme.Light, 100, UiLanguage.TradChinese, result);
        var traditional = System.Globalization.CultureInfo.GetCultureInfo("zh-TW");
        Check(w.CompareSince.Text == "自 " + result.Started.LocalDateTime.ToString("G", traditional) + " 以來的變化",
            "Datum und Uhrzeit des Vergleichs auf traditionellem Chinesisch");
        await Capture("Japanese", Scheme.Light, 100, UiLanguage.Japanese, result);
        var japanese = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
        Check(w.CompareSince.Text == result.Started.LocalDateTime.ToString("G", japanese) + " 以降の変化",
            "Datum und Uhrzeit des Vergleichs auf Japanisch");
        await Capture("Vietnamese", Scheme.Light, 100, UiLanguage.Vietnamese, result);
        var vietnamese = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
        Check(w.CompareSince.Text == "Thay đổi từ " + result.Started.LocalDateTime.ToString("G", vietnamese),
            "Datum und Uhrzeit des Vergleichs auf Vietnamesisch");
        await Capture("Czech", Scheme.Light, 100, UiLanguage.Czech, result);
        var czech = System.Globalization.CultureInfo.GetCultureInfo("cs-CZ");
        Check(w.CompareSince.Text == "Změny od " + result.Started.LocalDateTime.ToString("G", czech),
            "Datum und Uhrzeit des Vergleichs auf Tschechisch");
        await Capture("Russian", Scheme.Light, 100, UiLanguage.Russian, result);
        var russian = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        Check(w.CompareSince.Text == "Изменения с " + result.Started.LocalDateTime.ToString("G", russian),
            "Datum und Uhrzeit des Vergleichs auf Russisch");
        var partial = now with { Root = after with { Skipped = 1 } };
        var incomplete = model.Build(partial, request, default);
        await Capture("Schmal", Scheme.Dark, 160, UiLanguage.German, result);
        await Capture("Partial", Scheme.Dark, 160, UiLanguage.English, incomplete);
        Check(w.CompareMessage.IsVisible && w.CompareTotal.Text.Contains('—'), "Unvollständige Summe gekennzeichnet");
    }
}
