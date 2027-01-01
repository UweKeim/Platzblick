using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using Platzblick.Core;

static partial class Program
{
    static bool _fastNtfs;

    static async Task Main(string[] args)
    {
        _fastNtfs = args.Contains("--fast-ntfs");
        string temp = Directory.CreateTempSubdirectory("Platzblick Prüflauf ").FullName;
        try
        {
            if (args.Contains("--overview"))
            {
                await FolderOverviewTests(temp);
                return;
            }
            Allocation(Directory.CreateDirectory(Path.Join(temp, "Belegung")).FullName);
            if (args.Contains("--allocation")) return;
            await ExcludedFolders(temp);
            if (args.Contains("--exclusions")) return;
            await FolderOverviewTests(temp);
            JournalTests.Run();
            IndexFileTests.Run();
            await RestartTests.Run(temp);
            if (args.Contains("--index")) return;
            await QueuedFolders(temp);
            await InvalidTargets(temp);
            await CompactNames(Directory.CreateDirectory(Path.Join(temp, "Blöcke")).FullName);
            await Contents(Directory.CreateDirectory(Path.Join(temp, "Inhalt")).FullName);
            await RepeatedNames(Directory.CreateDirectory(Path.Join(temp, "Namen")).FullName);
            await SkippedLimit(Directory.CreateDirectory(Path.Join(temp, "Auslassungen")).FullName);
            await Changes(Directory.CreateDirectory(Path.Join(temp, "Live")).FullName);
            await RefreshBranch(Directory.CreateDirectory(Path.Join(temp, "Aktualisieren")).FullName);
            await ConcurrentChanges(Directory.CreateDirectory(Path.Join(temp, "Parallel")).FullName, args.Contains("--stress"), args.Contains("--burst"));
            await BetweenLevels(Directory.CreateDirectory(Path.Join(temp, "Ebenen")).FullName);
            await Cancellation(Directory.CreateDirectory(Path.Join(temp, "Stopp")).FullName);
            Console.WriteLine("Alle Scannerprüfungen erfolgreich.");
        }
        finally
        {
            Directory.Delete(temp, true);
            Check(!Directory.Exists(temp), "Temporärer Testordner blieb bestehen.");
        }
    }

    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    static void CheckSkipped(Snapshot snapshot, params SkippedRow[] expected)
    {
        var report = SkippedReport.Build(snapshot.Root, default);
        Check(!report.Truncated && report.Total == snapshot.Root.Skipped && report.Total == expected.Sum(r => r.Count)
            && report.Rows.SequenceEqual(expected), $"Auslassungen falsch: {string.Join(", ", report.Rows.AsEnumerable())}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool CreateHardLinkW(string link, string path, nint security);

    static void Allocation(string root)
    {
        var links = new Dictionary<string, string>();
        Snapshot Read(string path)
        {
            links.Clear();
            Snapshot? result = null;
            Scanner.RunAllocated(path, s => result = s, default, links.Add);
            Check(result is { Scanning: false, Watching: false, IndexState: null }, "Messung abschließen");
            return result!;
        }
        Check(Read(root).Root is { Bytes: 0, FileCount: 0, Skipped: 0 }, "Leere Messung");
        Check(Read(Path.Join(root, "fehlt")) is { Error: not null, Root.Skipped: 1 }, "Fehlendes Ziel");
        var first = Path.Join(root, "A.bin");
        File.WriteAllBytes(first, new byte[65536]);
        long bytes = DiskUsage.Measure(first, default).Allocated;
        Check(bytes > 0 && Read(root).Root.Bytes == bytes, "Einzeldatei");
        if (new DriveInfo(Path.GetPathRoot(root)!).DriveFormat != "NTFS") return;
        var nested = Directory.CreateDirectory(Path.Join(root, "A")).FullName;
        var second = Path.Join(root, "Z.bin");
        var third = Path.Join(nested, "A.bin");
        Check(CreateHardLinkW(third, first, 0) && CreateHardLinkW(second, first, 0), "Hardlinks anlegen");
        var sparse = Path.Join(nested, "Sparse.bin");
        using (var stream = File.Create(sparse))
        {
            Check(DeviceIoControl(stream.SafeFileHandle, 0x900c4, 0, 0, 0, 0, out _, 0), "Sparse-Datei anlegen");
            stream.SetLength(1048576);
        }
        var offline = Path.Join(root, "offline");
        File.WriteAllText(offline, "Test");
        File.SetAttributes(offline, FileAttributes.Offline);
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var state = Read(root);
                Check(state.Root is { FileCount: 4, Skipped: 1 } && state.Root.Bytes == bytes &&
                    state.Root.Folders.Single().Bytes == 0 && links.Count == 3 && links[first] == first &&
                    links[second] == first && links[third] == first, "Einmalige Zuordnung über mehrere Ebenen");
                var search = Views.Build(state.Root, [], ".bin", Order.Size, true, default);
                Check(search.Rows.Length == 4 && search.Rows[0].FullPath == first &&
                    search.Rows[0].Fraction == 1 && search.Rows.Sum(row => row.Bytes) == bytes, "Belegte Treffer sortieren");
                var group = Views.Build(state.Root, [nested], "", Order.Size, true, default, groupBelow: 1024, groupName: "Klein");
                Check(group.Rows.Any(row => row.IsGroup && row.Bytes == 0 && row.FileCount == 2), "Gruppe im Unterordner");
            }
            Check(Read(nested).Root.Bytes == bytes && links[third] == third, "Teilscan hat eigene Zuordnung");
            File.Delete(first);
            Check(Read(root).Root.Bytes == bytes && links[third] == second, "Zuordnung nach Änderung");
            using var cancel = new CancellationTokenSource();
            try
            {
                Scanner.RunAllocated(root, s => { Check(s.Scanning, "Kein Abschluss nach Abbruch"); cancel.Cancel(); },
                    cancel.Token, (_, _) => throw new Exception("Abbruch übergangen"));
                throw new Exception("Abbruch fehlt");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        finally { File.SetAttributes(offline, FileAttributes.Normal); }
        Console.WriteLine("Belegung, Hardlinks, Suchtreffer, Gruppen und Abbruch geprüft.");
    }

    static async Task ExcludedFolders(string temp)
    {
        string profile = Path.Join(temp, "profile.txt");
        string root = Directory.CreateDirectory(Path.Join(temp, "Auswahl")).FullName;
        string outer = Directory.CreateDirectory(Path.Join(root, "A")).FullName;
        string hidden = Directory.CreateDirectory(Path.Join(outer, "Cache")).FullName;
        string visible = Directory.CreateDirectory(Path.Join(root, "Cache")).FullName;
        string build = Directory.CreateDirectory(Path.Join(root, "Build42")).FullName;
        File.WriteAllBytes(Path.Join(hidden, "hidden.txt"), new byte[64]);
        File.WriteAllBytes(Path.Join(visible, "visible.txt"), new byte[16]);
        File.WriteAllBytes(Path.Join(build, "Build.txt"), new byte[32]);
        File.WriteAllBytes(Path.Join(outer, "Build99"), new byte[8]);
        const string rules = "\\a\\Cache\r\nbuild??\r\nBUILD??";
        foreach (var invalid in new[] { @"\\server", "..", @"A\..\B", @"C:\A", "*", @"A\*", "A\n\0", new string('x', 8193),
            string.Join('\n', Enumerable.Range(1, 65)) })
            Check(ScanExclusions.Parse(root, invalid) == null, "Ungültige Regel");
        var parsed = ScanExclusions.Parse(root, rules)!;
        Check(parsed.Count == 2 && parsed.Matches(outer, "cache") && !parsed.Matches(root, "Cache") &&
            parsed.UnderExcludedFolder(Path.Join(hidden, "x")) && !parsed.UnderExcludedFolder(hidden) &&
            !parsed.UnderExcludedFolder(Path.Join(outer, "Cache-alt", "x")), "Genauer Geltungsbereich");
        Check(ScanExclusions.Parse(@"C:\", @"\Temp")!.UnderExcludedFolder(@"C:\temp\file") &&
            ScanExclusions.Parse(@"\\srv\share", "Cache*")!.UnderExcludedFolder(@"\\srv\share\X\cache12\a"), "Wurzeln");
        Check(ScanExclusions.Save(profile, root, "", rules) && !ScanExclusions.Save(profile, root, "", "changed") &&
            ScanExclusions.Read(profile, root.ToUpperInvariant()) == rules && ScanExclusions.Read(profile, outer) == "", "Parallele Fenster");
        var file = Directory.GetFiles(profile + ".exclusions").Single();
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(!ScanExclusions.Save(profile, root, rules, ""), "Gesperrte Regeln");
            await using var blocked = new Scan(root, profile: profile);
            var error = await blocked.Until(s => !s.Scanning);
            Check(error is { Error: "ExclusionReadError", Root.FileCount: 0 }, "Unlesbare Regeln stoppen den Scan");
        }
        Check(ScanIndex.Enable(profile, root), "Index vormerken");
        Snapshot? allocated = null;
        Scanner.RunAllocated(root, s => allocated = s, default, (_, _) => { }, profile);
        var expected = DiskUsage.Measure(visible, default).Allocated + DiskUsage.Measure(Path.Join(outer, "Build99"), default).Allocated;
        Check(allocated is { ExclusionCount: 2, Watching: false, Root.Skipped: 2, Root.FileCount: 2 } &&
            allocated.Root.Bytes == expected && allocated.Root.Folders.All(f => f.Name != "Build42"), "Belegung ohne ausgeschlossene Ordner");
        var measurement = DiskUsage.Measure(root + "\\", default, parsed);
        Check(measurement is { Logical: 24, Files: 2, Skipped: 2 } && measurement.Allocated == expected &&
            DiskUsage.Measure(outer, default, parsed) is { Logical: 8, Files: 1, Skipped: 1 } &&
            parsed.Revision != null && parsed.Revision == allocated!.ExclusionRevision, "Dieselben Regeln für Einzelmessungen");
        foreach (bool fast in new[] { false, true })
        {
            await using var scan = new Scan(root, fastNtfs: fast, profile: profile);
            var first = await scan.Until(s => !s.Scanning);
            Check(first is { IndexState: "IndexPaused", ExclusionCount: 2, Watching: true, Root.Bytes: 24, Root.FileCount: 2 } &&
                first.FastNtfs == fast && !File.Exists(Path.Join(ScanIndex.DirectoryFor(profile, root), "tree.bin")), "Teilscan ohne Index");
            CheckSkipped(first, new(root, SkipReason.Excluded, 1), new(outer, SkipReason.Excluded, 1));
            Check(Views.Build(first.Root, [], "hidden", Order.Size, true, default).Matches == 0, "Kein verdeckter Treffer");
            await scan.Refresh(hidden, RefreshStatus.Missing);
            File.WriteAllBytes(Path.Join(hidden, "secret.bin"), [1, 2]);
            var refresh = await scan.Refresh(outer, RefreshStatus.Partial);
            Check(refresh.Root.Bytes == 24, "Auslassung nach Teilaktualisierung");
            string unhidden = Path.Join(outer, "Cache-alt");
            Directory.Move(hidden, unhidden);
            await scan.Until(s => s.Root is { Bytes: 90, FileCount: 4, Skipped: 1 });
            Directory.Move(unhidden, hidden);
            await scan.Until(s => s.Root is { Bytes: 24, FileCount: 2, Skipped: 2 });
        }
        Check(ScanExclusions.Save(profile, root, rules, "") && !File.Exists(file) && ScanIndex.Disable(profile, root), "Regeln löschen");
        await using var complete = new Scan(root, profile: profile);
        Check((await complete.Match(root)).Root.Bytes == 122, "Erneuter Scan ohne Regeln");
        Console.WriteLine("Ausschlüsse, beide Leser, Indexpause und Live-Änderungen geprüft.");
    }

    static async Task QueuedFolders(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, new string('Ä', 170))).FullName;
        for (int i = 0; i < 128; i++)
        {
            var leaf = Directory.CreateDirectory(Path.Join(root, $"Reihe {i}", "同じ", "Tief")).FullName;
            File.WriteAllBytes(Path.Join(leaf, "Messung"), new byte[i + 1]);
        }
        await using var scan = new Scan(root);
        var first = await scan.Match(root);
        Check(first.Root.Folders.Length == 128 && first.Root.Skipped == 0 &&
            first.Root.Folders.All(f => f.Folders.Single().Folders.Single().Bytes == int.Parse(f.Name[6..]) + 1),
            "Gleichnamige Unterordner müssen dem richtigen Elternpfad zugeordnet bleiben.");
        Console.WriteLine("128 parallele Zweige mit langen Unicode-Pfaden geprüft.");
    }

