using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task FolderOverviewTests(string temp)
    {
        foreach (bool elevated in new[] { false, true })
            await CheckOverview(Directory.CreateDirectory(Path.Join(temp, elevated.ToString())).FullName, elevated);
    }

    static async Task CheckOverview(string temp, bool elevated)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Ordnerüberblick")).FullName;
        var archive = Directory.CreateDirectory(Path.Join(root, "Fotoarchiv")).FullName;
        var pictures = Directory.CreateDirectory(Path.Join(archive, "Bilder")).FullName;
        var cache = Directory.CreateDirectory(Path.Join(archive, "Cache")).FullName;
        var profile = Path.Join(temp, "overview.txt");
        var image = Path.Join(pictures, "Küste.jpg");
        File.WriteAllBytes(image, new byte[16384]);
        File.WriteAllBytes(Path.Join(root, "Anleitung.pdf"), new byte[8192]);
        File.WriteAllBytes(Path.Join(cache, "Vorschau.jpg"), new byte[32768]);
        Check(ScanExclusions.Save(profile, root, "", @"\Fotoarchiv\Cache"), "Auslassung vorbereiten");

        int? memoryBlockedWorker = null;
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false, Elevated = elevated,
            MemoryLimit = process => process.Id == memoryBlockedWorker
        };
        w.Show();
        try
        {
            await Until(() => w.Current is { Scanning: false, Watching: true, Root.Bytes: 24576 }, "Standardsuchlauf");
            w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
            MenuItem Command(ContextMenu menu, string key) =>
                menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, T(key)));
            void ChooseSize(string key)
            {
                Press(w.SummarySize);
                var menu = w.SummarySize.ContextMenu!;
                var command = Command(menu, key);
                Check(command.IsEnabled, key);
                menu.IsOpen = false;
                command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            Row Find(string name) => w.Rows.Items.Cast<Row>().Single(row => row.Name == name);
            void Capture(string name, string location)
            {
                var original = w.Location.Text;
                w.Location.Text = location;
                w.UpdateLayout();
                Snapshot(w.Body, name, w.Scale.ScaleX, "artifacts/screenshots/folder-overview");
                w.Location.Text = original;
            }

            async Task CheckNarrow(bool details)
            {
                double width = w.Width, height = w.Height;
                w.Width = w.MinWidth;
                w.Height = w.MinHeight;
                await Until(() => Math.Abs(w.ActualWidth - w.MinWidth) < 2, "Minimale Breite");
                foreach (var language in Enum.GetValues<UiLanguage>())
                {
                    w.Apply(new(details ? Scheme.Light : Scheme.Dark, 160, language));
                    w.UpdateLayout();
                    var action = details ? w.OverviewBack : w.OverviewOpen;
                    Check(action.IsVisible && action.ActualWidth > 40 && w.OverviewMessage.ActualWidth > 50 &&
                        w.Rows.ActualHeight > 30 && w.OverviewMessage.Text == T(details ? "OverviewDetails" : "OverviewHint"),
                        $"Überblick {language} · Details {details} · Liste {w.Rows.ActualHeight}");
                }
                w.Width = width;
                w.Height = height;
                w.Apply(new(details ? Scheme.Light : Scheme.Dark, 100, UiLanguage.German));
                await Until(() => Math.Abs(w.ActualWidth - width) < 2, "Breite wiederhergestellt");
            }

            ChooseSize("OverviewMode");
            await Until(() => w.OverviewOpen.IsEnabled && w.Current is { Watching: false, Root.Bytes: 24576 } &&
                w.Rows.Items.Count == 1, "Ordnerüberblick");
            int? overviewWorker = w.WorkerId;
            var folder = Find("Fotoarchiv");
            Check(folder is { Bytes: 16384, FileCount: 1, Skipped: 1 } && !w.Compare.IsEnabled &&
                !w.Types.IsEnabled && !w.Largest.IsEnabled && !w.Map.IsEnabled &&
                Equals(w.OverviewOpen.Content, T("OverviewRootOpen")), "Summen, Dateien im Scanziel und gesperrte Auswertungen");

            await CheckNarrow(false);
            w.ShowHistory();
            await Until(() => w.HistoryBack.IsVisible, "Gespeicherte Scans im Überblick");
            Check(!w.HistorySave.IsEnabled && !w.HistoryCsv.IsEnabled, "Verlauf und CSV gesperrt");
            Press(w.HistoryBack);
            await Until(() => w.Rows.Items.Count == 1, "Liste nach Verlauf wiederhergestellt");
            w.Rows.SelectedItem = Find("Fotoarchiv");
            Check(Equals(w.OverviewOpen.Content, T("OverviewOpen")), "Ausgewählten Zweig laden");
            Capture("Ordnerueberblick", @"D:\Projekte");
            w.Search.Text = "Anleitung";
            await Until(() => w.Rows.Items.Count == 0 && w.EmptyMessage.Text == T("NoMatches"), "Ordnersuche findet die Datei nicht");
            Check(!w.Kinds.IsVisible && w.OverviewMessage.Text == T("OverviewHint"), "Erklärung zum Suchumfang");
            w.Search.Text = "Foto";
            await Until(() => w.Rows.Items.Count == 1 && w.Rows.Tag is "Search", "Ordnersuche");
            w.Rows.SelectedItem = Find("Fotoarchiv");
            Check(w.PrepareRowMenu() && Command(w.Rows.ContextMenu!, "OverviewOpen").IsEnabled &&
                !Command(w.Rows.ContextMenu!, "RecycleMenu").IsEnabled && !Command(w.Rows.ContextMenu!, "PermanentMenu").IsEnabled,
                "Dateidetails im Menü und Löschsperren");
            w.BeginRecycle((Row)w.Rows.SelectedItem);
            w.BeginRecycle((Row)w.Rows.SelectedItem, true);
            Check(!w.RecyclePanel.IsVisible, "Keine Löschbestätigung im Überblick");

            Check(KeyDown(w.Rows, Key.Enter), "Details aus der Suche per Eingabetaste");
            await Until(() => w.OverviewBack.IsVisible && w.Current is { Scanning: false, Watching: false } detail &&
                detail.Root.Name == archive && detail.Root.Bytes == 16384 && w.Rows.Items.Count == 1, "Dateidetails nur im gewählten Zweig");
            Check(w.WorkerId != overviewWorker && w.Largest.IsEnabled && w.Types.IsEnabled && !w.Compare.IsEnabled,
                "Separater Detailprozess und Dateiauswertungen");
            await CheckNarrow(true);
            Capture("Dateidetails", @"D:\Projekte\Fotoarchiv");
            w.Search.Text = "Küste";
            await Until(() => w.Rows.Items.Cast<Row>().Any(row => row is { Name: "Küste.jpg", IsFolder: false }),
                "Dateinamen in den Details suchen");
            w.Rows.SelectedItem = Find("Küste.jpg");
            w.BeginRecycle(Find("Küste.jpg"), true);
            Check(!w.RecyclePanel.IsVisible && File.Exists(image), "Dateilöschung auch in Details gesperrt");
            Press(w.OverviewBack);
            await Until(() => w.WorkerId == overviewWorker && w.Search.Text == "Foto" &&
                w.Rows.SelectedItem is Row { Name: "Fotoarchiv" }, "Zur Suche und Auswahl im selben Überblick zurückkehren");

            ChooseSize("OverviewRootOpen");
            await Until(() => w.Current is { Scanning: false, Watching: false, Root.Bytes: 8192 } &&
                w.Rows.Items.Count == 1 && !Find("Anleitung.pdf").IsFolder, "Dateien direkt am Scanziel trotz Unterordner öffnen");
            Check(w.OverviewMessage.Text == T("OverviewRootDetails"), "Umfang der direkten Dateiliste erklärt");
            memoryBlockedWorker = w.WorkerId;
            await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Knappe Reserve beim Lesen der Dateien");
            Press(w.OverviewBack);
            await Until(() => w.WorkerId == overviewWorker && w.Search.Text == "Foto" &&
                w.Rows.SelectedItem is Row { Name: "Fotoarchiv" }, "Rückkehr auch nach Speichergrenze");

            Check(KeyDown(w.Rows, Key.F5), "F5 startet neuen Überblick");
            await Until(() => w.OverviewOpen.IsEnabled && w.WorkerId != overviewWorker &&
                w.Current is { Scanning: false, Watching: false, Root.Bytes: 24576 }, "F5 behält Modus");
            const string original = @"\Fotoarchiv\Cache";
            Check(ScanExclusions.Save(profile, root, original, "Cache*"), "Regelwechsel im Überblick");
            w.Rows.SelectedItem = Find("Fotoarchiv");
            Press(w.OverviewOpen);
            await Until(() => w.Current?.Error == "OverviewRulesChanged" &&
                w.EmptyMessage.IsVisible && w.EmptyMessage.Text == T("OverviewRulesChanged"), "Regelwechsel sichtbar");
            Check(File.Exists(image) && ScanExclusions.Save(profile, root, "Cache*", original), "Auslassungen wiederherstellen");
            Check(KeyDown(w.Rows, Key.F5), "F5 nach Regelwechsel");
            await Until(() => w.OverviewOpen.IsEnabled && w.Current?.Root.Name == root &&
                w.Current.Root.Bytes == 24576 && w.Current.Error == null, "Überblick nach Regelwechsel neu eingelesen");
            ChooseSize("NormalScan");
            await Until(() => !w.OverviewBar.IsVisible && w.Current is { Scanning: false, Watching: true } &&
                w.Rows.Items.Count == 2, "Zurück zum Standardsuchlauf");
        }
        finally { w.Close(); }
    }
}
