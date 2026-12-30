using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static void CheckBookmarkTable()
    {
        const string unc = @"\\server\Bilder\דוח (2)\مايو\=Preis; Café.jpg";
        BookmarkRow[] rows = [
            new(new(unc, false), 0, true, false),
            new(new(@"D:\Fotos", true), 1234567890123, false, true),
            new(new("D:\\Fotos\\a\u202eb.jpg", false), null, false, false),
            new(new("=1+1\tZelle\r\nZeile\0", false), 8, false, false),
            new(new(@"D:\" + new string('a', 450) + @"\Bilder", true), 7, true, true)
        ];
        var report = new BookmarkReport(rows, 1234567890131);
        var lines = BookmarkText.Table(report, false).Split("\r\n");
        Check(lines.Length == rows.Length + 1 && lines.All(line => line.Split('\t').Length == 5), "Fünf Spalten");
        Check(lines[1] == $"{unc}\tDatei\t0\t0\tIn gemerktem Ordner enthalten" &&
            lines[2] == "D:\\Fotos\tOrdner\t1234567890123\t1234567890123\tInhalt teilweise übersprungen" &&
            lines[3] == "D:\\Fotos\\a<U+202E>b.jpg\tDatei\t\t\tIm Scan nicht gefunden" &&
            lines[4].StartsWith("'=1+1<U+0009>Zelle<U+000D><U+000A>Zeile<U+0000>\t", StringComparison.Ordinal) &&
            lines[5] == rows[4].Target.Path + "\tOrdner\t7\t0\tInhalt teilweise übersprungen · In gemerktem Ordner enthalten",
            "Originale, unbekannte Größen, sichtbare Steuerzeichen, lange Pfade und Überschneidungen");
        Check(lines.Skip(1).Sum(s => long.TryParse(s.Split('\t')[3], out long n) ? n : 0) == report.Bytes,
            "Anrechenbare Größen ergeben die Gesamtsumme");
        Check(BookmarkText.Table(report, true).Split("\r\n").Skip(1).All(s => s.Contains("\tTeilergebnis")),
            "Laufender und angehaltener Scan liefern gekennzeichnete Teilwerte");
    }

    static async Task BookmarkTests(string temp)
    {
        var test = Directory.CreateDirectory(Path.Join(temp, nameof(BookmarkTests))).FullName;
        var root = Directory.CreateDirectory(Path.Join(test, "Bestand")).FullName;
        var parent = Directory.CreateDirectory(Path.Join(root, "Bilder")).FullName;
        var nested = Directory.CreateDirectory(Path.Join(parent, "Reise")).FullName;
        var neighbor = Directory.CreateDirectory(Path.Join(root, "Bilder alt")).FullName;
        var file = new TreeTarget(Path.Join(nested, "Ziel.jpg"), false);
        var twin = new TreeTarget(Path.Join(neighbor, "Ziel.jpg"), false);
        var folder = new TreeTarget(parent, true);
        var child = new TreeTarget(nested, true);
        var files = new Dictionary<string, byte[]>
        {
            [file.Path] = [],
            [twin.Path] = [.. Enumerable.Repeat((byte)17, 17)],
            [Path.Join(nested, "Berg.jpg")] = [1, 2, 3, 4, 5],
            [Path.Join(parent, "Plan.pdf")] = [.. Enumerable.Repeat((byte)11, 11)]
        };
        foreach (var (path, data) in files) File.WriteAllBytes(path, data);
        var other = Directory.CreateDirectory(Path.Join(test, "Anderes Ziel")).FullName;
        for (int i = 0; i <= PageInfo.Limit; i++) Directory.CreateDirectory(Path.Join(other, $"Ordner {i:D3}"));

        var profile = Path.Join(test, "Profil.txt");
        var prefs = new Preferences(Scheme.Dark, 100, UiLanguage.German);
        Check(prefs.Save(profile), "Testprofil für Merkliste");
        var client = Prepared(profile);
        client.Install = (_, token) => Task.Delay(-1, token);
        Check(UpdateSettings.Edit(profile, s => s with { Available = new Version(100, 0, 0) }), "Testupdate für Merkliste");
        int launches = 0;
        bool busy = false;
        string? copied = null;
        var w = new MainWindow(root, client, profile)
        {
            Elevated = false, ShowActivated = false, Launch = _ => Interlocked.Increment(ref launches),
            SetClipboardText = text =>
            {
                if (busy) throw new System.Runtime.InteropServices.ExternalException();
                copied = text;
            }
        };
        w.Show();
        var rows = w.Rows;
        var marks = w.BookmarkRows;
        Row? Find(TreeTarget target) => rows.Items.Cast<Row>()
            .SingleOrDefault(r => r.FullPath == target.Path && r.IsFolder == target.IsFolder);
        BookmarkRow? Mark(TreeTarget target) => marks.Items.Cast<BookmarkRow>().SingleOrDefault(r => r.Target == target);
        bool Ready(string path) => w.Current is { Scanning: false, Watching: true } && w.Current.Root.Name == path;
        bool Count(int count) => w.BookmarkCount.Text == (count == 0 ? "" : count.ToString(Display.Culture));
        Task VisibleReport(int count, long bytes, string message) => Until(() => w.BookmarkDetails.IsVisible &&
            Count(count) && marks.Items.Count == count && w.BookmarkTotal.Text == Display.Size(bytes), message);
        Task OpenList(int count, long bytes, string message)
        {
            Check(w.BookmarkButton.IsVisible && w.BookmarkButton.IsEnabled, "Einstieg Merkliste");
            Press(w.BookmarkButton);
            return VisibleReport(count, bytes, message);
        }
        MenuItem Command(TreeTarget target, string key)
        {
            rows.SelectedItem = Find(target);
            Check(rows.SelectedItem != null && w.PrepareRowMenu(), "Kontextmenü für " + target.Path);
            var menu = rows.ContextMenu!.Items.OfType<MenuItem>().ToArray();
            var item = menu.Single(i => Equals(i.Header, T(key)));
            Check(item.IsEnabled && item.InputGestureText == (Display.Culture.TwoLetterISOLanguageName == "de" ? "Strg+M" : "Ctrl+M") &&
                !menu.Any(i => Equals(i.Header, T(key == "BookmarkAdd" ? "BookmarkForget" : "BookmarkAdd"))),
                "Passende Aktion und Tastenkürzel für " + target.Path);
            return item;
        }
        void SelectMark(TreeTarget target)
        {
            marks.SelectedItem = Mark(target);
            Check(marks.SelectedItem is BookmarkRow row && row.Target == target && w.BookmarkRemove.IsEnabled,
                "Exakte Auswahl in der Merkliste " + target.Path);
        }
        void CheckMark(TreeTarget target, long? bytes, bool included = false, bool incomplete = false) =>
            Check(Mark(target) is { } mark && mark.Bytes == bytes && mark.IncludedInParent == included &&
                mark.Incomplete == incomplete, "Größe und Status für " + target.Path);
        Task BackTo(string tag, TreeTarget? selected = null) => Until(() => !w.BookmarkDetails.IsVisible &&
            rows.IsVisible && Equals(rows.Tag, tag) && (selected == null || rows.SelectedItem is Row row &&
                row.FullPath == selected.Path && row.IsFolder == selected.IsFolder), "Rückkehr zur vorherigen Ansicht");
        async Task Destination(TreeTarget target)
        {
            await BackTo("", target);
            await Until(() => rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem) is ListBoxItem { IsVisible: true },
                "Zielzeile sichtbar " + target.Path);
            var container = (ListBoxItem)rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem);
            Check(rows.IsKeyboardFocusWithin || rows.IsFocused || container.IsFocused, "Fokus im Baum");
            Check(w.Search.Text == "" && !w.FileSummary.IsVisible && !w.TypeDetails.IsVisible &&
                !w.RecyclePanel.IsVisible, "Baum ohne Filter oder Löschvorschau");
        }

        await Until(() => Ready(root) && w.Current!.Root.FileCount == 4 && w.InstallUpdate.IsVisible,
            "Bestand für Merkliste im normalen Fenster");
        CheckBookmarkTable();
        var worker = w.WorkerId;
        await OpenList(0, 0, "Leere Merkliste auf Deutsch");
        ModifiedKey(w, ModifierKeys.Control, Key.C);
        Check(copied == null && !w.BookmarkCopy.IsVisible && !w.BookmarkCopy.IsEnabled, "Leere Liste kopiert nichts");
        Check(!w.BookmarkJump.IsEnabled && !w.BookmarkRemove.IsEnabled && w.BookmarkBack.IsEnabled, "Leere Merkliste ohne Zeilenaktionen");
        Press(w.BookmarkBack);
        await BackTo("");

        var addFolder = Command(folder, "BookmarkAdd");
        string germanAdd = (string)addFolder.Header;
        Choose(addFolder);
        Choose(addFolder);
        Check(Count(1) && w.Status.Text == T("BookmarkAdded", Path.GetFileName(folder.Path)),
            "Bestätigung für einmaliges Hinzufügen trotz wiederholtem Menübefehl");
        ModifiedKey(w, ModifierKeys.Control, Key.M);
        Check(Count(0) && w.Status.Text == T("BookmarkRemoved", Path.GetFileName(folder.Path)), "Strg+M entfernt markierten Ordner");
        ModifiedKey(w, ModifierKeys.Control, Key.M);
        Check(Count(1), "Strg+M merkt den Ordner erneut");
        w.Toggle(Find(folder)!);
        await Until(() => Find(child) != null, "Gemerkter Elternordner geöffnet");
        w.Toggle(Find(child)!);
        await Until(() => Find(file) != null, "Kind und Nullbyte-Datei im Baum");
        rows.SelectedItem = Find(file);
        ModifiedKey(w, ModifierKeys.Control, Key.M);
        Choose(Command(child, "BookmarkAdd"));
        await OpenList(3, 16, "Elternordner zuerst, untergeordnete Einträge zählen einmal");
        CheckMark(folder, 16);
        CheckMark(child, 5, included: true);
        CheckMark(file, 0, included: true);
        busy = true;
        Press(w.BookmarkCopy);
        Check(copied == null && w.Status.Text == T("CopyError"), "Belegte Zwischenablage");
        busy = false;
        ModifiedKey(w, ModifierKeys.Control, Key.C);
        Check(copied == "Pfad\tArt\tGröße (Bytes)\tIn der Summe (Bytes)\tHinweis\r\n" +
            $"{parent}\tOrdner\t16\t16\t\r\n{file.Path}\tDatei\t0\t0\tIn gemerktem Ordner enthalten\r\n" +
            $"{nested}\tOrdner\t5\t0\tIn gemerktem Ordner enthalten" &&
            w.Status.Text == T("BookmarkCopied") && w.WorkerId == worker, "Neuversuch per Strg+C in sichtbarer Reihenfolge");
        Press(w.BookmarkBack);
        await BackTo("", child);
        ModifiedKey(w, ModifierKeys.Control, Key.C);
        Check(copied == child.Path, "Strg+C im Baum kopiert nur den Pfad");
        var forgetFolder = Command(folder, "BookmarkForget");
        string germanForget = (string)forgetFolder.Header;
        Choose(forgetFolder);
        await OpenList(2, 5, "Elternordner über Baum entfernt, Unterordner zählt");
        CheckMark(child, 5);
        CheckMark(file, 0, included: true);
        SelectMark(child);
        Check(KeyDown(marks, Key.Delete), "Entf in der Merkliste");
        Press(w.BookmarkCopy);
        Check(!w.BookmarkCopy.IsEnabled && copied == child.Path, "Kein altes Ergebnis nach Entfernen");
        await VisibleReport(1, 0, "Nach Entfernen des Unterordners zählt die Nullbyte-Datei");
        CheckMark(file, 0);
        Press(w.BookmarkCopy);
        Check(copied!.EndsWith($"\r\n{file.Path}\tDatei\t0\t0\t", StringComparison.Ordinal), "Nullbyte-Datei übernommen");
        Check(!w.RecyclePanel.IsVisible && Directory.Exists(nested) && File.Exists(file.Path), "Entf ändert nur die Merkliste");
        Press(w.BookmarkBack);
        await BackTo("", folder);
        Choose(Command(child, "BookmarkAdd"));
        Choose(Command(folder, "BookmarkAdd"));
        await OpenList(3, 16, "Kind zuerst, gleiche Summe");
        Press(w.BookmarkBack);
        await BackTo("", folder);

        w.Apply(prefs with { GroupBelow = 1 << 20 });
        await Until(() => rows.Items.Cast<Row>().Any(r => r.IsGroup), "Gruppierte Testdateien");
        rows.SelectedItem = rows.Items.Cast<Row>().Single(r => r.IsGroup);
        Check(!w.PrepareRowMenu() && Count(3), "Gruppe ist kein Merkziel");
        w.Apply(prefs);
        w.Search.Text = "Ziel";
        await Until(() => rows.Tag is "Search" && rows.Items.Count == 2 && Find(file) != null && Find(twin) != null,
            "Zwei gleichnamige Suchtreffer");
        Command(file, "BookmarkForget");
        Choose(Command(twin, "BookmarkAdd"));
        await OpenList(4, 33, "Namenspräfix Bilder alt gehört nicht zum Ordner Bilder");
        CheckMark(twin, 17);
        Press(w.BookmarkCopy);
        Check(copied!.Contains(file.Path + "\tDatei\t0\t0\t") && copied.Contains(twin.Path + "\tDatei\t17\t17\t"),
            "Gleichnamige Treffer getrennt");
        Check(KeyDown(marks, Key.Escape), "Esc in der Merkliste");
        await BackTo("Search", twin);
        Check(w.Search.Text == "Ziel", "Suchtext und Auswahl nach Rückkehr");

        w.Apply(prefs with { Language = UiLanguage.English, Theme = Scheme.Light, ReadOnly = true });
        Press(w.Clear);
        await Until(() => rows.Tag is "" && Find(folder) != null, "Baum im englischen Lesemodus");
        Press(w.Largest);
        await Until(() => rows.Tag is "Largest" && rows.Items.Count == 4 && w.FileExtension.IsVisible,
            "Größte Dateien");
        w.FileExtension.Text = ".jpg";
        w.Search.Text = "Ziel";
        await Until(() => rows.Items.Count == 2 && Find(file) != null && Find(twin) != null, "Gefilterte größte Dateien");
        var englishForget = Command(file, "BookmarkForget");
        Check(Display.Culture.TwoLetterISOLanguageName == "en" && !Equals(englishForget.Header, germanForget) &&
            w.ReadMode.IsChecked == true, "Englischer Menübefehl im Lesemodus");
        Choose(englishForget);
        await OpenList(3, 33, "Aus größten Dateien entfernt");
        Press(w.BookmarkBack);
        await BackTo("Largest", file);
        Check(w.FileExtension.Text == ".jpg" && w.Search.Text == "Ziel", "Beide Filter nach Rückkehr erhalten");
        Press(w.FileBack);
        await BackTo("");
        Press(w.Types);
        await Until(() => w.TypeRows.IsVisible && w.TypeRows.Items.Count == 2, "Dateitypübersicht");
        w.TypeRows.SelectedItem = w.TypeRows.Items.Cast<TypeRow>().Single(r => r.Extension == ".jpg");
        Press(w.TypeOpen);
        await Until(() => rows.Tag is "Largest" && !w.FileExtension.IsVisible && rows.Items.Count == 3 && Find(file) != null,
            "Treffer für Dateityp JPG");
        Check(!Equals(Command(file, "BookmarkAdd").Header, germanAdd), "Englischer Befehl für Typ-Treffer");
        ModifiedKey(w, ModifierKeys.Control, Key.M);
        await OpenList(4, 33, "Typ-Treffer im Lesemodus aufgenommen");
        CheckMark(file, 0, included: true);

        var moved = Path.Join(nested, "Umbenannt.jpg");
        File.Move(file.Path, moved);
        await Until(() => Mark(file) is { Bytes: null, IncludedInParent: false }, "Umbenannter Eintrag bleibt als fehlend gemerkt");
        SelectMark(file);
        Check(!w.BookmarkJump.IsEnabled, "Fehlende Datei hat keinen Sprung");
        Press(w.BookmarkCopy);
        Check(copied!.Contains(file.Path + "\tFile\t\t\t" + T("BookmarkMissing")), "Fehlende Datei im Lesemodus");
        KeyDown(marks, Key.Enter);
        Check(w.BookmarkDetails.IsVisible && Mark(twin) is { Bytes: 17 } && marks.SelectedItem is BookmarkRow missing &&
            missing.Target == file && w.Status.Text != T("Locating"), "Kein Sprung zum gleichnamigen Nachbarn");
        Directory.CreateDirectory(file.Path);
        var replacement = Path.Join(file.Path, "Ordnerinhalt.txt");
        File.WriteAllBytes(replacement, new byte[23]);
        await VisibleReport(4, 56, "Ersatzordner ändert die Elternsumme");
        CheckMark(file, null);
        Check(!w.BookmarkJump.IsEnabled, "Gleicher Pfad anderer Art bleibt ohne Sprung");
        File.Delete(replacement);
        Directory.Delete(file.Path);
        File.Move(moved, file.Path);
        await VisibleReport(4, 33, "Datei nach gleichem Pfad und gleicher Art wieder zugeordnet");
        await Until(() => Mark(file) is { Bytes: 0 } && w.BookmarkJump.IsEnabled, "Sprung nach Wiederkehr verfügbar");

        var offline = Path.Join(nested, "Ausgelassen.dat");
        File.WriteAllBytes(offline, new byte[29]);
        File.SetAttributes(offline, FileAttributes.Offline);
        await Until(() => Mark(folder) is { Bytes: 16, Incomplete: true } &&
            Mark(child) is { Bytes: 5, IncludedInParent: true, Incomplete: true }, "Ausgelassene Datei in beiden Ordnern gekennzeichnet");
        Check(w.BookmarkTotal.Text == Display.Size(33) && w.BookmarkInfo.Text == T("BookmarkPartial", 4, BookmarkReport.Limit),
            "Summe des bekannten Bestands und Hinweis auf Teilergebnis");
        Press(w.BookmarkCopy);
        Check(copied!.Contains(nested + "\tFolder\t5\t0\t" + T("BookmarkIncomplete") + " · " + T("BookmarkIncluded")),
            "Beide Hinweise im Teilergebnis kopiert");
        File.Delete(offline);
        await Until(() => Mark(folder) is { Incomplete: false } && Mark(child) is { Incomplete: false },
            "Wieder vollständige Ordner");

        SelectMark(file);
        Press(w.BookmarkJump);
        Check(!w.BookmarkCopy.IsEnabled, "Kein Kopieren während eines Sprungs");
        Check(w.Status.Text == T("Locating") && KeyDown(marks, Key.Escape), "Laufenden Sprung abbrechen");
        await Until(() => w.BookmarkDetails.IsVisible && w.Status.Text != T("Locating") && w.BookmarkJump.IsEnabled,
            "Abbruch erhält Liste und Ziel");
        Press(w.BookmarkJump);
        SelectMark(twin);
        await Until(() => w.BookmarkDetails.IsVisible && w.Status.Text != T("Locating") && w.BookmarkJump.IsEnabled,
            "Neue Auswahl hat Vorrang vor älterem Sprung");
        Check(marks.SelectedItem is BookmarkRow latest && latest.Target == twin, "Neue Auswahl bleibt erhalten");
        SelectMark(file);
        Press(w.BookmarkJump);
        // Der Index kann sich seit der zuletzt gezeigten Merklisten-Zeile verändert haben.
        w.ShowFrame(new(1, w.Current!, new([], 0), 0));
        Check(w.BookmarkDetails.IsVisible && w.Status.Text == T("FolderMissing", Path.GetFileName(file.Path)),
            "Verlust erst beim Auflösen des Sprungs gemeldet");
        await Until(() => Mark(file) is { Bytes: 0 } && w.BookmarkJump.IsEnabled, "Liste nach fehlgeschlagenem Sprung");

        Press(w.BookmarkJump);
        Press(w.InstallUpdate);
        await Until(() => client.Installs == 1 && !w.BookmarkJump.IsEnabled && w.Status.Text != T("Locating"),
            "Simulierter Download unterbricht Sprung");
        Press(w.DismissUpdate);
        await Until(() => w.UpdateText.Text == T("UpdateCancelled") && w.BookmarkJump.IsEnabled, "Nach Updateabbruch wieder bereit");
        client.Install = (_, _) => Task.FromException(new IOException("Simulierter Downloadfehler"));
        Press(w.InstallUpdate);
        await Until(() => client.Installs == 2 && w.UpdateText.Text == T("InstallFailed") && w.BookmarkJump.IsEnabled,
            "Nach Updatefehler bleibt Merkliste benutzbar");
        Press(w.DismissUpdate);
        SelectMark(file);
        Check(KeyDown(marks, Key.Enter), "Eingabe startet den Sprung");
        await Destination(file);
        Check(w.WorkerId == worker && w.Location.Text == root && Count(4) && w.ReadMode.IsChecked == true,
            "Exakter Fundort im selben Scan und Lesemodus");
        Press(w.ByName);
        await Until(() => Find(folder) is { Expanded: true } && Find(child) is { Expanded: true }, "Zielzweig geöffnet");

        w.Stop();
        await OpenList(4, 33, "Merkliste zeigt den angehaltenen Stand");
        Press(w.BookmarkCopy);
        Check(copied!.Split("\r\n").Skip(1).All(s => s.Contains(T("Partial"))), "Angehaltener Stand gekennzeichnet");
        Check(w.Status.Text == T("BookmarkCopied") && w.WorkerId == worker, "Bestätigung ohne erneuten Scan");
        await Until(() => w.Status.Text == T("Incomplete"), "Nach der Kopierbestätigung erscheint wieder der Scanstatus");
        SelectMark(twin);
        Press(w.BookmarkJump);
        await Destination(twin);
        Check(w.Status.Text == T("Incomplete") && w.WorkerId == worker, "Sprung startet den gestoppten Scan nicht neu");
        Check(KeyDown(rows, Key.F5), "F5 verarbeitet");
        await Until(() => Ready(root) && w.WorkerId != worker && Count(4), "F5 behält die Einträge bei gleichem Ziel");
        await OpenList(4, 33, "Summe nach F5 erneut berechnet");
        foreach (var target in new[] { file, twin, folder, child })
            Check(Mark(target) != null, "Eintrag nach F5 " + target.Path);
        SelectMark(folder);
        Press(w.BookmarkRemove);
        await VisibleReport(3, 22, "Entfernen-Schaltfläche zählt Unterordner separat");
        CheckMark(child, 5);
        CheckMark(file, 0, included: true);

        string? secondTable = null;
        var independent = new MainWindow(root, new FakeUpdates(), profile)
        {
            Elevated = true, ShowActivated = false, SetClipboardText = text => secondTable = text
        };
        independent.Show();
        await Until(() => independent.Current is { Scanning: false, Watching: true } &&
            independent.ReadMode.IsEnabled && independent.BookmarkButton.IsVisible, "Zweites Fenster mit simulierten erhöhten Rechten");
        independent.Apply(prefs with { Language = UiLanguage.English, Theme = Scheme.Light, ReadOnly = true });
        Press(independent.BookmarkButton);
        await Until(() => independent.BookmarkDetails.IsVisible && independent.BookmarkTotal.Text == Display.Size(0),
            "Eigenständige Liste im zweiten Fenster");
        Check(independent.BookmarkCount.Text == "" && independent.BookmarkRows.Items.Count == 0 && Count(3),
            "Neues Fenster am selben Ziel beginnt mit leerer Merkliste");
        Press(independent.BookmarkBack);
        independent.Rows.SelectedItem = independent.Rows.Items.Cast<Row>().Single(r => r.FullPath == folder.Path);
        ModifiedKey(independent, ModifierKeys.Control, Key.M);
        Press(independent.BookmarkButton);
        await Until(() => independent.BookmarkRows.Items.Cast<BookmarkRow>().SingleOrDefault()?.Target == folder &&
            independent.BookmarkTotal.Text == Display.Size(16), "Merken im zweiten Fenster im Lesemodus");
        Check(Count(3) && Mark(folder) == null, "Änderungen bleiben auf das jeweilige Fenster beschränkt");
        Press(independent.BookmarkCopy);
        Check(secondTable!.Split("\r\n").Length == 2 && secondTable.Contains(folder.Path + "\tFolder\t16\t16\t") &&
            copied!.Split("\r\n").Length == 5, "Zwei unabhängige Tabellen");
        independent.Close();
        await independent.Saving;

        SelectMark(twin);
        Press(w.BookmarkJump);
        w.Start(other);
        await Until(() => Ready(other) && !w.BookmarkDetails.IsVisible && Count(0) && rows.IsVisible &&
            rows.Items.Cast<Row>().Any(r => r.Page != null), "Zielwechsel verwirft Liste und laufenden Sprung");
        Check(rows.SelectedItem == null && Find(twin) == null, "Kein verspäteter Sprung in altes Ziel");
        rows.SelectedItem = rows.Items.Cast<Row>().Single(r => r.Page != null);
        Check(!w.PrepareRowMenu() && Count(0), "Seitenzeile ist kein Merkziel");
        await OpenList(0, 0, "Leere Merkliste für anderes Ziel");
        copied = null;
        Press(w.BookmarkCopy);
        Check(copied == null && !w.BookmarkCopy.IsEnabled, "Zielwechsel gibt keine alten Einträge aus");
        w.Start(root);
        await Until(() => Ready(root) && Count(0) && !w.BookmarkDetails.IsVisible, "Altes Ziel wird ohne alte Merkliste erneut geöffnet");

        w.Close();
        Check(await w.Saving, "Testprofil gespeichert");
        Check(files.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) &&
            files.All(entry => File.ReadAllBytes(entry.Key).SequenceEqual(entry.Value)) &&
            new[] { parent, nested, neighbor }.ToHashSet(StringComparer.Ordinal)
                .SetEquals(Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)),
            "Datei- und Ordnerbestand nach allen Merklisten-Aktionen unverändert");
        Check(Volatile.Read(ref launches) == 0, "Alle Sprünge bleiben im eigenen Fenster");
        Check(!File.ReadAllText(profile).Contains(file.Path, StringComparison.Ordinal), "Kein Merkziel im Profil");
        Console.WriteLine("Merkliste in Baum, Suche, größten Dateien und Typ-Treffern samt Live-Änderungen und exaktem Sprung geprüft.");
    }
}