    static async Task CompactNames(string root)
    {
        // Mehr als ein nativer Leseblock. Die Namenslängen wechseln von Eintrag zu Eintrag.
        for (int i = 0; i < 800; i++)
            File.WriteAllBytes(Path.Join(root, $"Größe {i:D4} 🚲 {new string('a', i % 200)}.dat"), new byte[i % 17]);
        var sub = Directory.CreateDirectory(Path.Join(root, "Unterordner")).FullName;
        await using var standard = new Scan(root, fastNtfs: false);
        var original = await standard.Match(root);
        await using var native = new Scan(root, fastNtfs: true);
        var current = await native.Match(root);
        Check(!original.FastNtfs && current.FastNtfs && original.Root.Files.SequenceEqual(current.Root.Files),
            "NTFS-Lesepfad oder Reihenfolge weicht ab.");
        foreach (var file in current.Root.Files)
        {
            var (name, bytes) = file;
            var expected = new DiskFile(name, bytes);
            Check(file == expected && file.GetHashCode() == expected.GetHashCode() &&
                (file with { Bytes = long.MaxValue }) == new DiskFile(name, long.MaxValue) &&
                (file with { Name = "Neu" }) == new DiskFile("Neu", bytes), "Dateiname oder Größe verändert.");
        }
        var view = Views.Build(current.Root, [], "GRÖßE", Order.Name, false, default,
            filter: new(root, ExactExtension: ".DAT"));
        Check(view.Matches == 800 && view.Rows.Select(r => r.Name).SequenceEqual(
            original.Root.Files.Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase)), "Suche oder Sortierung falsch.");
        var fileName = current.Root.Files[^1].Name;
        var bookmarks = BookmarkReport.Build(current.Root, [new(Path.Join(root, fileName), false)], default);
        Check(bookmarks.Rows.Single().Bytes == current.Root.Files[^1].Bytes &&
            FileTypes.Build(current.Root, new(root), default).Rows.Single().FileCount == 800 &&
            SpaceMap.Build(current.Root, root, default).Items.Take(12).All(i => i.Bytes == 16), "Folgeansichten falsch.");

