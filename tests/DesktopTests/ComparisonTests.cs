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
