using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static void HiddenLabels()
    {
        foreach (var name in new[] { "Foto ÄÖÜß.jpg", "Cafe\u0301", "👩🏽‍💻", "👩‍❤️‍👩", "می\u200Cروم", "תמונות (21)", "تقرير.pdf", "Bericht[U+200E].pdf" })
        {
            string label = Display.FileLabel(name, out bool hidden);
            Check(!hidden && label.Replace("\u200E", "") == name, "Keine Warnung für " + name);
        }
        foreach (char c in "\u00AD\u061C\u180E\u200B\u200C\u200D\u200E\u200F\u2028\u2029\u202A\u202B\u202C\u202D\u202E" +
            "\u2060\u2061\u2062\u2063\u2064\u2066\u2067\u2068\u2069\u206A\u206B\u206C\u206D\u206E\u206F\uFEFF")
        {
            string token = $"<U+{(int)c:X4}>";
            string name = $"{c}Bericht{c}.pdf{c}";
            string label = Display.FileLabel(name, out bool hidden);
            Check(hidden && label.Replace("\u200E", "") == $"{token}Bericht{token}.pdf{token}",
                "Markierung am Anfang, vor der Endung und am Ende " + token);
        }
        Check(Display.FileLabel("a\u202Eb\u202C.pdf") == "a<U+202E>b<U+202C>.pdf", "Endung sichtbar");
        Check(Display.FileLabel(@"\\host\صور" + "\u200F" + @"\Büro\Datei").Replace("\u200E", "") ==
            @"\\host\صور<U+200F>\Büro\Datei", "Richtungszeichen im UNC-Ordner");
    }

    static async Task HiddenNames(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Berichte")).FullName;
        var plain = Path.Join(root, "Bericht.pdf");
        var marked = Path.Join(root, "Bericht\u200E.pdf");
        const string shown = "Bericht<U+200E>.pdf";
        File.WriteAllBytes(plain, [1, 2, 3]);
        File.WriteAllBytes(marked, [4, 5, 6]);
        string? copied = null;
        var launched = new TaskCompletionSource<ProcessStartInfo>();
        var profile = Path.Join(temp, "hidden.txt");
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false,
            SetClipboardText = path => copied = path,
            Launch = info => launched.TrySetResult(info)
        };
        w.Show();
        var rows = w.Rows;
        Row Entry(string path) => rows.Items.Cast<Row>().Single(r => r.FullPath == path);
        MenuItem Command(string path, string key)
        {
            rows.SelectedItem = Entry(path);
            Check(w.PrepareRowMenu(), "Kontextmenü");
            return rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, T(key)));
        }
        try
        {
            await Until(() => w.Current?.Watching == true && rows.Items.Count == 2, "Zwei gleich große Originale");
            string? Title(string path) => Child<TextBlock>(rows.ItemContainerGenerator.ContainerFromItem(Entry(path)), "FileName")?.Text;
            Check(Title(plain) == "Bericht.pdf" && Title(marked) == shown, "Eindeutige Zeilen");
            Snapshot(w, "HiddenNames");
            Choose(Command(marked, "Copy"));
            Check(copied == marked && w.Status.Text == T("Copied"), "Originalpfad mit U+200E kopiert");
            Choose(Command(marked, "Go"));
            Check((await launched.Task.WaitAsync(Limit)).Arguments == $"/select,\"{marked}\"", "Explorer erhält U+200E");
            Choose(Command(marked, "BookmarkAdd"));
            Press(w.BookmarkButton);
            await Until(() => w.BookmarkRows.Items.Count == 1, "Markiertes Ziel merken");
            var bookmark = (BookmarkRow)w.BookmarkRows.Items[0];
            Check(bookmark.Target.Path == marked && new BookmarkText().Convert(bookmark, typeof(string), "name", Display.Culture).Equals(shown),
                "Originalziel und Anzeige in der Merkliste");
            Press(w.BookmarkBack);
            await Until(() => rows.IsVisible && rows.Items.Count == 2, "Zurück zu den Berichten");
            Press(w.Largest);
            await Until(() => rows.Tag is "Largest" && rows.Items.Count == 2, "Beide Dateien in größten Dateien");
            var large = (ListBoxItem)rows.ItemContainerGenerator.ContainerFromItem(Entry(marked));
            Check(AutomationProperties.GetName(large) == Path.Join(root, shown), "Zugänglicher Pfad mit Markierung");
            Press(w.FileBack);
            await Until(() => rows.Tag is "" && rows.Items.Count == 2, "Zurück zum Baum");
            w.Search.Text = "Bericht";
            await Until(() => rows.Tag is "Search" && rows.Items.Count == 2, "Suche nach beiden Originalen");
            Check(Title(plain) != Title(marked) && Title(marked) == shown, "Unterscheidbare Suchergebnisse");
            foreach (var key in new[] { "RecycleMenu", "PermanentMenu" })
            {
                foreach (var path in new[] { marked, plain })
                {
                    bool hidden = path == marked;
                    Choose(Command(path, key));
                    await Until(() => w.ConfirmRecycle.IsEnabled, "Vorschau " + key);
                    Check(w.RecycleCaption.Text.Contains(hidden ? shown : "Bericht.pdf") &&
                        w.RecyclePath.Text == (hidden ? Path.Join(root, shown) : plain), "Ziel in Titel und Pfad");
                    Check(w.HiddenPathHint.IsVisible == hidden &&
                        AutomationProperties.GetHelpText(w.CancelRecycle) == (hidden ? T("HiddenPath") : ""),
                        "Warnung nur für das markierte Original");
                    if (hidden) Snapshot(w.ActionCard, "Hidden-" + key, 1.5);
                    CheckCancellation(w, key == "RecycleMenu" ? Key.Space : Key.Enter);
                    Check(File.ReadAllBytes(plain).SequenceEqual(new byte[] { 1, 2, 3 }) &&
                        File.ReadAllBytes(marked).SequenceEqual(new byte[] { 4, 5, 6 }), "Abbruch erhält beide Originale");
                }
            }
            Choose(Command(marked, "PermanentMenu"));
            await Until(() => w.ConfirmRecycle.IsEnabled, "Freigabe für markiertes Ziel");
            rows.SelectedItem = Entry(plain);
            Check(!w.RecyclePanel.IsVisible, "Wechsel zum unmarkierten Original verwirft Freigabe");
            Choose(Command(marked, "PermanentMenu"));
            await Until(() => w.ConfirmRecycle.IsEnabled, "Markiertes Ziel erneut gewählt");
            Press(w.ConfirmRecycle);
            await Until(() => !w.RecyclePanel.IsVisible && w.Status.Text == T("Deleted")  , "Bestätigung der endgültigen Löschung");
            await Until(() => w.Current?.Root.Bytes == 3 && rows.Items.Count == 1, "Neue Summe nach Entfernen des markierten Ziels");
            Check(!File.Exists(marked) && Entry(plain).Bytes == 3 && File.ReadAllBytes(plain).SequenceEqual(new byte[] { 1, 2, 3 }),
                "Das unmarkierte Original bleibt erhalten");
        }
        finally { w.Close(); await w.Saving; }
    }

    static async Task SameFileNames(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Reisen")).FullName;
        var folders = new[] { "Hamburg", "München" }.Select(city => Directory.CreateDirectory(Path.Join(root, city)).FullName).ToArray();
        var paths = folders.Select(p => Path.Join(p, "Urlaub.jpg")).ToArray();
        File.WriteAllBytes(paths[0], [1]);
        File.WriteAllBytes(paths[1], [2, 3]);
        var profile = Path.Join(temp, "same.txt");
        string? copied = null;
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false,
            SetClipboardText = path => copied = path
        };
        w.Show();
        var rows = w.Rows;
        MenuItem Command(string path, string key)
        {
            rows.SelectedItem = rows.Items.Cast<Row>().Single(r => r.FullPath == path);
            Check(w.PrepareRowMenu(), "Menü am Original");
            return rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, T(key)));
        }
        try
        {
            await Until(() => w.Current is { Watching: true, Scanning: false, Root.Bytes: 3 }, "Beide Ordner");
            foreach (var path in paths)
            {
                w.Search.Text = "Urlaub";
                await Until(() => rows.Tag is "Search" && rows.Items.Count == 2, "Beide Treffer");
                Choose(Command(path, "Copy"));
                Check(copied == path, "Pfad des gewählten Treffers");
                Choose(Command(path, "SkipJump"));
                await Until(() => rows.Tag is "" && rows.SelectedItem is Row r && r.FullPath == path, "Treffer im richtigen Ordner");
                Choose(Command(path, "PermanentMenu"));
                await Until(() => w.ConfirmRecycle.IsEnabled, "Löschvorschau");
                Check(w.RecyclePath.Text == path && !w.HiddenPathHint.IsVisible, "Eindeutiger Originalpfad");
                CheckCancellation(w, Key.Enter);
            }
            Check(File.ReadAllBytes(paths[0]).SequenceEqual(new byte[] { 1 }) &&
                File.ReadAllBytes(paths[1]).SequenceEqual(new byte[] { 2, 3 }) && w.Current?.Root.Bytes == 3,
                "Gleichnamige Originale nach Abbruch unverändert");
        }
        finally { w.Close(); await w.Saving; }
    }

    static async Task MixedPaths(string temp)
    {
        HiddenLabels();
        await HiddenNames(temp);
        await SameFileNames(temp);
        const string plain = @"D:\Büro (2026)\案件\Foto-42.png";
        Check(ReferenceEquals(Display.FileLabel(plain), plain), "Unveränderte Pfade ohne Zusatzallokation");
        const string unc = @"\\host\ملفات\תמונות\דוח (21)\2026.pdf";
        string label = Display.FileLabel(unc);
        Check(label.Contains("ملفات\u200E\\\u200Eתמונות") && label.Contains("\u200E(21)\u200E") &&
            label.EndsWith("2026\u200E.\u200Epdf") && label.Replace("\u200E", "") == unc, "Reihenfolge der UNC-Komponenten");
        var skipped = new SkippedRow(unc, SkipReason.Denied, 1);
        Check(new SkippedText().Convert(skipped, typeof(string), "path", Display.Culture).Equals(label),
            "Pfad der ausgelassenen Datei");
        string longPath = Path.Join(unc, new string('x', 240), "صور", "דוח 17.pdf");
        Check(Display.FileLabel(longPath).Replace("\u200E", "") == longPath, "Langer Pfad ohne Kürzung");

        var parent = Directory.CreateDirectory(Path.Join(temp, "Fotos für Zoë", "صور")).FullName;
        var root = Directory.CreateDirectory(Path.Join(parent, "תמונות (21)")).FullName;
        const string name = "דוח 17 (تقرير) 2026.pdf";
        var file = Path.Join(root, name);
        // Die zweite Datei enthält bereits echte Richtungsmarken. Nur die erste darf gelöscht werden.
        var other = Path.Join(root, Display.FileLabel(name));
        Check(file != other, "Verschiedene Originalnamen");
        File.WriteAllBytes(file, [1, 2, 3]);
        File.WriteAllBytes(other, [4]);
        var profile = Path.Join(temp, "mixed.txt");
        var opened = new TaskCompletionSource<ProcessStartInfo>();
        var w = new MainWindow(Path.GetRelativePath(Environment.CurrentDirectory, root), Prepared(profile), profile)
        {
            ShowActivated = false,
            Launch = info => opened.TrySetResult(info)
        };
        w.Show();
        var rows = w.Rows;
        Row? Find() => rows.Items.Cast<Row>().SingleOrDefault(r => r.FullPath == file);
        bool Tree() => rows.IsVisible && rows.Tag is "" && Find() != null;
        MenuItem Command(string key)
        {
            rows.SelectedItem = Find();
            Check(w.PrepareRowMenu(), "Kontextmenü der Originaldatei");
            return rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, T(key)));
        }
        try
        {
            await Until(() => Tree() && w.Current is { Scanning: false, Watching: true }, "Gemischtes Ziel");
            string scope = Display.FileLabel(root);
            Check(w.Location.Text == scope && w.Current!.Root.Name == root, "Aufgelöstes Ziel und sichtbarer Pfad");
            var item = rows.ItemContainerGenerator.ContainerFromItem(Find());
            Check(Child<TextBlock>(item, "FileName")?.Text == Display.FileLabel(name), "Dateiname im Baum");
            Choose(Command("Go"));
            await Until(() => opened.Task.IsCompleted, "Explorer-Aufruf");
            Check((await opened.Task).Arguments == $"/select,\"{file}\"", "Explorer erhält Originalpfad");
            Choose(Command("BookmarkAdd"));
            Press(w.BookmarkButton);
            await Until(() => w.BookmarkRows.Items.Count == 1, "Merkliste");
            var mark = (BookmarkRow)w.BookmarkRows.Items[0];
            Check(mark.Target.Path == file && new BookmarkText().Convert(mark, typeof(string), "parent", Display.Culture).Equals(scope),
                "Merkziel und angezeigter Ordner");
            Press(w.BookmarkBack);
            await Until(Tree, "Zurück aus Merkliste");
            Press(w.Map);
            await Until(() => w.MapRows.Items.Count == 2, "Karte mit Originalpfad");
            Check(w.MapPath.Text == scope, "Kartenpfad");
            Press(w.MapBack);
            await Until(Tree, "Zurück aus Karte");
            Press(w.Types);
            await Until(() => w.TypeRows.Items.Count == 2, "Dateitypen mit und ohne Richtungsmarke");
            Check(w.TypeRows.Items.Cast<TypeRow>().Single(r => r.Extension == ".pdf").Bytes == 3,
                "Endungen nach den Originalzeichen unterscheiden");
            Check(w.TypePath.Text == scope, "Dateityppfad");
            Press(w.TypeBack);
            await Until(Tree, "Zurück aus Dateitypen");
            Press(w.Compare);
            await Until(() => w.CompareRows.Items.Count == 1, "Vergleich");
            Check(w.ComparePath.Text == scope, "Vergleichspfad");
            Press(w.CompareBack);
            await Until(Tree, "Zurück aus Vergleich");
            Press(w.Largest);
            await Until(() => rows.Tag is "Largest" && Find() != null, "Größte Dateien");
            Check(w.FileScope.Text == scope &&
                Child<TextBlock>(rows.ItemContainerGenerator.ContainerFromItem(Find()), "ParentName")?.Text == scope, "Elternpfad");
            Press(w.FileBack);
            await Until(Tree, "Zurück aus größten Dateien");
            w.Search.Text = name;
            await Until(() => rows.Tag is "Search" && Find() != null, "Originalname in Suche");
            Choose(Command("SkipJump"));
            await Until(() => Tree() && rows.SelectedItem is Row row && row.FullPath == file, "Sprung zur Originaldatei");

            foreach (var key in new[] { "RecycleMenu", "PermanentMenu" })
            {
                Choose(Command(key));
                await Until(() => w.ConfirmRecycle.IsEnabled, "Bestätigung");
                Check(!w.HiddenPathHint.IsVisible && w.RecycleCaption.Text.Contains(Display.FileLabel(name)) &&
                    w.RecyclePath.Text == Display.FileLabel(file), "Anzeige der zu löschenden Originaldatei");
                CheckCancellation(w, key == "RecycleMenu" ? Key.Space : Key.Enter);
                Check(File.ReadAllBytes(file).SequenceEqual(new byte[] { 1, 2, 3 }), "Abbruch erhält Original");
            }
            Choose(Command("PermanentMenu"));
            await Until(() => w.ConfirmRecycle.IsEnabled, "Erneute Freigabe");
            rows.SelectedItem = rows.Items.Cast<Row>().Single(r => r.FullPath == other);
            Check(!w.RecyclePanel.IsVisible, "Auswahlwechsel verwirft Freigabe");
            Choose(Command("PermanentMenu"));
            await Until(() => w.ConfirmRecycle.IsEnabled, "Richtiges Ziel erneut prüfen");
            Press(w.ConfirmRecycle);
            await Until(() => !w.RecyclePanel.IsVisible && w.Status.Text == T("Deleted")  , "Bestätigung der endgültigen Löschung");
            await Until(() => w.Current?.Root.Bytes == 1 && rows.Items.Count == 1, "Löschung mit live aktualisierter Summe");
            Check(!File.Exists(file) && File.ReadAllBytes(other).SequenceEqual(new byte[] { 4 }) &&
                ((Row)rows.Items[0]).FullPath == other, "Datei mit vorhandenen Richtungsmarken erhalten");
            Press(w.Up);
            await Until(() => w.Current?.Root.Name == parent && w.Location.Text == Display.FileLabel(parent),
                "Übergeordneter Ordner über den echten Pfad");
        }
        finally { w.Close(); await w.Saving; }
        Console.WriteLine("Gemischte Pfade, Navigation, Ansichten, Bestätigung und Originalziel geprüft.");
    }
}