        using (var locked = CreateFileW(sub, 1, FileShare.None, 0, FileMode.Open, 0x02000000, 0))
        {
            Check(!locked.IsInvalid, "Sperre fehlt.");
            var denied = await native.Refresh(sub, RefreshStatus.Unavailable);
            Check(!denied.FastNtfs, "Standardrückfall fehlt.");
            CheckSkipped(denied, new SkippedRow(sub, SkipReason.Other, 1));
        }
        var refreshed = await native.Refresh(sub, RefreshStatus.Complete);
        Check(!refreshed.FastNtfs && Matches(refreshed.Root, new(root)), "Fehler nach dem Rückfall.");
        await using var extended = new Scan(@"\\?\" + root, fastNtfs: true);
        var fallback = await extended.Until(s => !s.Scanning);
        Check(!fallback.FastNtfs && fallback.Error == null && fallback.Root.Files.SequenceEqual(current.Root.Files),
            "Erweiterter Pfad ohne Standardrückfall.");
        Console.WriteLine("Namensblöcke, Such- und Sortierfolge, NTFS-Vergleich, Sperre und Rückfall geprüft.");
    }

    static async Task RepeatedNames(string root)
    {
        const string name = "Bericht.pdf";
        var first = Directory.CreateDirectory(Path.Join(root, "Eingang")).FullName;
        var second = Directory.CreateDirectory(Path.Join(root, "Archiv")).FullName;
        File.WriteAllBytes(Path.Join(first, name), [1]);
        File.WriteAllBytes(Path.Join(second, name), [2, 3]);
        await using var scan = new Scan(root);
        var original = (await scan.Match(root)).Root;
        var refreshed = (await scan.Refresh(first, RefreshStatus.Complete)).Root;
        var again = refreshed.Folders.Single(f => f.Name == "Eingang").Files.Single();
        // Beim ersten parallelen Lesen können beide Ordner noch eigene Kopien angelegt haben.
        Check(original.Folders.Any(f => ReferenceEquals(f.Files.Single().Name, again.Name)) &&
            again.Bytes == 1 && refreshed.Bytes == 3 && Matches(refreshed, new(root)),
            "Gleichen Namen erneut verwenden, Größen und Pfade getrennt halten.");

        foreach (var value in new[] { "Bericht\u200E.pdf", "Café", "Cafe\u0301", new string('x', 96), new string('x', 97) })
            File.WriteAllBytes(Path.Join(second, value), [4, 5]);
        File.WriteAllBytes(Path.Join(first, name), [6, 7, 8]);
        File.Move(Path.Join(second, name), Path.Join(second, "Kopie.pdf"));
        File.Move(Path.Join(second, "Kopie.pdf"), Path.Join(second, "bericht.pdf"));
        var changed = (await scan.Match(root)).Root;
        Check(changed.Bytes == 15 && changed.FileCount == 7 &&
            changed.Folders.Single(f => f.Name == "Archiv").Files.Any(f => f.Name == "bericht.pdf") &&
            original.Bytes == 3 && original.Folders.All(f => f.Files.Single().Name == name),
            "Großschreibung, Zeichen, Dateigrößen und frühere Ansicht.");
        Console.WriteLine("Gleichnamige Dateien, erneutes Lesen, Schreibweise und unveränderte frühere Ansicht geprüft.");
    }

