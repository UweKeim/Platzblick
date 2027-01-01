using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool CreateHardLinkW(string link, string path, nint security);

    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle, uint code,
        ref short input, int length, nint output, int size, out int returned, nint overlapped);

    static async Task UsageTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, nameof(UsageTests))).FullName;
        var profile = Path.Join(temp, "usage.txt");
        DiskUsage Read(string path) => DiskUsage.Measure(path, CancellationToken.None);
        Check(Read(root) == new DiskUsage(0, 0, 0, 0, 0), "Leerer Ordner");
        var path = Path.Join(root, "Pläne.bin");
        Check(Read(path).Skipped == 1, "Fehlende Datei");
        File.WriteAllBytes(path, new byte[65536]);
        var file = Read(path);
        Check(file.Files == 1 && file.Allocated > 0 && file.Logical == 65536, "Einzeldatei");
        if (new DriveInfo(Path.GetPathRoot(root)!).DriveFormat != "NTFS") return;
        foreach (bool sparse in new[] { true, false })
        {
            var specialRoot = Directory.CreateDirectory(Path.Join(temp, sparse ? "Sparse" : "Compressed")).FullName;
            string special = Path.Join(specialRoot, sparse ? "sparse.bin" : "compressed.bin");
            using (var stream = File.Create(special))
            {
                if (!sparse)
                {
                    stream.Write(new byte[1048576]);
                    stream.Flush(true);
                }
                short format = 1;
                Check(DeviceIoControl(stream.SafeFileHandle, sparse ? 0x900c4u : 0x9c040u,
                    ref format, sparse ? 1 : 2, 0, 0, out _, 0), "NTFS-Dateiattribute setzen");
                if (sparse) stream.SetLength(1048576);
            }
            var measured = Read(special);
            Snapshot? result = null;
            Scanner.RunAllocated(specialRoot, state => result = state, default, (_, _) => throw new Exception("Unerwarteter Hardlink"));
            Check(result?.Root.Files.Single().Bytes == measured.Allocated, "Sonderdatei in der Baumansicht");
            Check(measured is { Files: 1, Logical: 1048576, Allocated: >= 0 and < 1048576 }, $"NTFS-Belegung sparse={sparse} {measured} {File.GetAttributes(special)}");
        }
        var nested = Directory.CreateDirectory(Path.Join(root, "Unterordner")).FullName;
        Check(CreateHardLinkW(Path.Join(nested, "Verweis.bin"), path, 0), "Hardlink anlegen");
        Check(Read(root) == new DiskUsage(131072, file.Allocated, 2, 2, 0), "Hardlinks nur einmal belegt");
        var deep = Directory.CreateDirectory(Path.Join(nested, new string('a', 150), new string('b', 110))).FullName;
        File.WriteAllBytes(Path.Join(deep, "Leer"), []);
        Check(Read(root).Files == 3, "Langer Pfad");
        try { DiskUsage.Measure(root, new CancellationToken(true)); throw new Exception("Abbruch fehlt"); }
        catch (OperationCanceledException) { }

        var offline = Path.Join(temp, "offline.bin");
        File.WriteAllText(offline, "Test");
        File.SetAttributes(offline, FileAttributes.Offline);
        try { Check(Read(offline) is { Files: 0, Skipped: 1 }, "Offline übersprungen"); }
        finally { File.SetAttributes(offline, FileAttributes.Normal); }

        var w = new MainWindow(root, Prepared(profile), profile) { ShowActivated = false };
        w.Show();
        try
        {
            await Until(() => w.Current is { Scanning: false, Watching: true }, "Normaler Scan");
            w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
            void Choose(int index)
            {
                Press(w.SummarySize);
                var menu = w.SummarySize.ContextMenu!;
                var item = menu.Items.OfType<MenuItem>().ElementAt(index);
                menu.IsOpen = false;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            Choose(0);
            Press(w.UsageClose);
            Check(!w.UsagePanel.IsVisible && w.Browser.IsEnabled, "Abbrechen");
            Choose(0);
            await Until(() => w.UsageNumbers.IsVisible, "Belegung");
            Check(w.UsageLogical.Text.StartsWith(Display.Size(131072)) &&
                w.UsagePhysical.Text.StartsWith(Display.Size(file.Allocated)), "Belegte Größe");
            w.UpdateLayout();
            Snapshot(w.Body, "belegung", w.Scale.ScaleX, "artifacts/screenshots/usage");
            Press(w.UsageClose);
            w.Apply(new(Scheme.Light, 150, UiLanguage.English));
            w.Rows.SelectedItem = w.Rows.Items.Cast<Row>().Single(row => row.FullPath == path);
            Check(w.PrepareRowMenu(), "Kontextmenü");
            w.Rows.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, TextExtension.T("DiskSpace")))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => w.UsageNumbers.IsVisible, "Einzeldatei bei 150 %");
            Check(w.UsageClose.IsVisible && w.UsageLogical.Text.StartsWith(Display.Size(file.Logical)), "Einzelmessung");
            Press(w.UsageClose);
            w.MeasureSpace(Path.Join(root, "missing.bin"));
            await Until(() => w.UsageStatus.Text.Contains(TextExtension.T("Ignored", 1)), "Fehlende Datei erklären");
            Check(!w.UsageNumbers.IsVisible, "Fehlende Datei ist keine leere Datei");
            Press(w.UsageClose);
            var cloud = Directory.CreateDirectory(Path.Join(root, "Cloud")).FullName;
            var placeholder = Path.Join(cloud, "Offline.txt");
            File.WriteAllText(placeholder, "Test");
            File.SetAttributes(placeholder, FileAttributes.Offline);
            Choose(3);
            await Until(() => w.Current is { Scanning: false, Watching: false, Error: null } &&
                w.Status.Text == TextExtension.T("AllocationSnapshot"), "Belegung im Baum");
            Check(w.Current!.Root.Bytes == file.Allocated && w.Current.Root.FileCount == 3 &&
                w.SizeLabel.Text == TextExtension.T("DiskSpace") && !w.Compare.IsEnabled, "Maß und Modus des gesamten Baums");
            Row Find(string name) => w.Rows.Items.Cast<Row>().Single(item => item.Name == name);
            var unknown = Find("Cloud");
            var display = new Display();
            Check(unknown.UnknownAllocation && unknown.Skipped == 1 &&
                new[] { "bytes", "share" }.All(key => (string)display.Convert(unknown, typeof(string), key, Display.Culture) == "—"),
                "Offline-Datei nicht als leere Datei anzeigen");
            File.SetAttributes(placeholder, FileAttributes.Normal);
            File.Delete(placeholder);
            var original = Find("Pläne.bin");
            Check(original.AllocatedTo == path && original.Bytes == file.Allocated && Display.AllocationHint(original) ==
                TextExtension.T("LinkOwner"), "Hardlink dem ersten Namen zugeordnet");
            w.Toggle(Find("Unterordner"));
            await Until(() => w.Rows.Items.Cast<Row>().Any(item => item.Name == "Verweis.bin"), "Hardlink im Unterordner");
            var link = Find("Verweis.bin");
            Check(link.AllocatedTo == path && link.Bytes == 0 && Display.AllocationHint(link)!.Contains(path), "Verweis ohne Doppelzählung");
            w.Rows.SelectedItem = link;
            Check(w.PrepareRowMenu() && w.Rows.ContextMenu!.Items.OfType<MenuItem>().TakeLast(2).All(item => !item.IsEnabled),
                "Beide Löscharten gesperrt");
            w.BeginRecycle(link, true);
            Check(!w.RecyclePanel.IsVisible, "Kein Löschen in der Momentaufnahme");
            w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
            await Until(() => w.BySize.Content.ToString()!.Contains("Belegt") &&
                w.Status.Text == TextExtension.T("AllocationSnapshot"), "Deutsche Belegungsansicht");
            var location = w.Location.Text;
            w.Location.Text = @"D:\Projekte";
            w.UpdateLayout();
            Snapshot(w.Body, "belegung-baum", w.Scale.ScaleX, "artifacts/screenshots/usage");
            w.Location.Text = location;
            File.WriteAllBytes(Path.Join(root, "Neuer Inhalt.bin"), new byte[65536]);
            Check(KeyDown(w.Rows, Key.F5), "F5 zur Neumessung");
            await Until(() => w.Current is { Scanning: false, Watching: false, Root.FileCount: 4 } &&
                w.Current.Root.Bytes == 2 * file.Allocated, "Aktualisierte Belegungsansicht");
            Choose(2);
            await Until(() => w.Current is { Scanning: false, Watching: true, Root.Bytes: 196608 } &&
                w.SizeLabel.Text == TextExtension.T("Total"), "Zurück zu logischen Größen");
            Choose(3);
            w.Start(nested);
            await Until(() => w.Current is { Scanning: false, Watching: true, Root.Bytes: 65536 } &&
                w.Current.Root.Name == nested, "Zielwechsel beendet Messung");
            Choose(1);
            await Until(() => w.Current is { Scanning: false, FastNtfs: true }, "NTFS-Schnellscan");
            Choose(2);
            await Until(() => w.Current is { Scanning: false, FastNtfs: false }, "Zurück zum Standardsuchlauf");
        }
        finally { w.Close(); }
    }
}
