using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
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
            Check(items.Length == 5 && Equals(items[3].Header, T("AllocationScan")) && Equals(items[0].Header, T("DiskSpace")) &&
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