    static async Task SkippedLimit(string root)
    {
        for (int i = 0; i < 101; i++)
        {
            var folder = Directory.CreateDirectory(Path.Join(root, $"Test{i:D3}")).FullName;
            var file = Path.Join(folder, "nicht anzeigen");
            File.WriteAllText(file, "x");
            File.SetAttributes(file, FileAttributes.Offline);
        }
        await using var scan = new Scan(root);
        var snapshot = await scan.Until(s => !s.Scanning);
        var tree = snapshot.Root;
        var report = SkippedReport.Build(tree, default);
        Check(report is { Truncated: true, Total: 101, Rows.Length: 100 }
            && report.Rows.All(r => r.Count == 1 && r.Reason == SkipReason.Offline && Path.GetDirectoryName(r.Path) == root)
            && report.Rows.Distinct().Count() == 100
            && report.Rows.SequenceEqual(SkippedReport.Build(tree, default).Rows), "Begrenzung oder Reihenfolge falsch.");
        var exactly = tree with { Folders = tree.Folders[..100], Skipped = 100 };
        Check(SkippedReport.Build(exactly, default) is { Truncated: false, Total: 100, Rows.Length: 100 },
            "Bei genau 100 Zeilen fälschlich gekürzt.");
        var deep = tree with { Name = Path.Join(root, string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat(new string('x', 200), 12))) };
        var reduced = SkippedReport.Build(deep, default);
        Check(reduced is { Truncated: true, Total: 101, Rows.Length: > 0 and < 100 }
            && reduced.Rows.Sum(r => r.Path.Length) <= 65536 && reduced.Rows.All(r => Path.GetDirectoryName(r.Path) == deep.Name),
            "Pfadbudget überschritten oder Pfad abgeschnitten.");
        try
        {
            SkippedReport.Build(tree, new CancellationToken(true));
            throw new InvalidOperationException("Abbruch bei Auslassungen ignoriert.");
        }
        catch (OperationCanceledException) { }

