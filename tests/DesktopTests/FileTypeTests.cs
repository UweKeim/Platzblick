using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task FileTypeTests(string temp)
    {
        const int mb = 1 << 20;
        var root = Directory.CreateDirectory(Path.Join(temp, "Dateitypen")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var nested = Directory.CreateDirectory(Path.Join(scope, "Reise")).FullName;
        var sibling = Directory.CreateDirectory(Path.Join(root, "Fotos alt")).FullName;
        var empty = Directory.CreateDirectory(Path.Join(root, "Leer")).FullName;
        var large = Path.Join(nested, "Bild.01.JPG");
        var medium = Path.Join(scope, "Bild.jpg");
        var small = Path.Join(scope, "Skizze.jpg");
        var readme = Path.Join(scope, "README");
        var hidden = Path.Join(nested, ".jpg");
        await Task.Run(() =>
        {
            for (int i = 0; i < 160; i++) File.WriteAllBytes(Path.Join(root, $"Probe.t{i:D3}"), new byte[i]);
            File.WriteAllBytes(large, new byte[2 * mb]);
            File.WriteAllBytes(medium, new byte[mb]);
            File.WriteAllBytes(small, new byte[6]);
            File.WriteAllBytes(readme, new byte[5]);
            File.WriteAllBytes(hidden, []);
            File.WriteAllBytes(Path.Join(sibling, "Kopie.jpg"), [1]);
            File.WriteAllBytes(Path.Join(sibling, "README"), [1, 2]);
        });
        var profile = Path.Join(temp, "Dateitypen.txt");
        Check(new Preferences(GroupBelow: mb).Save(profile), "Kleine Dateien im Baum gruppieren");
        var client = Prepared(profile);
        client.Install = (_, token) => Task.Delay(-1, token);
        Check(UpdateSettings.Edit(profile, s => s with { Available = new Version(100, 0, 0) }), "Testupdate");
        bool low = false;
        var w = new MainWindow(root, client, profile)
        {
            Elevated = false, ShowActivated = false, MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var tree = w.Rows;
        var list = w.TypeRows;
        IEnumerable<Row> Rows() => tree.Items.Cast<Row>();
        IEnumerable<TypeRow> Types() => list.Items.Cast<TypeRow>();
        TypeRow? Match(string extension) => Types().SingleOrDefault(r => r.Extension == extension);
        bool Selected(string extension) => list.IsVisible && (list.SelectedItem as TypeRow)?.Extension == extension;
        bool Ready(string path) => w.Current is { Scanning: false, Watching: true } && w.Current.Root.Name == path &&
            tree.IsVisible && w.Types.IsEnabled;
        bool Message() => w.TypeMessage.IsVisible && w.TypeMessage.Text.Length > 0 && w.TypeMessage.Text != TextExtension.T("Busy");
        void Branch(string path)
        {
            tree.SelectedItem = Rows().Single(r => r.FullPath == path);
            Check(w.PrepareRowMenu(), "Ordnermenü für Dateitypen");
            var item = tree.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T("Types")));
            Check(item.IsEnabled, "Dateitypen im Ordnermenü verfügbar");
            Choose(item);
        }
        async Task Files(params string[] paths)
        {
            await Until(() => w.FileSummary.IsVisible && tree.IsVisible && Rows().Select(r => r.FullPath).SequenceEqual(paths),
                "Exakte Treffer für " + Path.GetFileName(paths[0]));
            Check(!w.TypeDetails.IsVisible && !w.FileExtension.IsVisible && w.FileMinimum.IsVisible &&
                Rows().All(r => !r.IsFolder && !r.IsGroup) && w.Count.Text == (paths.Length == 1 ?
                TextExtension.T("OneMatch") : TextExtension.T("Matches", paths.Length)), "Dateifilter und Trefferzahl");
        }

        await Until(() => Ready(root) && w.Current!.Root.FileCount == 167 && Rows().Any(r => r.IsGroup) &&
            w.InstallUpdate.IsVisible, "Gruppierter Baum vor der Typauswertung");
        var worker = w.WorkerId;
        w.Toggle(Rows().Single(r => r.IsGroup));
        await Until(() => Rows().Any(r => r.Page?.Offset == 0), "Erste Gruppenseite");
        tree.SelectedItem = Rows().Single(r => r.Page != null);
        Check(KeyDown(tree, Key.Right), "Gruppenseite wechseln");
        var probe = Path.Join(root, "Probe.t010");
        await Until(() => Rows().Any(r => r.FullPath == probe), "Datei auf zweiter Gruppenseite");
        tree.SelectedItem = Rows().Single(r => r.FullPath == probe);
        tree.ScrollIntoView(tree.SelectedItem);
        var scroll = Child<ScrollViewer>(tree, "")!;
        await Until(() => scroll.VerticalOffset > 0, "In der Gruppe scrollen");
        double offset = scroll.VerticalOffset;
        Check(w.Types.IsVisible, "Dateitypen für das gesamte Ziel erreichbar");
        Press(w.Types);
        await Until(() => list.IsVisible && list.Items.Count == 100 && w.TypeNext.IsEnabled, "Erste Typseite");
        Check(w.TypePath.Text == root && !tree.IsVisible && !w.TypePrevious.IsEnabled &&
            Types().First() is { Extension: ".jpg", FileCount: 4, Bytes: 3 * mb + 7 } &&
            w.TypeTotal.Text == Display.Size(w.Current!.Root.Bytes) && w.TypeCount.Text.Contains("167"),
            "Größter Typ und Gesamtsumme über alle Seiten");
        list.SelectedIndex = 0;
        Press(w.InstallUpdate);
        await Until(() => client.Installs == 1, "Simuliertes Update in der Typübersicht");
        Check(!w.TypeOpen.IsEnabled && !w.TypeNext.IsEnabled, "Keine Typaktionen beim Update");
        Press(w.DismissUpdate);
        await Until(() => w.TypeOpen.IsEnabled && w.TypeNext.IsEnabled, "Typaktionen nach Update-Abbruch");
        Press(w.DismissUpdate);
        Press(w.TypeBySize);
        await Until(() => Types().FirstOrDefault() is { Extension: ".t000", Bytes: 0 }, "Größe aufsteigend");
        Press(w.TypeByName);
        await Until(() => Types().Take(3).Select(r => r.Extension).SequenceEqual(["", ".jpg", ".t000"]), "Endung aufsteigend");
        Press(w.TypeByFiles);
        await Until(() => Types().Take(2).Select(r => r.FileCount).SequenceEqual([4L, 3L]), "Anzahl absteigend");
        Press(w.TypeBySize);
        await Until(() => Types().ElementAtOrDefault(1)?.Bytes == 159, "Größe absteigend");
        var first = Types().ToArray();
        Press(w.TypeNext);
        await Until(() => list.Items.Count == 62 && w.TypePrevious.IsEnabled && !w.TypeNext.IsEnabled, "Zweite Typseite");
        var all = first.Concat(Types()).ToArray();
        Check(all.Select(r => r.Extension).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 162 &&
            all.Sum(r => r.FileCount) == 167 && all.Sum(r => r.Bytes) == w.Current!.Root.Bytes &&
            Math.Abs(all.Sum(r => r.Fraction) - 1) < 1e-10, "Jede Datei genau einmal über beide Seiten");
        list.SelectedItem = Match(".t010");
        list.ScrollIntoView(list.SelectedItem);
        var typeScroll = Child<ScrollViewer>(list, "")!;
        await Until(() => typeScroll.VerticalOffset > 0, "In zweiter Typseite scrollen");
        double typeOffset = typeScroll.VerticalOffset;
        Check(w.TypeOpen.IsEnabled, "Dateien anzeigen verfügbar");
        Press(w.TypeOpen);
        await Files(probe);
        Press(w.FileBack);
        await Until(() => Selected(".t010") && w.TypePrevious.IsEnabled, "Rückkehr zur zweiten Typseite");
        Check(Math.Abs(typeScroll.VerticalOffset - typeOffset) < 2, "Scrollposition der Typübersicht erhalten");
        Press(w.TypePrevious);
        await Until(() => Types().SequenceEqual(first), "Zurück zur ersten Typseite");
        Press(w.TypeBack);
        await Until(() => Ready(root) && (tree.SelectedItem as Row)?.FullPath == probe, "Auswahl im Baum erhalten");
        Check(Rows().Any(r => r.Page?.Offset == 100) && Math.Abs(scroll.VerticalOffset - offset) < 2,
            "Zweite Gruppenseite und Scrollposition wiederhergestellt");

        w.Search.Text = "Fotos";
        await Until(() => tree.Items.Count == 2, "Zwei gleich beginnende Ordnernamen");
        Branch(scope);
        await Until(() => list.IsVisible && list.Items.Count == 2 && w.TypePath.Text == scope, "Dateitypen im Zweig");
        Check(Match(".jpg") is { FileCount: 3, Bytes: 3 * mb + 6 } && Match("") is { FileCount: 2, Bytes: 5 } &&
            Math.Abs(Match("")!.Fraction - 5.0 / (3 * mb + 11)) < 1e-10, "Unterordner enthalten, Nachbarordner ausgeschlossen");
        list.SelectedItem = Match(".jpg");
        KeyDown(list, Key.Delete);
        Check(!w.RecyclePanel.IsVisible && list.ContextMenu == null && File.Exists(large), "Keine Löschaktion auf einem Dateityp");
        Check(KeyDown(list, Key.F1), "F1 in der Typübersicht");
        await Until(() => w.About.IsVisible && !list.IsVisible, "Hilfe in der Typübersicht");
        Press(w.Back);
        await Until(() => Selected(".jpg"), "Auswahl nach Hilfe");
        Choose(MenuCommand(w, "Settings"));
        await Until(() => w.Settings.IsVisible && !list.IsVisible, "Einstellungen über der Typübersicht");
        Press(w.GroupOff);
        Press(w.Back);
        await Until(() => Selected(".jpg") && Match(".jpg")?.FileCount == 3, "Typen unabhängig von der Gruppierung");
        Check(KeyDown(list, Key.Enter), "Dateien per Eingabetaste");
        await Files(large, medium, small);
        Check(w.Search.Text == "", "Ordnersuche nicht auf Einzeldateien angewendet");
        w.Search.Text = "Bild";
        await Files(large, medium);
        w.FileMinimum.Text = "1,5";
        await Files(large);
        Check(KeyDown(w.FileMinimum, Key.Escape), "Zurück zu Dateitypen per Esc");
        await Until(() => Selected(".jpg"), "Auswahl nach Dateisuche");
        list.SelectedItem = Match("");
        list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = Control.MouseDoubleClickEvent, Source = list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem)
        });
        await Files(readme, hidden);
        Check(w.FileMinimum.Text == "" && w.Search.Text == "", "Ohne Endung einschließlich einzelner führender Punkte");
        Choose(MenuCommand(w, "Settings"));
        await Until(() => w.Settings.IsVisible, "Einstellungen aus der Dateiliste");
        SelectLanguage(w, UiLanguage.English);
        Press(w.Back);
        await Files(readme, hidden);
        Check(w.FileHeading.Text == "Files · No extension", "Englischer Titel für Dateien ohne Endung");
        Press(w.FileBack);
        await Until(() => Selected("") && w.TypeCount.Text == "5 files", "Zurück zur Auswahl ohne Endung");
        list.UpdateLayout();
        string SelectedType() => AutomationProperties.GetName((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem));
        Check(SelectedType().StartsWith("No extension"), "Sprachwechsel in ausgeblendeter Typübersicht");
        Choose(MenuCommand(w, "Settings"));
        await Until(() => w.Settings.IsVisible, "Einstellungen aus englischer Übersicht");
        SelectLanguage(w, UiLanguage.German);
        Press(w.Back);
        await Until(() => Selected("") && w.TypeCount.Text == "5 Dateien", "Deutsche Übersicht");
        list.UpdateLayout();
        Check(SelectedType().StartsWith("Ohne Endung"), "Sprachwechsel in offener Typübersicht");
        Check(KeyDown(list, Key.Escape), "Typübersicht per Esc verlassen");
        await Until(() => Ready(root) && w.Search.Text == "Fotos" && (tree.SelectedItem as Row)?.FullPath == scope &&
            tree.Items.Count == 2, "Ordnersuche und Auswahl wiederhergestellt");
        Check(w.WorkerId == worker, "Gleicher Scanprozess");

        Branch(scope);
        await Until(() => list.IsVisible && Match(".jpg")?.FileCount == 3, "Zweig erneut öffnen");
        var second = Open(nested, Path.Join(temp, "Typen-Zweitfenster.txt"));
        await Until(() => second.Current is { Scanning: false, Watching: true } && second.Types.IsEnabled, "Zweites Fenster");
        Press(second.Types);
        await Until(() => second.TypeRows.Items.Count == 2, "Eigene Übersicht im zweiten Fenster");
        var renamed = Path.Join(nested, "Bild.png");
        File.Move(large, renamed);
        await Until(() => Match(".jpg") is { FileCount: 2, Bytes: mb + 6 } && Match(".png")?.Bytes == 2 * mb &&
            second.TypeRows.Items.Cast<TypeRow>().All(r => r.Extension != ".jpg") && second.TypeRows.Items.Count == 2,
            "Geänderte Endung in beiden Fenstern");
        Check(second.WorkerId != worker && second.TypePath.Text == nested && w.TypePath.Text == scope, "Getrennte Auswertungen");
        second.Close();
        await second.Saving;
        File.Delete(renamed);
        await Until(() => Match(".png") == null && list.Items.Count == 2 && w.TypeTotal.Text == Display.Size(mb + 11),
            "Letzte Datei eines Typs entfernt");
        File.SetAttributes(small, FileAttributes.Offline);
        await Until(() => Message() && Match(".jpg")?.FileCount == 1, "Übersprungene Datei gekennzeichnet");
        File.SetAttributes(small, FileAttributes.Normal);
        await Until(() => !Message() && Match(".jpg")?.FileCount == 2, "Auslassung behoben");
        Directory.Move(scope, Path.Join(root, "Archiv"));
        await Until(() => list.Items.Count == 0 && !w.TypeOpen.IsEnabled && Message(), "Verschwundener Zweig");
        var missing = w.TypeMessage.Text;
        Press(w.TypeBack);
        await Until(() => Ready(root) && tree.Items.Count == 1, "Verbleibender Suchtreffer");
        w.Search.Text = "Leer";
        await Until(() => Rows().Any(r => r.FullPath == empty), "Leerer Ordner in der Suche");
        Branch(empty);
        await Until(() => list.IsVisible && Message() && w.TypeMessage.Text != missing && w.TypePath.Text == empty,
            "Leerer Ordner von verschwundenem Ordner unterschieden");
        Check(list.Items.Count == 0 && !w.TypeOpen.IsEnabled, "Keine Aktionen ohne Dateitypen");

        w.Start(root);
        w.Start(sibling);
        await Until(() => Ready(sibling) && tree.Items.Count == 2, "Schneller Zielwechsel");
        Check(!w.TypeDetails.IsVisible && w.Search.Text == "", "Keine alte Typübersicht oder Suche");
        Press(w.Types);
        await Until(() => w.TypePath.Text == sibling && Match(".jpg")?.Bytes == 1 && Match("")?.Bytes == 2, "Neues Ziel");
        w.Stop();
        await Until(() => w.Status.Text == TextExtension.T("Incomplete") && Message() && list.Items.Count == 2,
            "Angehaltener Stand bleibt erkennbar");
        Press(w.TypeBack);
        await Until(() => tree.IsVisible && w.Types.IsEnabled && tree.Items.Count == 2, "Dateitypen nach Abbruch erreichbar");
        Press(w.Types);
        await Until(() => list.IsVisible && list.Items.Count == 2 && Message(), "Angehaltene Daten erneut öffnen");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze");
        Check(!w.TypeDetails.IsVisible && !w.Types.IsEnabled && list.Items.Count == 0, "Keine veralteten Typen");
        Volatile.Write(ref low, false);
        Press(w.Restart);
        await Until(() => Ready(sibling), "Neustart nach Speichergrenze");
        Press(w.Types);
        await Until(() => list.IsVisible && list.Items.Count == 2, "Typen nach Neustart");
        foreach (var compact in new[] { true, false })
        {
            w.Width = compact ? w.MinWidth : 1040;
            await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2, "Breite der Dateitypen");
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                w.Apply(new(compact ? Scheme.Dark : Scheme.Light, compact ? 160 : 100, language));
                foreach (var (button, key) in new[] { (w.TypeByName, "Extension"), (w.TypeBySize, "Size"),
                    (w.TypeByShare, "Share"), (w.TypeByFiles, "Files") })
                foreach (var arrow in button == w.TypeByName ? new[] { " ↑", " ↓" } : new[] { " ↓", " ↑" })
                {
                    Press(button);
                    w.Body.UpdateLayout();
                    string label = TextExtension.T(compact ? key + "Compact" : key) + arrow;
                    string full = TextExtension.T(key) + arrow;
                    Check(Equals(button.Content, label) && Equals(button.ToolTip, full) &&
                        AutomationProperties.GetName(button) == full, $"Sortierung und voller Name · {language} · {full}");
                    var text = new FormattedText(label, Display.Culture, button.FlowDirection,
                        new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch), button.FontSize,
                        button.Foreground, null, TextOptions.GetTextFormattingMode(button), VisualTreeHelper.GetDpi(button).PixelsPerDip);
                    Check(text.Width + button.Padding.Left + button.Padding.Right + 2 <= button.ActualWidth,
                        $"Vollständige Überschrift mit Sortierpfeil · {language} · {label} · {button.ActualWidth}");
                }
            }
        }
        Press(w.TypeBySize);
        await Until(() => Types().FirstOrDefault()?.Bytes == 2, "Zurück zur Größensortierung");
        await FileTypeScreenshots(w);
        w.Close();
        await w.Saving;
        Console.WriteLine("Dateitypen, Seiten, Einzeldateien, Rückkehr, Live-Änderungen und Abbruch geprüft.");
    }

    static async Task FileTypeScreenshots(MainWindow w)
    {
        const long mb = 1 << 20;
        DiskFile[] files =
        [
            new("Rundgang.mp4", 2830 * mb), new("Trailer.mp4", 520 * mb),
            new("Archiv.zip", 1650 * mb), new("Panorama.tif", 950 * mb), new("Poster.tif", 155 * mb),
            new("Katalog.pdf", 310 * mb), new("Plan.pdf", 25 * mb), new("Liste.pdf", 12 * mb),
            new("Entwurf", 110 * mb), new("Logo.png", 36 * mb)
        ];
        var demo = new Folder(@"D:\Studio", [], files, files.Sum(f => f.Bytes), files.Length, 0);
        var page = FileTypes.Build(demo, new(demo.Name), default);
        w.ShowFrame(new(1, new(demo, true, true), new([], 0), 0, Types: page));
        Check(w.Types.IsEnabled && w.TypeMessage.IsVisible && w.TypeMessage.Text.Length > 0, "Vorläufiger Stand beim Einlesen");
        w.ShowFrame(new(1, new(demo, false, true), new([], 0), 0,
            Types: page with { Rows = page.Rows[..^1], Total = page.Total - 1, OtherBytes = 36 * mb, OtherFiles = 1 }));
        Check(w.TypeMessage.IsVisible && w.TypeMessage.Text.Length > 0 && w.TypeTotal.Text == Display.Size(demo.Bytes),
            "Begrenzte Auswertung mit vollständiger Summe");
        var oldPath = w.TypePath.Text;
        foreach (var (name, theme, zoom, language) in new[] {
            ("Übersicht", Scheme.Dark, 100, UiLanguage.German),
            ("English", Scheme.Light, 100, UiLanguage.English),
            ("Italiano", Scheme.Light, 160, UiLanguage.Italian),
            ("Polski", Scheme.Light, 160, UiLanguage.Polish),
            ("Ukrainian", Scheme.Light, 160, UiLanguage.Ukrainian),
            ("Turkish", Scheme.Light, 160, UiLanguage.Turkish),
            ("Russian", Scheme.Light, 160, UiLanguage.Russian),
            ("Swedish", Scheme.Light, 160, UiLanguage.Swedish),
            ("Romanian", Scheme.Light, 160, UiLanguage.Romanian),
            ("Greek", Scheme.Light, 160, UiLanguage.Greek),
            ("Malay", Scheme.Light, 160, UiLanguage.Malay),
            ("Thai", Scheme.Light, 160, UiLanguage.Thai),
            ("Korean", Scheme.Light, 160, UiLanguage.Korean),
            ("SimpChinese", Scheme.Light, 160, UiLanguage.SimpChinese),
            ("TradChinese", Scheme.Light, 160, UiLanguage.TradChinese),
            ("Arabic", Scheme.Light, 160, UiLanguage.Arabic),
            ("Hebrew", Scheme.Light, 160, UiLanguage.Hebrew),
            ("Japanese", Scheme.Light, 160, UiLanguage.Japanese),
            ("Vietnamese", Scheme.Light, 160, UiLanguage.Vietnamese),
            ("Indonesian", Scheme.Light, 160, UiLanguage.Indonesian),
            ("Czech", Scheme.Light, 160, UiLanguage.Czech),
            ("Nederlands", Scheme.Light, 160, UiLanguage.Dutch),
            ("Schmal", Scheme.Dark, 160, UiLanguage.German) })
        {
            w.Width = zoom == 100 ? 1040 : w.MinWidth;
            w.Height = zoom == 100 ? 650 : w.MinHeight;
            w.Apply(new(theme, zoom, language));
            await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2 && Math.Abs(w.ActualHeight - w.Height) < 2,
                "Fenstergröße für Dateitypen");
            w.ShowFrame(new(1, new(demo, false, true), new([], 0), 0, Types: page));
            w.TypePath.Text = demo.Name;
            w.TypeRows.SelectedIndex = 0;
            w.Body.UpdateLayout();
            Check(w.TypePath.IsVisible && w.TypePath.Text == demo.Name && !w.Location.IsVisible && !w.Rows.IsVisible &&
                w.TypeRows.Items.Cast<TypeRow>().SequenceEqual(page.Rows) && w.TypeTotal.Text == Display.Size(demo.Bytes),
                "Nur Beispieldaten in der Typübersicht");
            Check(w.TypeRows.ActualHeight >= 32 && w.TypeBack.IsVisible && w.TypeOpen.IsVisible && w.TypeOpen.IsEnabled &&
                w.TypeOpen.ActualWidth > 0, "Typen und Aktionen sichtbar bei " + zoom + " %");
            Snapshot(w.Body, name, 1, "artifacts/screenshots/types");
        }
        w.TypePath.Text = oldPath;
    }
}
