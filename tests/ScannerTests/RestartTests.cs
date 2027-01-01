using System.Diagnostics;
using System.Runtime.InteropServices;
using Platzblick.Core;

static class RestartTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool CreateHardLinkW(string link, string path, nint security);

    public static async Task Run(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Stand")).FullName;
        var profile = Path.Join(temp, "Profil");
        var dir = ScanIndex.DirectoryFor(profile, root);
        string file = Path.Join(dir, "tree.bin");
        static void Check(bool ok, string step)
        {
            if (!ok) throw new Exception("Index: " + step);
        }
        async Task<Snapshot> Read(bool fast = false, Func<string, IIndexJournal?>? open = null)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Snapshot? result = null;
            var clock = Stopwatch.StartNew();
            try
            {
                await Scanner.RunIndexed(root, state =>
                {
                    if (state.Scanning) return;
                    result = state;
                    cancel.Cancel();
                }, cancel.Token, null, fast, profile, open ?? NtfsJournal.Open);
            }
            catch (OperationCanceledException) when (result != null) { }
            Check(result is { Error: null, Watching: true }, "Abschluss");
            Console.WriteLine($"Index {result!.IndexState ?? "off"} · {result.Root.FileCount} · {clock.Elapsed.TotalMilliseconds:F1} ms");
            var expected = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => new FileInfo(f).Length);
            var expectedFolders = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).ToHashSet();
            long sum = expected.Values.Sum();
            void Match(Folder folder, string path)
            {
                foreach (var f in folder.Files)
                    Check(expected.Remove(Path.Join(path, f.Name), out var length) && length == f.Bytes, $"Datei {f.Name} {length} / {f.Bytes}");
                foreach (var sub in folder.Folders)
                {
                    var child = Path.Join(path, sub.Name);
                    Check(expectedFolders.Remove(child), "Ordner");
                    Match(sub, child);
                }
            }
            Match(result.Root, root);
            Check(result.Root.Bytes == sum && expected.Count == 0 && expectedFolders.Count == 0, "Vollständig");
            return result;
        }

        Check((await Read()).IndexState == null && !Directory.Exists(dir), "Standard");
        Check(ScanIndex.Enable(profile, root) && !ScanIndex.Enabled(profile, temp), "Nur dieses Ziel");
        Check((await Read(open: _ => null)).IndexState == "IndexUnavailable" && !File.Exists(file), "Journal fehlt");
        using var native = NtfsJournal.Open(root);
        if (native == null)
        {
            Check(ScanIndex.Disable(profile, root), "Abwahl");
            Console.WriteLine("Kein NTFS-Journal im temporären Verzeichnis.");
            return;
        }
        Check((await Read()).IndexState == "IndexSaved", "Leerer Index");
        var abandoned = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(abandoned, [3]);
        Check((await Read()).IndexState == "IndexReused" && !File.Exists(abandoned), "Leerer Neustart");
        for (int i = 0; i < 256; i++)
        {
            var folder = Directory.CreateDirectory(Path.Join(root, $"Fotos {i}")).FullName;
            for (int j = 0; j < 16; j++) File.WriteAllBytes(Path.Join(folder, $"Bild {j}"), new byte[j]);
        }
        var original = Path.Join(temp, "Original");
        File.WriteAllBytes(original, new byte[123]);
        Check(CreateHardLinkW(Path.Join(root, "Fotos 33", "Link"), original, 0), "Hardlink");
        File.WriteAllBytes(file, [1,2,3]);
        Check((await Read()).IndexState == "IndexSaved", "Defekter Index");
        Check((await Read(true)).IndexState == "IndexReused", "Schnellscan");
        File.WriteAllBytes(original, new byte[77]);
        File.Move(Path.Join(root, "Fotos 0", "Bild 0"), Path.Join(root, "Fotos 4", "Verschoben"));
        File.Delete(Path.Join(root, "Fotos 1", "Bild 1"));
        Directory.Move(Path.Join(root, "Fotos 2"), Path.Join(root, "Umbenannt"));
        Directory.Delete(Path.Join(root, "Fotos 3"), true);
        Directory.CreateDirectory(Path.Join(root, "Fotos 3", "Leer"));
        File.WriteAllBytes(Path.Join(root, "Fotos 5", "Bild 1"), new byte[99]);
        Check((await Read()).IndexState == "IndexReused", "Änderungen während der Pause");
        File.Delete(Path.Join(root, "Fotos 33", "Link"));
        var bytes = File.ReadAllBytes(file);
        bytes[^1] ^= 1;
        File.WriteAllBytes(file, bytes);
        Check((await Read()).IndexState == "IndexSaved", "Prüfsumme");
        Check((await Read(open: _ => new Gap(native))).IndexState == "IndexSaved", "Journal-Lücke");
        Check(ScanIndex.Disable(profile, root) && !Directory.Exists(dir), "Entfernen");
        Check((await Read()).IndexState == null && !Directory.Exists(dir), "Dauerhafte Abwahl");
    }

    sealed class Gap(IIndexJournal actual) : IIndexJournal
    {
        public ulong RootId => actual.RootId;
        public ulong Volume => actual.Volume;
        public ulong JournalId => actual.JournalId;
        public long NextUsn => actual.NextUsn;
        public bool Replay(ulong id, long from, Action<ulong, ulong, string, bool> changed, CancellationToken token) => false;
        public void Dispose() { }
    }
}
