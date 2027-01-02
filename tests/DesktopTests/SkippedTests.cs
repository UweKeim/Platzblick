using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task SkippedTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Auslassungen")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var other = Directory.CreateDirectory(Path.Join(root, "Fotos alt")).FullName;
        File.WriteAllBytes(Path.Join(other, "Kopie"), [1, 2]);
        await Task.Run(() =>
        {
            for (int i = 0; i < 160; i++) Directory.CreateDirectory(Path.Join(scope, $"Reise {i:D3}"));
        });
        var day = Path.Join(scope, "Reise 159");
        var deep = Directory.CreateDirectory(Path.Join(day, "Originale")).FullName;
        static string Offline(string folder, string name)
        {
            var path = Path.Join(folder, name);
            File.WriteAllBytes(path, [1]);
            File.SetAttributes(path, FileAttributes.Offline);
            return path;
        }
        var top = Offline(root, "Plan");
        var parent = Offline(day, "Karte");
        var first = Offline(deep, "Bild 1");
        var last = Offline(deep, "Bild 2");
        var profile = Path.Join(temp, "Skipped.txt");
        bool low = false;
        var client = Prepared(profile);
        client.Install = (_, token) => Task.Delay(-1, token);
        Check(UpdateSettings.Edit(profile, s => s with { Available = new Version(100, 0, 0) }), "Testupdate");
        var w = new MainWindow(root, client, profile)
        {
            Elevated = false, ShowActivated = false, MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var tree = w.Rows;
        var list = w.SkipRows;
        Row Find(string path) => tree.Items.Cast<Row>().Single(r => r.FullPath == path);
        void Select(string path) => list.SelectedItem = list.Items.Cast<SkippedRow>().Single(r => r.Path == path);
        Task OpenReport(int total)
        {
            Check(w.SkipButton.IsVisible && w.SkipButton.IsEnabled, "Auslassungen erreichbar");
            Press(w.SkipButton);
            return Report(total);
        }
        async Task Report(int total)
        {
            await Until(() => list.IsVisible && w.SkipTotal.Text == total.ToString() &&
                list.Items.Cast<SkippedRow>().Sum(r => r.Count) == total, $"Übersicht mit {total} Auslassungen");
            var files = new DirectoryInfo(root).GetFiles("*", SearchOption.AllDirectories);
            var expected = files.Where(f => f.Attributes.HasFlag(FileAttributes.Offline)).GroupBy(f => f.DirectoryName!)
                .Select(g => new SkippedRow(g.Key, SkipReason.Offline, g.Count())).OrderBy(r => r.Path);
            var included = files.Where(f => !f.Attributes.HasFlag(FileAttributes.Offline)).ToArray();
            var state = w.Current!.Root;
            Check(expected.SequenceEqual(list.Items.Cast<SkippedRow>().OrderBy(r => r.Path)) &&
                state.Skipped == total && state.FileCount == included.Length &&
                state.Bytes == included.Sum(f => f.Length) && !tree.IsVisible, "Direkte Auslassungen und erfasste Dateien");
        }

        await Until(() => w.Current is { Scanning: false, Watching: true } && tree.Items.Count == 2, "Erster Scan");
        var worker = w.WorkerId;
        Check(w.Skipped.Text == "4 übersprungen" && Find(scope).Skipped == 3, "Zweig und Gesamtsumme");
        await Until(() => w.InstallUpdate.IsVisible && w.InstallUpdate.IsEnabled, "Update angeboten");
        var status = (Border)((DockPanel)w.Status.Parent).Parent;
        Snapshot(status, "Status", 1, "artifacts/screenshots/skipped");
        w.Toggle(Find(scope));
        await Until(() => tree.Items.Cast<Row>().Any(r => r.Page?.Offset == 0), "Erste Baumseite");
        tree.SelectedIndex = 65;
        string selected = ((Row)tree.SelectedItem).FullPath;
        tree.ScrollIntoView(tree.SelectedItem);
        var scroll = Child<ScrollViewer>(tree, "")!;
        await Until(() => scroll.VerticalOffset > 0, "In geöffnetem Zweig scrollen");
        double offset = scroll.VerticalOffset;
        await OpenReport(4);
        Check(list.SelectedIndex == 0, "Erste Zeile ausgewählt");
        Press(w.InstallUpdate);
        await Until(() => client.Installs == 1, "Simuliertes Update in der Übersicht");
        Check(!w.SkipJump.IsEnabled && !w.SkipRetry.IsEnabled, "Keine Aktionen beim Update");
        Press(w.DismissUpdate);
        await Until(() => w.SkipJump.IsEnabled && w.SkipRetry.IsEnabled, "Aktionen nach Update-Abbruch");
        Press(w.DismissUpdate);
        Select(deep);
        Check(KeyDown(list, Key.F1), "Hilfe in Übersicht");
        await Until(() => w.About.IsVisible && !list.IsVisible, "Hilfe statt Übersicht");
        Press(w.Back);
        await Until(() => list.IsVisible && (list.SelectedItem as SkippedRow)?.Path == deep, "Auswahl nach Hilfe");
        KeyDown(list, Key.Delete);
        Check(!w.RecyclePanel.IsVisible && list.ContextMenu == null && File.Exists(last), "Keine Löschaktion");
        Press(w.SkipBack);
        await Until(() => tree.IsVisible && (tree.SelectedItem as Row)?.FullPath == selected, "Zurück zur Auswahl");
        Check(Find(scope).Expanded && Math.Abs(scroll.VerticalOffset - offset) < 2, "Zweig und Scrollposition erhalten");

        w.Search.Text = "Fotos alt";
        await Until(() => tree.Items.Count == 1 && ((Row)tree.Items[0]).FullPath == other, "Suche vor Übersicht");
        tree.SelectedIndex = 0;
        await OpenReport(4);
        Check(KeyDown(list, Key.Escape), "Esc in Übersicht");
        await Until(() => tree.IsVisible && w.Search.Text == "Fotos alt" &&
            (tree.SelectedItem as Row)?.FullPath == other, "Suche und Treffer wiederhergestellt");
        await OpenReport(4);
        Select(deep);
        Check(w.SkipJump.IsEnabled && KeyDown(list, Key.Enter), "Zum Ordner per Eingabetaste");
        await Until(() => tree.IsVisible && w.Search.Text == "" && (tree.SelectedItem as Row)?.FullPath == deep,
            "Aus der Suche in einen anderen Zweig");
        Check(Find(scope).Expanded && Find(day).Expanded && tree.Items.Cast<Row>().Any(r =>
            r.Page is { Offset: 100 } page && page.Parent == scope) && w.WorkerId == worker, "Sprung auf Seite 2");

        await OpenReport(4);
        Select(deep);
        Press(w.SkipRetry);
        Check(!w.SkipRetry.IsEnabled && w.Status.Text.Contains("Originale"), "Aktualisierung läuft nur einmal");
        await Until(() => w.Current?.Refresh?.Status == RefreshStatus.Partial && w.SkipRetry.IsEnabled, "Teilweise aktualisiert");
        Check(w.WorkerId == worker && w.Status.Text == TextExtension.T("FolderPartial", "Originale"), "Teilstand gemeldet");
        File.SetAttributes(top, FileAttributes.Normal);
        File.SetAttributes(parent, FileAttributes.Normal);
        File.SetAttributes(first, FileAttributes.Normal);
        await Report(1);
        Check(list.SelectedItem is SkippedRow { Count: 1 } row && row.Path == deep, "Auswahl bei geänderter Zahl erhalten");
        File.SetAttributes(last, FileAttributes.Normal);
        Press(w.SkipRetry);
        await Until(() => w.Current?.Refresh?.Status == RefreshStatus.Complete, "Letzte Auslassung behoben");
        await Report(0);
        Check(w.WorkerId == worker && list.Items.Count == 0 && !w.SkipRetry.IsEnabled && !w.SkipJump.IsEnabled &&
            w.SkipInfo.Text == TextExtension.T("SkipEmpty"), "Leere Übersicht ohne alte Aktionen");
        Press(w.SkipBack);
        await Until(() => tree.IsVisible && tree.Items.Count > 0 && !w.SkipButton.IsVisible && w.Skipped.Text == "",
            "Kein Hinweis ohne Auslassungen");

        File.SetAttributes(top, FileAttributes.Offline);
        await Until(() => w.SkipButton.IsVisible && w.Skipped.Text == "1 übersprungen", "Live wieder verfügbar");
        w.Apply(new(Scheme.Light, 100, UiLanguage.English));
        Check(w.Skipped.Text == "1 skipped", "Englischer Status");
        await OpenReport(1);
        Check(w.SkipRetry.IsEnabled, "Gesamtes Ziel erneut prüfen");
        Press(w.SkipRetry);
        await Until(() => w.WorkerId != worker && tree.IsVisible && w.Current is { Scanning: false, Watching: true } &&
            w.Current.Root.Name == root && w.Current.Root.Skipped == 1, "Wurzel startet neuen Scan");
        File.SetAttributes(last, FileAttributes.Offline);
        await Until(() => w.Current!.Root.Skipped == 2, "Neue Auslassung im Zweig");
        await OpenReport(2);
        Select(deep);
        File.SetAttributes(last, FileAttributes.Normal);
        await Report(1);
        Check(list.SelectedIndex == -1 && !w.SkipRetry.IsEnabled && !w.SkipJump.IsEnabled,
            "Verschwundene Auswahl springt nicht auf die Wurzel");
        File.SetAttributes(last, FileAttributes.Offline);
        await Report(2);
        Select(deep);
        Press(w.SkipRetry);
        w.Stop();
        await Until(() => w.Status.Text == TextExtension.T("Incomplete") && !w.SkipRetry.IsEnabled, "Abbruch ohne Erfolgsmeldung");
        w.Start(other);
        await Until(() => tree.IsVisible && w.Current is { Scanning: false, Watching: true } && w.Current.Root.Name == other,
            "Neues Ziel");
        Check(!w.SkipDetails.IsVisible && !w.SkipButton.IsVisible && tree.Items.Count == 1, "Keine alten Auslassungen");
        w.Start(root);
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.SkipButton.IsVisible, "Erneuter Scan");
        await OpenReport(2);
        await SkippedScreenshots(w);
        Press(w.SkipJump);
        await Until(() => w.Status.Text == TextExtension.T("FolderMissing", "Fotos"), "Fehlendes Sprungziel");
        Check(w.SkipDetails.IsVisible && list.SelectedIndex == -1 && !w.SkipRetry.IsEnabled, "Kein fremdes Ersatzziel");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze");
        Check(!w.SkipDetails.IsVisible && !w.SkipButton.IsVisible, "Keine veraltete Übersicht nach Speicherabbruch");
        w.Close();
        await w.Saving;
        Check(!File.Exists(profile) || !File.ReadAllText(profile).Contains(root), "Keine ausgelassenen Pfade im Profil");
        Console.WriteLine("Auslassungen, Rückkehr, Seitensprung, erneute Prüfung, Live-Änderungen und Abbruch geprüft.");
    }

    static async Task GroupedJump(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Seitensprung")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var target = Directory.CreateDirectory(Path.Join(scope, "Ziel")).FullName;
        var placeholder = Path.Join(target, "Platzhalter");
        File.WriteAllBytes(placeholder, [1]);
        File.SetAttributes(placeholder, FileAttributes.Offline);
        await Task.Run(() =>
        {
            for (int i = 0; i < 99; i++) Directory.CreateDirectory(Path.Join(scope, $"Archiv {i:D3}"));
            for (int i = 0; i < 114; i++) File.WriteAllBytes(Path.Join(scope, $"Bild {i:D3}"), [1]);
        });
        var profile = Path.Join(temp, "Sprung.txt");
        Check(new Preferences(GroupBelow: 1 << 20).Save(profile), "Testprofil mit Gruppierung");
        bool low = false;
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false, MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var rows = w.Rows;
        IEnumerable<Row> Visible() => rows.Items.Cast<Row>();
        Row? Page(string key) => Visible().SingleOrDefault(r => r.Page?.Parent == key);
        await Until(() => w.SkipButton.IsVisible && w.Current is { Scanning: false, Watching: true }, "Platzhalter gefunden");
        var worker = w.WorkerId;
        Press(w.SkipButton);
        await Until(() => w.SkipJump.IsEnabled && w.SkipRows.SelectedItem is SkippedRow r && r.Path == target, "Sprungziel");
        Press(w.SkipJump);
        // Ohne Gruppierung läge das Ziel auf Seite drei.
        await Until(() => rows.IsVisible && rows.SelectedItem is Row r && r.FullPath == target &&
            Page(scope)?.Page is { Offset: 100, Total: 101 }, "Gruppierung beim Seitensprung berücksichtigt");

        rows.SelectedItem = Page(scope);
        Check(KeyDown(rows, Key.Left), "Erste Ordnerseite");
        await Until(() => Visible().Any(r => r.IsGroup), "Sammelzeile");
        var group = Visible().Single(r => r.IsGroup);
        w.Toggle(group);
        await Until(() => Page(group.Key)?.Page?.Total == 114, "Eigene Seitennavigation für die Gruppe");
        rows.SelectedItem = Page(group.Key);
        Check(KeyDown(rows, Key.Right), "Zweite Gruppenseite");
        await Until(() => Page(group.Key)?.Page?.Offset == 100, "Letzte 14 Dateien");
        Check(Page(scope)?.Page?.Offset == 0 && Visible().Count(r => r.FullPath != "" && !r.IsFolder) == 14,
            "Gruppenwechsel lässt die Ordnerseite stehen");
        rows.SelectedItem = Visible().Single(r => r.FullPath == scope);
        Check(w.PrepareRowMenu(), "Ordnermenü neben geöffneter Gruppe");
        Choose(rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T("RefreshFolder"))));
        await Until(() => w.Current?.Refresh?.Status == RefreshStatus.Partial, "Aktualisierung mit Platzhalter");
        Check(w.WorkerId == worker && Page(group.Key)?.Page?.Offset == 100 && Page(scope)?.Page?.Offset == 0 &&
            w.Current!.Root is { Bytes: 114, FileCount: 114, Skipped: 1 }, "Ordner und Gruppe bleiben nach Aktualisierung auf ihren Seiten");

        rows.SelectedItem = Visible().Single(r => r.IsGroup);
        w.Apply(new(Scheme.Light, 100, UiLanguage.English, GroupBelow: 1 << 20));
        await Until(() => rows.SelectedItem is Row { IsGroup: true, Expanded: true, Name: "files under 1 MB" },
            "Sprachwechsel in geöffneter Gruppe");
        Check(Page(group.Key)?.Page?.Offset == 100 && Page(scope)?.Page?.Offset == 0, "Seitennummern beim Sprachwechsel erhalten");
        w.Stop();
        await Until(() => w.Status.Text == TextExtension.T("Incomplete"), "Anhalten mit offener Gruppe");
        Check(!w.PrepareRowMenu() && !w.RecyclePanel.IsVisible, "Keine Aktionen für die angehaltene Gruppe");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze bei Gruppierung");
        Check(rows.Items.Count == 0 && rows.SelectedItem == null && !w.SkipButton.IsVisible, "Keine alten Gruppendaten");
        w.Close();
        await w.Saving;
        Console.WriteLine("Gruppierter Sprung, unabhängige Seiten, Teilaktualisierung, Sprachwechsel, Abbruch und Speichergrenze geprüft.");
    }

    static async Task SkippedScreenshots(MainWindow w)
    {
        SkippedRow[] rows =
        [
            new(@"D:\Projekte\Fotos", SkipReason.Offline, 18),
            new(@"D:\Projekte\Fotos", SkipReason.Link, 2),
            new(@"D:\Projekte\Archiv", SkipReason.Denied, 3),
            new(@"D:\Projekte\Entwürfe", SkipReason.Missing, 1),
            new(@"D:\Projekte\Videos", SkipReason.Other, 1)
        ];
        void Sample(bool scanning = false, bool watching = true, bool limited = false)
        {
            int total = rows.Sum(r => r.Count) + (limited ? 10 : 0);
            var root = new Folder(@"D:\Projekte", [], [], 0, 0, total);
            w.ShowFrame(new(1, new(root, scanning, watching), new([], 0), 0, Skipped: new(rows, total, limited)));
            w.SkipRows.SelectedIndex = 0;
        }
        Sample(scanning: true);
        Check(!w.SkipRetry.IsEnabled, "Kein erneutes Prüfen beim Lesen");
        Sample(watching: false);
        Check(!w.SkipRetry.IsEnabled, "Kein erneutes Prüfen ohne Überwachung");
        Sample(limited: true);
        Check(w.SkipInfo.IsVisible && w.SkipInfo.Text == TextExtension.T("SkipLimited", rows.Length) &&
            w.SkipTotal.Text == "35", "Nur Beispiele, vollständige Gesamtzahl");
        async Task Capture(string name, Scheme theme, int zoom, UiLanguage language)
        {
            w.Width = zoom == 100 ? 1040 : w.MinWidth;
            w.Height = zoom == 100 ? 650 : w.MinHeight;
            w.Apply(new(theme, zoom, language));
            Sample();
            await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2 && Math.Abs(w.ActualHeight - w.Height) < 2,
                "Größe der Übersicht");
            Check(w.SkipRows.IsVisible && w.SkipRows.ActualHeight >= 32 && w.SkipRows.Items.Count == rows.Length &&
                w.SkipBack.IsVisible && w.SkipJump.IsEnabled && w.SkipRetry.IsEnabled && w.Location.Text == @"D:\Projekte",
                "Beispieldaten und Aktionen sichtbar");
            w.Body.UpdateLayout();
            var gap = w.SkipInfo.TranslatePoint(new Point(), w.SkipBack).X - w.SkipBack.ActualWidth;
            Check(Math.Abs(gap - 14) <= 1, $"Abstand zum Titel bei {zoom} %: {gap}");
            var label = Child<StackPanel>(w.SkipBack, "")!.Children.OfType<TextBlock>().Last();
            Check(label.IsVisible == (zoom == 100) && label.Text == TextExtension.T("Back") &&
                !string.IsNullOrEmpty(AutomationProperties.GetName(w.SkipBack)), "Zurück mit Platz für den Titel");
            foreach (var row in rows.Take(zoom == 100 ? rows.Length : 1))
            {
                var item = w.SkipRows.ItemContainerGenerator.ContainerFromItem(row);
                string reason = TextExtension.T("Skip" + row.Reason);
                Check(item != null && AutomationProperties.GetName(item).Contains(reason) &&
                    AutomationProperties.GetName(item).Contains(row.Path), "Pfad und Grund zugänglich " + row.Reason);
            }
            Snapshot(w.Body, name, w.Scale.ScaleX, "artifacts/screenshots/skipped");
        }
        await Capture("Übersicht", Scheme.Light, 100, UiLanguage.German);
        await Capture("Dunkel", Scheme.Dark, 100, UiLanguage.German);
        Sample(limited: true);
        w.Body.UpdateLayout();
        Snapshot(w.Body, "AuszugDunkel", 1, "artifacts/screenshots/skipped");
        await Capture("Schmal", Scheme.Dark, 160, UiLanguage.German);
        await Capture("English", Scheme.Light, 100, UiLanguage.English);
        await Capture("Français", Scheme.Light, 100, UiLanguage.French);
        await Capture("Español", Scheme.Dark, 100, UiLanguage.Spanish);
        await Capture("Português", Scheme.Light, 100, UiLanguage.PortugueseBR);
        await Capture("Italiano", Scheme.Light, 160, UiLanguage.Italian);
        await Capture("Polski", Scheme.Light, 160, UiLanguage.Polish);
        await Capture("Ukrainian", Scheme.Light, 160, UiLanguage.Ukrainian);
        await Capture("Turkish", Scheme.Light, 160, UiLanguage.Turkish);
        await Capture("Russian", Scheme.Light, 160, UiLanguage.Russian);
        await Capture("Swedish", Scheme.Light, 160, UiLanguage.Swedish);
        await Capture("Romanian", Scheme.Light, 160, UiLanguage.Romanian);
        await Capture("Greek", Scheme.Light, 160, UiLanguage.Greek);
        await Capture("Malay", Scheme.Light, 160, UiLanguage.Malay);
        await Capture("Thai", Scheme.Light, 160, UiLanguage.Thai);
        await Capture("Korean", Scheme.Light, 160, UiLanguage.Korean);
        await Capture("SimpChinese", Scheme.Light, 160, UiLanguage.SimpChinese);
        await Capture("TradChinese", Scheme.Light, 160, UiLanguage.TradChinese);
        await Capture("Arabic", Scheme.Light, 160, UiLanguage.Arabic);
        await Capture("Hebrew", Scheme.Light, 160, UiLanguage.Hebrew);
        await Capture("Japanese", Scheme.Light, 160, UiLanguage.Japanese);
        await Capture("Vietnamese", Scheme.Light, 160, UiLanguage.Vietnamese);
        await Capture("Indonesian", Scheme.Light, 160, UiLanguage.Indonesian);
        await Capture("Czech", Scheme.Light, 160, UiLanguage.Czech);
        await Capture("Nederlands", Scheme.Light, 160, UiLanguage.Dutch);
        await Capture("Narrow", Scheme.Dark, 160, UiLanguage.English);
        Sample(limited: true);
        w.Body.UpdateLayout();
        Check(w.SkipRows.ActualHeight >= 32 && w.SkipJump.ActualWidth > 0 && w.SkipRetry.ActualWidth > 0,
            "Begrenzte Übersicht und Aktionen bei 160 %");
        Snapshot(w.Body, "Auszug", w.Scale.ScaleX, "artifacts/screenshots/skipped");
    }
}
