using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task ExclusionTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Scanumfang")).FullName;
        var cache = Directory.CreateDirectory(Path.Join(root, "Cache")).FullName;
        var photos = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var profile = Path.Join(temp, "exclusions.txt");
        File.WriteAllBytes(Path.Join(cache, "Bild.jpg"), new byte[32]);
        File.WriteAllBytes(Path.Join(photos, "Urlaub.jpg"), new byte[16]);
        var w = Open(root, profile);
        Task Ready(long bytes, int rows) => Until(() => w.Current is { Scanning: false, Watching: true } s &&
            s.Root.Bytes == bytes && w.Rows.Items.Count == rows, $"Umfang {bytes}");
        MenuItem Command(ContextMenu menu, string key) => menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, T(key)));
        async Task Edit()
        {
            Press(w.SummarySize);
            var menu = w.SummarySize.ContextMenu!;
            var item = Command(menu, "ExclusionTitle");
            Check(item.IsChecked == (w.Current!.ExclusionCount > 0) && Command(menu, "DiskSpace").IsEnabled,
                "Aktive Regeln und Ordnerbelegung");
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => w.ExclusionPanel.IsVisible && w.ExclusionRules.IsEnabled, "Regeln öffnen");
        }
        try
        {
            await Ready(48, 2);
            w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
            var worker = w.WorkerId;
            await Edit();
            w.ExclusionRules.Text = "Cache";
            Check(KeyDown(w.ExclusionRules, Key.Escape) && !w.ExclusionPanel.IsVisible && w.Browser.IsEnabled &&
                w.WorkerId == worker && ScanExclusions.Read(profile, root) == "", "Abbruch ohne Speicherung");
            w.Rows.SelectedItem = w.Rows.Items.Cast<Row>().Single(r => r.Name == "Cache");
            Check(w.PrepareRowMenu(), "Kontextmenü");
            Command(w.Rows.ContextMenu!, "ExclusionAdd").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => w.ExclusionRules.IsEnabled && w.ExclusionRules.Text == @"\Cache", "Genauer Vorschlag");
            w.ExclusionRules.Text = @"..\Cache";
            Press(w.ExclusionSave);
            Check(w.ExclusionStatus.Text == T("ExclusionInvalid") && !w.Browser.IsEnabled && w.WorkerId == worker,
                "Ungültige Eingabe bewahrt den bisherigen Scan");
            w.ExclusionRules.Text = "\\Cache\r\nBuild*\r\nnode_modules";
            Press(w.ExclusionSave);
            Press(w.ExclusionSave);
            await Ready(16, 1);
            Check(w.Current is { ExclusionCount: 3, Root.Skipped: 1 } && w.WorkerId != worker && w.Browser.IsEnabled &&
                w.Status.Text.Contains(T("ExclusionActive", 3)) && w.Rows.Items.Cast<Row>().Single().Name == "Fotos",
                "Scan nach dem Speichern");
            w.MeasureSpace(root);
            await Until(() => w.UsageNumbers.IsVisible && w.UsageClose.IsEnabled, "Einzelmessung nach Ausschluss");
            Check(w.UsageLogical.Text.StartsWith(Display.Size(16)) && w.UsageStatus.Text.Contains(T("ExclusionActive", 3)),
                "Einzelmessung verwendet dieselben Regeln");
            Press(w.UsageClose);
            var saved = ScanExclusions.Read(profile, root)!;
            Check(ScanExclusions.Save(profile, root, saved, "Fotos"), "Regelwechsel im anderen Fenster");
            w.MeasureSpace(root);
            await Until(() => w.UsageStatus.Text == T("Failed") && !w.UsageNumbers.IsVisible, "Abweichenden Stand ablehnen");
            Press(w.UsageClose);
            Check(ScanExclusions.Save(profile, root, "Fotos", saved), "Ursprüngliche Regeln");
            w.Rows.SelectedIndex = 0;
            Check(w.PrepareRowMenu() && !Command(w.Rows.ContextMenu!, "RecycleMenu").IsEnabled &&
                !Command(w.Rows.ContextMenu!, "PermanentMenu").IsEnabled, "Keine Ordnerlöschung bei Ausschlüssen");
            w.BeginRecycle((Row)w.Rows.SelectedItem, true);
            Check(!w.RecyclePanel.IsVisible && w.Status.Text == T("ExclusionSafety"), "Löschsperre erklären");
            Press(w.SkipButton);
            await Until(() => w.SkipRows.SelectedItem is SkippedRow { Reason: SkipReason.Excluded } && !w.SkipRetry.IsEnabled, "Eigener Grund");
            Press(w.SkipBack);
            Press(w.SummarySize);
            var menu = w.SummarySize.ContextMenu!;
            menu.IsOpen = false;
            Command(menu, "AllocationScan").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => w.Current is { Scanning: false, Watching: false, ExclusionCount: 3, Root.FileCount: 1 } &&
                w.Rows.Items.Count == 1 && w.Rows.Items[0] is Row { Name: "Fotos", IsAllocated: true }, "Belegungsbaum ohne Cache");
            w.Close();
            await w.Saving;
            w = Open(root, profile);
            await Ready(16, 1);
            await Edit();
            Check(w.ExclusionRules.Text == "\\Cache\r\nBuild*\r\nnode_modules", "Regeln nach Neustart");
            w.ExclusionTarget.Text = w.Location.Text = @"D:\Projekte";
            w.UpdateLayout();
            Snapshot(w.Body, "Ausschluss41", w.Scale.ScaleX, "artifacts/screenshots/exclusions");
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            foreach (var language in Enum.GetValues<UiLanguage>().Where(l => l != UiLanguage.Auto))
            {
                w.Apply(new(Scheme.Light, 160, language));
                w.UpdateLayout();
                Check(w.ExclusionSave.IsVisible && Equals(w.ExclusionSave.Content, T("ExclusionApply")) &&
                    w.ExclusionSave.ActualWidth <= w.ExclusionPanel.ActualWidth, "Regeln bei großer Schrift " + language);
            }
            w.ExclusionRules.Clear();
            using (File.Open(Directory.GetFiles(profile + ".exclusions").Single(), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Press(w.ExclusionSave);
                await Until(() => w.ExclusionStatus.Text == T("SaveError") && w.ExclusionSave.IsEnabled, "Schreibfehler melden");
                Check(w.Current!.Root.Bytes == 16, "Bisherige Auswahl erhalten");
            }
            Press(w.ExclusionSave);
            await Ready(48, 2);
            Check(w.Current is { ExclusionCount: 0, Root.Skipped: 0 } && ScanExclusions.Read(profile, root) == "",
                "Regeln entfernen und vollständig neu scannen");
        }
        finally { w.Close(); await w.Saving; }
    }

    static async Task IndexTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Index", "Bilder")).FullName;
        var other = Directory.CreateDirectory(Path.Join(temp, "Index", "Ohne Index")).FullName;
        var first = Path.Join(root, "Pläne.txt");
        var second = Path.Join(root, "Ånderung.bin");
        var profile = Path.Join(temp, "index-preferences.txt");
        var storage = ScanIndex.DirectoryFor(profile, root);
        var cache = Path.Join(storage, "tree.bin");
        File.WriteAllBytes(first, [1, 2, 3]);
        var w = Open(root, profile);
        try
        {
            await Ready(3, false);
            Check(!Directory.Exists(profile + ".index"), "Normaler Scan legt keinen Index an");
            w.Apply(new(Scheme.Dark, 100, UiLanguage.German, ReadOnly: true));
            await OpenIndex(false);
            Check(w.IndexTarget.Text == Display.FileLabel(root) && w.IndexPath.Text == Display.FileLabel(storage), "Ziel und Speicherort");
            Check(w.IndexStatus.Text == T("IndexOff") && !w.Browser.IsEnabled, "Ausgeschalteter Index");
            IndexScreenshot("ntfs-index-aktivieren");
            Check(KeyDown(w.IndexClose, Key.Escape) && !w.IndexPanel.IsVisible && w.Browser.IsEnabled &&
                !Directory.Exists(profile + ".index"), "Abbruch per Escape ohne Speicherung");

            File.WriteAllText(profile + ".index", "Fremde Testdatei");
            await OpenIndex(false);
            var before = w.WorkerId;
            Press(w.IndexToggle);
            await Until(() => w.IndexStatus.Text == T("IndexChangeFailed") && w.IndexToggle.IsEnabled, "Zugriffsfehler beim Aktivieren");
            Check(w.WorkerId == before && File.ReadAllText(profile + ".index") == "Fremde Testdatei", "Fehler erhält Scan und fremde Datei");
            File.Delete(profile + ".index");
            Press(w.IndexToggle);
            Press(w.IndexToggle);
            await Ready(3, true);
            Check(w.WorkerId != before && w.Browser.IsEnabled && Directory.Exists(storage), "Aktivierung startet Scan neu und wird gespeichert");
            await OpenIndex(true);
            var state = w.Current!.IndexState!;
            Check(w.IndexStatus.Text == T(state), "Indexzustand im Panel sichtbar");
            IndexScreenshot("ntfs-index-status");
            Press(w.IndexClose);

            w.Start(other);
            await Ready(0, false);
            await OpenIndex(false);
            Check(w.IndexStatus.Text == T("IndexOff") && !ScanIndex.Enabled(profile, other) && ScanIndex.Enabled(profile, root),
                "Einstellung gehört nur zum gewählten Ziel");
            w.Close();
            File.Move(first, second);
            File.WriteAllBytes(second, [1, 2, 3, 4, 5]);

            w = Open(root, profile);
            await Ready(5, true);
            Check(w.Rows.Items.Cast<Row>().Single().FullPath == second, "Neues Fenster zeigt den geänderten Dateinamen");
            if (new DriveInfo(Path.GetPathRoot(root)!).DriveFormat == "NTFS")
            {
                Choose(1);
                await Until(() => w.Current is { Scanning: false, FastNtfs: true, IndexState: not null }, "Index mit Schnellscan");
                Choose(2);
                await Until(() => w.Current is { Scanning: false, FastNtfs: false, IndexState: not null }, "Index mit Standardsuchlauf");
            }

            await OpenIndex(true);
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            foreach (var language in Enum.GetValues<UiLanguage>().Where(language => language != UiLanguage.Auto))
            {
                w.Apply(new(Scheme.Light, 160, language));
                w.UpdateLayout();
                await Until(() => Equals(w.IndexToggle.Content, T("IndexDisable")), "Index-Schaltfläche übersetzt");
                Check(w.IndexToggle.IsVisible && w.IndexClose.IsVisible && w.IndexStatus.Text == T(w.Current!.IndexState!) &&
                    w.IndexToggle.ActualWidth <= w.IndexPanel.ActualWidth, $"Indexverwaltung bei 160 % · {language}");
            }
            w.Apply(new(Scheme.Light, 100, UiLanguage.English));
            await Until(() => Equals(w.IndexToggle.Content, T("IndexDisable")), "Sprache zurückwechseln");
            if (!File.Exists(cache)) File.WriteAllText(cache, "Test");
            before = w.WorkerId;
            using (var locked = File.Open(cache, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Press(w.IndexToggle);
                await Until(() => w.IndexStatus.Text == T("IndexChangeFailed") && w.IndexToggle.IsEnabled, "Gesperrten Index melden");
                Check(w.WorkerId == before && ScanIndex.Enabled(profile, root), "Fehlgeschlagene Löschung erhält den Scan und die Aktivierung");
            }
            Press(w.IndexToggle);
            await Ready(5, false);
            Check(w.WorkerId != before && !File.Exists(cache) && !Directory.Exists(storage) &&
                File.ReadAllBytes(second).SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }), "Ausschalten löscht den Index und erhält die Originale");
            await OpenIndex(false);
            Check(w.IndexStatus.Text == T("IndexOff") && !ScanIndex.Enabled(profile, root), "Wieder deaktiviert");
        }
        finally { w.Close(); }

        Task Ready(long bytes, bool enabled) => Until(() => w.Current is { Scanning: false, Watching: true } scan &&
            scan.Root.Bytes == bytes && (scan.IndexState != null) == enabled, $"Scan mit {bytes} Byte und Index={enabled}");

        async Task OpenIndex(bool enabled)
        {
            Choose(4, "IndexTitle");
            await Until(() => w.IndexPanel.IsVisible && w.IndexToggle.IsEnabled, "Indexverwaltung");
            Check(Equals(w.IndexToggle.Content, T(enabled ? "IndexDisable" : "IndexEnable")), "Passende Indexaktion");
        }

        void Choose(int index, string? key = null)
        {
            Press(w.SummarySize);
            var menu = w.SummarySize.ContextMenu!;
            var items = menu.Items.OfType<MenuItem>().ToArray();
            Check(items.Length == 7 && Equals(items[6].Header, T("OverviewMode")) &&
                Equals(items[5].Header, T("ExclusionTitle")) && Equals(items[4].Header, T("IndexTitle")) &&
                Equals(items[3].Header, T("AllocationScan")) && Equals(items[0].Header, T("DiskSpace")) &&
                Equals(items[1].Header, T("FastScan")) && Equals(items[2].Header, T("NormalScan")) &&
                (key == null || Equals(items[index].Header, T(key))), "Vorhandene Größenbefehle und Indexeinstieg");
            menu.IsOpen = false;
            items[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        void IndexScreenshot(string name)
        {
            var (location, indexTarget, indexPath) = (w.Location.Text, w.IndexTarget.Text, w.IndexPath.Text);
            w.Location.Text = w.IndexTarget.Text = @"C:\Beispiel\Bilder";
            w.IndexPath.Text = Path.Join(@"C:\Benutzer\Beispiel\AppData\Local\Platzblick\Anzeige.txt.index", Path.GetFileName(storage));
            w.UpdateLayout();
            Snapshot(w.Body, name, w.Scale.ScaleX, "artifacts/screenshots/index");
            (w.Location.Text, w.IndexTarget.Text, w.IndexPath.Text) = (location, indexTarget, indexPath);
        }
    }
}