        var empty = new Folder("leer", [], [], 0, 0, 0);
        var wide = tree with { Folders = [.. Enumerable.Repeat(empty, 200_000), .. tree.Folders] };
        long start = GC.GetAllocatedBytesForCurrentThread();
        var rows = SkippedReport.Build(wide, default);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(bytes < 1024 * 1024 && rows.Rows.SequenceEqual(report.Rows), "Zusatzspeicher wächst mit Ordnerbreite.");
        Console.WriteLine($"Auslassungen: 200.101 Ordner, 101 betroffen, 100 Beispiele, {bytes:N0} B für die Übersicht.");
    }

    static async Task InvalidTargets(string root)
    {
        var file = Path.Join(root, "Datei");
        File.WriteAllText(file, "x");
        foreach (var target in new[] { file, "", Path.Join(root, "fehlt"), "ungültig\0" })
        {
            Snapshot? result = null;
            await Scanner.RunAsync(target, s => result = s, default, fastNtfs: _fastNtfs).WaitAsync(TimeSpan.FromSeconds(5));
            Check(result is { Scanning: false, Watching: false, Error.Length: > 0, Root.Skipped: 1 }, "Fehler nicht gemeldet.");
        }
        Console.WriteLine("Ungültiges Ziel, Datei, fehlender Ordner geprüft.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool DeviceIoControl(SafeFileHandle file, uint control, IntPtr input, uint inputSize,
        IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    internal static void Junction(string root, string name, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J {name} {target}")
        {
            WorkingDirectory = root,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        })!;
        process.WaitForExit();
        Check(process.ExitCode == 0, "Test-Junction fehlgeschlagen.");
    }

    static async Task Contents(string root)
    {
        var deep = root;
        for (int i = 0; i < 48; i++)
            deep = Directory.CreateDirectory(Path.Join(deep, "Größe 你好")).FullName;
        var huge = Path.Join(deep, "groß.bin");
        using var locked = File.OpenHandle(huge, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        // NTFS-Testdatei mit logischer Größe über 4 GiB, ohne diesen Platz zu belegen.
        Check(DeviceIoControl(locked, 0x900c4, 0, 0, 0, 0, out _, 0), "Sparse-Datei nicht verfügbar.");
        const long size = (1L << 32) + 77;
        RandomAccess.SetLength(locked, size);
        File.WriteAllText(Path.Join(root, "leer"), "");
        var hidden = Path.Join(root, "versteckt");
        File.WriteAllText(hidden, "abc");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        var offline = Path.Join(deep, "offline");
        File.WriteAllText(offline, "abcd");
        File.SetAttributes(offline, FileAttributes.Offline);
        foreach (var name in new[] { "Platzhalter", "Wolke" })
        {
            var path = Path.Join(root, name);
            File.WriteAllText(path, "x");
            File.SetAttributes(path, FileAttributes.Offline);
        }
        var loop = Path.Join(root, "Schleife");
        Junction(root, "Schleife", ".");
        try
        {
            await using var scan = new Scan(root + @"\.\");
            var snapshot = await scan.Until(s => !s.Scanning);
            Check(snapshot.Root.Name == root, "Zielpfad nicht normalisiert.");
            Check(snapshot.Root is { FileCount: 3, Bytes: size + 3, Skipped: 4 }, $"Summen falsch: {snapshot.Root}");
            CheckSkipped(snapshot, new(root, SkipReason.Offline, 2), new(root, SkipReason.Link, 1),
                new(deep, SkipReason.Offline, 1));
            var folder = snapshot.Root;
            for (int i = 0; i < 48; i++)
            {
                folder = folder.Folders.Single();
                Check(folder is { Name: "Größe 你好", Bytes: size, FileCount: 1, Skipped: 1 }, "Teilbaum fehlerhaft.");
            }
            Check(folder.Files.Single() == new DiskFile("groß.bin", size), "Gesperrte Datei fehlt.");
            Snapshot? error = null;
            await Scanner.RunAsync(loop, s => error = s, default, fastNtfs: _fastNtfs).WaitAsync(TimeSpan.FromSeconds(5));
            Check(error is { Error: not null, Watching: false, Root.Skipped: 1 }, "Junction als Ziel verfolgt.");
            CheckSkipped(error!, new SkippedRow(loop, SkipReason.Link, 1));
            Check(File.GetAttributes(offline).HasFlag(FileAttributes.Offline), "Offline-Attribut verändert.");
        }
        finally
        {
            Directory.Delete(loop);
        }
        Console.WriteLine("Langer Pfad, Junction, Offline-Datei, versteckte und gesperrte Datei über 4 GiB geprüft.");
    }

    static async Task Changes(string root)
    {
        await using var scan = new Scan(root);
        var empty = await scan.Match(root);
        Check(empty.Root is { Bytes: 0, FileCount: 0 }, "Leerer Ordner.");
        CheckSkipped(empty);
        var left = Directory.CreateDirectory(Path.Join(root, "links")).FullName;
        var right = Directory.CreateDirectory(Path.Join(root, "rechts")).FullName;
        var file = Path.Join(left, "alt.txt");
        File.WriteAllText(file, "1");
        var first = await scan.Match(root);
        File.AppendAllText(file, "234567");
        var second = await scan.Match(root);
        Check(first.Root.Bytes == 1 && first.Root.Folders.Single(f => f.Name == "links").Files[0].Bytes == 1,
            "Früherer Stand wurde verändert.");
        Check(ReferenceEquals(first.Root.Folders.Single(f => f.Name == "rechts"),
            second.Root.Folders.Single(f => f.Name == "rechts")), "Unbeteiligter Ordner wurde neu gescannt.");
        var renamed = Path.Join(right, "neu.txt");
        File.Move(file, renamed);
        await scan.Match(root);
        File.Delete(renamed);
        await scan.Match(root);
        File.WriteAllText(renamed, "neu");
        await scan.Match(root);
        Directory.Move(right, Path.Join(left, "verschoben"));
        await scan.Match(root);
        Directory.Delete(left, true);
        Directory.CreateDirectory(left);
        File.WriteAllText(Path.Join(left, "ersetzt"), "inhalt");
        await scan.Match(root);
        var other = Path.Join(Path.GetDirectoryName(root), "außerhalb");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Join(other, "anderer Inhalt"), "neuer Ordner");
        Directory.Move(left, other + "-alt");
        Directory.Move(other, left);
        await scan.Match(root);
        var placeholder = Path.Join(left, "anderer Inhalt");
        File.SetAttributes(placeholder, FileAttributes.Offline);
        var skipped = await scan.Until(s => s.Root is { FileCount: 0, Skipped: 1 });
        CheckSkipped(skipped, new SkippedRow(left, SkipReason.Offline, 1));
        File.SetAttributes(placeholder, FileAttributes.Normal);
        CheckSkipped(await scan.Match(root));
        CheckSkipped(skipped, new SkippedRow(left, SkipReason.Offline, 1));
        Directory.Delete(root, true);
        await scan.Until(s => !s.Watching && !s.Scanning && s.Error != null && s.Root.FileCount == 0);
        Console.WriteLine("Erstellen, Vergrößern, Verschieben, Löschen, Ersetzen und Entfernen der Wurzel geprüft.");
    }

    static async Task RefreshBranch(string root)
    {
        var parent = Directory.CreateDirectory(Path.Join(root, "A")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(parent, "Zweig")).FullName;
        var empty = Directory.CreateDirectory(Path.Join(parent, "Zweig2")).FullName;
        var outside = Directory.CreateDirectory(Path.Join(root, "B", "Zweig")).FullName;
        var deep = scope;
        for (int i = 0; i < 32; i++) deep = Directory.CreateDirectory(Path.Join(deep, "Größe")).FullName;
        var file = Path.Join(deep, "Wert");
        File.WriteAllText(file, "alt");
        File.WriteAllText(Path.Join(outside, "unabhängig"), "12");
        File.WriteAllText(Path.Join(parent, "direkt"), "1");
        await using var scan = new Scan(root);
        var original = await scan.Match(root);

        static Folder Child(Folder folder, string name) => folder.Folders.Single(f => f.Name == name);
        var first = await scan.Refresh(scope, RefreshStatus.Complete);
        var a = Child(first.Root, "A");
        var old = Child(original.Root, "A");
        Check(ReferenceEquals(Child(original.Root, "B"), Child(first.Root, "B"))
            && ReferenceEquals(Child(old, "Zweig2"), Child(a, "Zweig2"))
            && ReferenceEquals(old.Files, a.Files), "Benachbarten Ordner oder Elternverzeichnis erneut gelesen.");
        var before = Child(old, "Zweig");
        var after = Child(a, "Zweig");
        for (int i = 0; i < 32; i++)
        {
            before = before.Folders.Single();
            after = after.Folders.Single();
            Check(!ReferenceEquals(before, after), "Unterordner blieb ungeprüft.");
        }

        await scan.Refresh(empty, RefreshStatus.Complete);
        await scan.Refresh(Path.Join(scope, "..", "Zweig2"), RefreshStatus.Missing);
        await scan.Refresh(root + "2", RefreshStatus.Missing);
        await scan.Refresh(file, RefreshStatus.Missing);
        var partial = await scan.Refresh(scope, RefreshStatus.Partial, () => File.SetAttributes(file, FileAttributes.Offline));
        Check(partial.Root is { Bytes: 3, FileCount: 2, Skipped: 1 }
            && Child(partial.Root, "A") is { Bytes: 1, FileCount: 1, Skipped: 1 }
            && Child(Child(partial.Root, "A"), "Zweig") is { Bytes: 0, FileCount: 0, Skipped: 1 },
            "Ausgelassene Einträge oder Summen im Elternordner falsch.");
        File.SetAttributes(file, FileAttributes.Normal);
        var live = await scan.Match(root);
        CheckSkipped(live);
        CheckSkipped(partial, new SkippedRow(deep, SkipReason.Offline, 1));
        Check(live.Refresh == partial.Refresh && original.Root.Bytes == 6 && before.Files.Single().Bytes == 3,
            "Abschlussmeldung verloren oder alte Ansicht verändert.");

        // FILE_LIST_DIRECTORY, FILE_FLAG_BACKUP_SEMANTICS. Nur den eigenen Testordner sperren.
        using (var locked = CreateFileW(scope, 1, FileShare.None, 0, FileMode.Open, 0x02000000, 0))
        {
            Check(!locked.IsInvalid, "Testordner ließ sich nicht sperren.");
            var denied = await scan.Refresh(scope, RefreshStatus.Unavailable);
            CheckSkipped(denied, new SkippedRow(scope, SkipReason.Other, 1));
            Check(denied.Root is { Bytes: 3, FileCount: 2, Skipped: 1 }, "Gesperrten Ordner vollständig gemeldet.");
        }
        var unlocked = await scan.Refresh(scope, RefreshStatus.Complete);
        Check(Matches(unlocked.Root, new(root)), "Freigegebener Ordner fehlt.");

        var moved = Path.Join(parent, "Verschoben");
        var renamed = await scan.Refresh(scope, RefreshStatus.Missing, () => Directory.Move(scope, moved));
        if (!Matches(renamed.Root, new(root))) renamed = await scan.Match(root);
        Check(Child(Child(renamed.Root, "A"), "Verschoben").Bytes == 3, "Umbenennung verloren.");
        var replacement = await scan.Refresh(moved, RefreshStatus.Complete, () =>
        {
            Directory.Delete(moved, true);
            Directory.CreateDirectory(moved);
            File.WriteAllText(Path.Join(moved, "ersetzt"), "jetzt");
        });
        Check(Matches(replacement.Root, new(root)) && replacement.Root.Bytes == 8, "Ersatzordner fehlt.");
        var removed = await scan.Refresh(moved, RefreshStatus.Missing, () => Directory.Delete(moved, true));
        Check(Matches(removed.Root, new(root)), "Entfernter Zweig wird weiter angezeigt.");
        var replaced = await scan.Refresh(empty, RefreshStatus.Unavailable, () =>
        {
            Directory.Delete(empty);
            File.WriteAllText(empty, "Datei");
        });
        Check(Matches(replaced.Root, new(root)), "Datei statt Ordner nicht erkannt.");

        var branch = Directory.CreateDirectory(Path.Join(root, "Link", "Unterordner")).FullName;
        var external = Directory.CreateDirectory(Path.Join(Path.GetDirectoryName(root), "Extern", "Unterordner")).FullName;
        File.WriteAllText(Path.Join(external, "außerhalb"), "Geheim");
        await scan.Match(root);
        var link = Path.Join(root, "Link");
        try
        {
            var skipped = await scan.Refresh(branch, RefreshStatus.Unavailable, () =>
            {
                Directory.Delete(link, true);
                Junction(root, "Link", @"..\Extern");
            });
            Check(skipped.Root is { Bytes: 8, Skipped: 1 } && !skipped.Root.Folders.Any(f => f.Name == "Link"),
                "Verknüpfung im Elternpfad verfolgt.");
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
        }
        await scan.Match(root);
        var unavailable = await scan.Refresh(outside, RefreshStatus.Unavailable,
            () => File.SetAttributes(outside, FileAttributes.Offline));
        CheckSkipped(unavailable, new SkippedRow(Path.Join(root, "B"), SkipReason.Offline, 1));
        Check(unavailable.Root is { Bytes: 6, Skipped: 1 }, "Offline-Ordner weiter berücksichtigt.");
        File.SetAttributes(outside, FileAttributes.Normal);
        await scan.Match(root);
        var lost = await scan.Refresh(outside, RefreshStatus.Failed, () => Directory.Delete(root, true));
        CheckSkipped(lost, new SkippedRow(root, SkipReason.Missing, 1));
        Check(!lost.Watching && lost.Error != null && lost.Root.FileCount == 0, "Verlust der Wurzel nicht erkannt.");
        Console.WriteLine("Teilbaum, Nachbarordner, Summen, Sperre, Platzhalter, Ersatz, Umbenennung und Junction geprüft.");
    }

    static async Task ConcurrentChanges(string root, bool stress, bool burst)
    {
        var original = Directory.CreateDirectory(Path.Join(root, "Alt")).FullName;
        var destination = Directory.CreateDirectory(Path.Join(root, "Ziel")).FullName;
        var stable = Directory.CreateDirectory(Path.Join(root, "Bestand")).FullName;
        File.WriteAllText(Path.Join(original, "Test"), "Original");
        File.WriteAllText(Path.Join(root, "Ausgang"), "x");
        int count = stress ? 40000 : 1000;
        Parallel.For(0, count, new() { MaxDegreeOfParallelism = 4 }, i =>
            File.WriteAllText(Path.Join(stable, $"{i:D6}"), "x"));
        long startMemory = GC.GetTotalMemory(true);
        var timer = Stopwatch.StartNew();
        var first = -1L;
        var partials = 0;
        Folder? beforeOverflow = null;
        Folder? changedSubtree = null;
        long firstComplete = 0;
        await using var scan = new Scan(root, s =>
        {
            if (s.Scanning)
            {
                if (++partials != 1) return;
                first = timer.ElapsedMilliseconds;
                Directory.Move(original, Path.Join(destination, "Neu"));
                File.AppendAllText(Path.Join(root, "Ausgang"), "jetzt");
                return;
            }
            if (beforeOverflow != null) return;
            beforeOverflow = s.Root.Folders.Single(f => f.Name == "Bestand");
            firstComplete = timer.ElapsedMilliseconds;
            changedSubtree = s.Root.Folders.Single(f => f.Name == "Ziel").Folders.Single();
            if (stress || burst)
            {
                // Meldungen stauen, während der Konsument den ersten Stand verarbeitet.
                var old = Path.Join(destination, "A");
                File.WriteAllText(old, "x");
                for (int i = 0; i < (stress ? 33000 : 1100); i++)
                {
                    var current = Path.Join(destination, $"A{i}");
                    File.Move(old, current);
                    old = current;
                }
            }
        });
        var complete = await scan.Match(root);
        long elapsed = timer.ElapsedMilliseconds;
        long memory = GC.GetTotalMemory(true) - startMemory;
        Check(first >= 0 && complete.Root.FileCount >= count + 2 && !Directory.Exists(original), "Änderung beim Scan verpasst.");
        if (stress || burst)
        {
            Check(!ReferenceEquals(changedSubtree, complete.Root.Folders.Single(f => f.Name == "Ziel").Folders.Single()),
                "Betroffener Teilbaum wurde nach dem Überlauf nicht neu eingelesen.");
            Check(partials > 1 || ReferenceEquals(beforeOverflow, complete.Root.Folders.Single(f => f.Name == "Bestand")),
                "Unbeteiligter Teilbaum wurde nach lokalem Überlauf neu eingelesen.");
        }
        Parallel.For(0, 512, new() { MaxDegreeOfParallelism = 4 }, i =>
        {
            var path = Path.Join(destination, $"Masse{i}");
            File.WriteAllText(path, "xxx");
            if (i % 3 == 0) File.Delete(path);
        });
        await scan.Match(root);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<TimeSpan> Edit()
        {
            await started.Task;
            File.AppendAllText(Path.Join(stable, "000000"), "dazu");
            File.WriteAllText(Path.Join(destination, "außen"), "neu");
            return timer.Elapsed;
        }
        var edits = Edit();
        var refreshed = await scan.Refresh(stable, RefreshStatus.Complete, () =>
        {
            timer.Restart();
            started.SetResult();
        });
        var duration = timer.Elapsed;
        var written = await edits;
        if (!Matches(refreshed.Root, new(root))) refreshed = await scan.Match(root);
        await using (var fresh = new Scan(root))
        {
            var control = await fresh.Match(root);
            Check(refreshed.Root.Bytes == control.Root.Bytes && refreshed.Root.FileCount == control.Root.FileCount
                && refreshed.Root.Skipped == control.Root.Skipped, "Teilbaum weicht vom neuen Gesamtscan ab.");
        }
        Console.WriteLine($"Aktualisierung von {count} Dateien in {duration.TotalMilliseconds:F1} ms, Änderungen innen und außen nach {written.TotalMilliseconds:F1} ms geschrieben.");
        if (stress)
        {
            // Über 32.768 unterschiedliche Elternpfade ohne 32.768 Verzeichnisse anzulegen.
            var overflow = await scan.Refresh(stable, RefreshStatus.Failed, () =>
            {
                var old = Directory.CreateDirectory(Path.Join(destination, "Start")).FullName;
                File.WriteAllText(Path.Join(old, "0"), "x");
                for (int i = 0; i < 33000; i++)
                {
                    var current = Path.Join(destination, $"R{i}");
                    Directory.Move(old, current);
                    File.Move(Path.Join(current, (i % 2).ToString()), Path.Join(current, ((i + 1) % 2).ToString()));
                    old = current;
                }
            });
            Check(overflow.Watching && Matches(overflow.Root, new(root)), "Überlauf nicht vollständig abgeglichen.");
            await scan.Refresh(stable, RefreshStatus.Complete);
            Console.WriteLine("Überlauf während der Anforderung und anschließende Wiederholung geprüft.");
        }
        Console.WriteLine($"Scan mit Änderungen, {count} Dateien, erster Teilstand {first} ms, erster Abschluss {firstComplete} ms, Abgleich inkl. Gegenprobe {elapsed} ms, verwalteter Speicher Δ {memory:N0} B, {partials} Teilstände.");
    }

    static async Task BetweenLevels(string root)
    {
        var old = Directory.CreateDirectory(Path.Join(root, "Alt")).FullName;
        var pending = Directory.CreateDirectory(Path.Join(root, "Noch nicht gelesen")).FullName;
        var deleted = Path.Join(root, "entfernt");
        File.WriteAllText(deleted, "alt");
        File.WriteAllText(Path.Join(old, "vorher"), "alt");
        Snapshot? first = null;
        await using var scan = new Scan(root, s =>
        {
            if (first != null || !s.Scanning) return;
            first = s;
            File.Delete(deleted);
            Directory.Move(old, Path.Join(pending, "verschoben"));
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Join(old, "nachher"), "jetzt");
            // Den nächsten Abgleich vor Beginn der zweiten Ebene auslösen.
            Thread.Sleep(900);
        });
        var complete = await scan.Until(s => !s.Scanning);
        Check(first?.Root.Files.Single().Name == "entfernt", "Alter Stand beim Nachziehen verändert.");
        Check(complete.Watching && complete.Root.FileCount == 2 && Matches(complete.Root, new(root)),
            "Änderung zwischen Ebenen im ersten vollständigen Stand nicht berücksichtigt.");
        Console.WriteLine("Löschen, Verschieben und gleichnamiger Ersatz zwischen Scanebenen geprüft.");
    }

    static async Task Cancellation(string root)
    {
        using var stop = new CancellationTokenSource();
        var count = 0;
        for (int i = 0; i < 100; i++)
            Directory.CreateDirectory(Path.Join(root, i.ToString()));
        for (int i = 0; i < 2; i++)
        {
            try
            {
                await Scanner.RunAsync(root, _ => { count++; stop.Cancel(); }, stop.Token, fastNtfs: _fastNtfs).WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Abbruch nicht erkannt.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Check(count == 1, "Weiterer Stand nach Abbruch.");
        using var branchStop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task CancelBranch()
        {
            await started.Task;
            branchStop.Cancel();
        }

        // Der mehrstufige Zweig hält den Scan bis zum nebenläufigen Abbruch beschäftigt.
        var deep = Path.Join(root, "0");
        for (int i = 0; i < 48; i++) deep = Directory.CreateDirectory(Path.Join(deep, "tief")).FullName;
        var cancelling = CancelBranch();
        try
        {
            await Scanner.RunAsync(root, s => Check(s.Refresh == null, "Abgebrochenen Zweig fertig gemeldet."),
                branchStop.Token, () =>
                {
                    started.SetResult();
                    return new(1, Path.Join(root, "0"));
                }, _fastNtfs).WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("Abbruch beim Aktualisieren nicht erkannt.");
        }
        catch (OperationCanceledException) when (branchStop.IsCancellationRequested) { }
        await cancelling;
        await using var retry = new Scan(root);
        await retry.Match(root);
        Console.WriteLine("Abbruch vor und während des Scans und Neustart geprüft.");
    }

    static bool Matches(Folder folder, DirectoryInfo directory)
    {
        var files = directory.GetFiles().Select(f => new DiskFile(f.Name, f.Length)).OrderBy(f => f.Name);
        var dirs = directory.GetDirectories().OrderBy(d => d.Name);
        return folder.Skipped == 0 && folder.Bytes == folder.Folders.Sum(f => f.Bytes) + folder.Files.Sum(f => f.Bytes)
            && folder.FileCount == folder.Folders.Sum(f => f.FileCount) + folder.Files.Length
            && files.SequenceEqual(folder.Files.OrderBy(f => f.Name))
            && dirs.Select(d => d.Name).SequenceEqual(folder.Folders.Select(f => f.Name).Order())
            && folder.Folders.All(f => Matches(f, new DirectoryInfo(Path.Join(directory.FullName, f.Name))));
    }

    sealed class Scan : IAsyncDisposable
    {
        readonly CancellationTokenSource _stop = new();
        readonly Channel<Snapshot> _snapshots = Channel.CreateUnbounded<Snapshot>();
        readonly Task _task;
        int _publishing;
        long _id;
        Func<RefreshRequest>? _next;

        public Scan(string path, Action<Snapshot>? onSnapshot = null, bool? fastNtfs = null, string? profile = null)
        {
            _task = Task.Run(() => Scanner.RunAsync(path, s =>
            {
                Check(Interlocked.Exchange(ref _publishing, 1) == 0, "Gleichzeitige Meldungen.");
                onSnapshot?.Invoke(s);
                _snapshots.Writer.TryWrite(s);
                Interlocked.Exchange(ref _publishing, 0);
            }, _stop.Token, () => Interlocked.Exchange(ref _next, null)?.Invoke(), fastNtfs ?? _fastNtfs, profile));
        }

        public async Task<Snapshot> Refresh(string scope, RefreshStatus status, Action? start = null)
        {
            var request = new RefreshRequest(++_id, scope);
            Interlocked.Exchange(ref _next, () =>
            {
                start?.Invoke();
                return request;
            });
            var result = await Until(s => s.Refresh?.Id == request.Id);
            Check(!result.Scanning && (status == RefreshStatus.Failed || result.Watching && result.Error == null)
                && result.Refresh!.Status == status,
                $"Aktualisierung {request.Id}: {status} erwartet, erhalten {result}.");
            return result;
        }

        public Task<Snapshot> Match(string root) =>
            Until(s => !s.Scanning && s.Watching && s.Error == null && Matches(s.Root, new(root)));

        public async Task<Snapshot> Until(Func<Snapshot, bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            Snapshot? last = null;
            try
            {
                do { last = await _snapshots.Reader.ReadAsync(timeout.Token); }
                while (!predicate(last));
                return last;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Erwarteter Zustand fehlt. Letzter Stand {last}.");
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { await _task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            _stop.Dispose();
        }
    }
}
