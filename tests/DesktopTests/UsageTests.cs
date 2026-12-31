using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
            string special = Path.Join(temp, sparse ? "sparse.bin" : "compressed.bin");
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
            Choose(1);
            await Until(() => w.Current is { Scanning: false, FastNtfs: true }, "NTFS-Schnellscan");
            Choose(2);
            await Until(() => w.Current is { Scanning: false, FastNtfs: false }, "Zurück zum Standardsuchlauf");
        }
        finally { w.Close(); }
    }
}
