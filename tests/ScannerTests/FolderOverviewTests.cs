using Platzblick.Core;

static partial class Program
{
    static async Task FolderOverviewTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Ordnerüberblick")).FullName;
        var profile = Path.Join(temp, "overview.settings");

        async Task<Snapshot> ReadOverview(string path)
        {
            Snapshot? result = null;
            await Scanner.RunFolderOverviewAsync(path, state =>
            {
                Check(!state.Watching && state.IndexState == null && !state.FastNtfs, "Überblick ohne Live-Abgleich und Index");
                Check(AllFolders(state.Root).All(folder => folder.Files.Length == 0), "Dateieintrag im Überblick");
                result = state;
            }, default, profile);
            Check(result is { Scanning: false }, "Überblick abgeschlossen");
            return result!;
        }

        async Task<Snapshot> ReadDetails(string path, Snapshot overview)
        {
            Snapshot? result = null;
            await Scanner.RunFolderDetailsAsync(path, state =>
            {
                Check(!state.Watching && state.IndexState == null && !state.FastNtfs, "Details ohne Live-Abgleich und Index");
                result = state;
            }, default, profile, root, overview.ExclusionRevision);
            Check(result is { Scanning: false }, "Details abgeschlossen");
            return result!;
        }

        static IEnumerable<Folder> AllFolders(Folder branch)
        {
            yield return branch;
            foreach (var child in branch.Folders)
                foreach (var folder in AllFolders(child))
                    yield return folder;
        }

        Check((await ReadOverview(root)).Root is { Bytes: 0, FileCount: 0, Skipped: 0 }, "Leerer Überblick");
        var left = Directory.CreateDirectory(Path.Join(root, "Pläne")).FullName;
        var right = Directory.CreateDirectory(Path.Join(root, "Archiv")).FullName;
        var first = Directory.CreateDirectory(Path.Join(left, "Kopie")).FullName;
        var second = Directory.CreateDirectory(Path.Join(right, "Kopie")).FullName;
        var excluded = Directory.CreateDirectory(Path.Join(left, "Auslassen")).FullName;
        var cache = Directory.CreateDirectory(Path.Join(second, "Cache1")).FullName;
        var offline = Path.Join(second, "offline");
        File.WriteAllBytes(offline, new byte[17]);
        File.SetAttributes(offline, FileAttributes.Offline);
        File.WriteAllBytes(Path.Join(root, "Datei.txt"), new byte[19]);
        File.WriteAllBytes(Path.Join(first, "Datei.txt"), new byte[23]);
        File.WriteAllBytes(Path.Join(second, "Datei.txt"), new byte[29]);
        File.WriteAllBytes(Path.Join(excluded, "Ausgeschlossen.txt"), new byte[31]);
        File.WriteAllBytes(Path.Join(cache, "Ausgeschlossen.txt"), new byte[37]);

        Check(ScanIndex.Enable(profile, root) && ScanIndex.Enable(profile, left), "Index für synthetische Ziele aktivieren");
        var index = Path.Join(ScanIndex.DirectoryFor(profile, root), "tree.bin");
        File.WriteAllBytes(index, [19, 79]);
        Snapshot? noIndex = null;
        await Scanner.RunIndexed(root, state => noIndex = state, default,
            () => throw new InvalidOperationException("Teilscan im Überblick"), false, profile,
            _ => throw new InvalidOperationException("Journal im Überblick geöffnet"), folderOverview: true);
        Check(noIndex is { Root.FileCount: 5, Root.Bytes: 139, Root.Skipped: 1, IndexState: null } &&
            File.ReadAllBytes(index).SequenceEqual(new byte[] { 19, 79 }), "Index wurde im Überblick unverändert gelassen");

        const string exclusions = @"\Pläne\Auslassen" + "\r\nCache*";
        Check(ScanExclusions.Save(profile, root, "", exclusions), "Ausschlüsse speichern");
        var overview = await ReadOverview(root + @"\.\");
        Check(overview is { Error: null, Root.Bytes: 71, Root.FileCount: 3, Root.Skipped: 3, ExclusionCount: 2 },
            "Summen für direkte Dateien und mehrere Zweige");
        var skipped = SkippedReport.Build(overview.Root, default);
        Check(skipped.Total == 3 && !skipped.Truncated && skipped.Rows.ToHashSet().SetEquals([
            new(left, SkipReason.Excluded, 1), new(second, SkipReason.Offline, 1), new(second, SkipReason.Excluded, 1)
        ]), "Auslassungsgründe im Überblick");
        await using (var normal = new Scan(root, fastNtfs: false, profile: profile))
        {
            var reference = await normal.Until(state => !state.Scanning && state.Watching);
            Check(AllFolders(overview.Root).OrderBy(f => (f.Name, f.Bytes)).Select(f => (f.Name, f.Bytes, f.FileCount, f.Skipped))
                .SequenceEqual(AllFolders(reference.Root).OrderBy(f => (f.Name, f.Bytes)).Select(f => (f.Name, f.Bytes, f.FileCount, f.Skipped))),
                "Ordnersummen wie im normalen Scan");
        }

        var matches = Views.Build(overview.Root, [], "Kopie", Order.Size, true, default, kind: SearchKind.Folders);
        Check(matches is { Matches: 2, Rows.Length: 2 } && matches.Rows.Select(row => row.FullPath).SequenceEqual([second, first]),
            "Gleichnamige Ordner und Größenreihenfolge");
        Check(Views.Build(overview.Root, [], "Datei", Order.Name, false, default).Matches == 0, "Dateien erscheinen nicht in der Suche");
        Check(ScanIndex.Enabled(profile, root) && ScanIndex.Enabled(profile, left), "Index-Voreinstellung bleibt erhalten");

        var details = await ReadDetails(left, overview);
        Check(details is { Error: null, Root.Bytes: 23, Root.FileCount: 1, Root.Skipped: 1, ExclusionCount: 2 } &&
            details.Root.Folders.Single().Files.Single() == new DiskFile("Datei.txt", 23), "Details erben genaue Ausschlüsse");
        var direct = await ReadDetails(root, overview);
        Check(direct is { Error: null, Root.Bytes: 19, Root.FileCount: 1, Root.Folders.Length: 0 } &&
            direct.Root.Files.Single() == new DiskFile("Datei.txt", 19), "Dateien direkt am Scanziel ohne Unterordner lesen");
        Check((await ReadDetails(cache, overview)).Error == "OverviewRulesChanged", "Ausgeschlossener Ordner gesperrt");
        Check((await ReadDetails(Path.Join(temp, "fremd"), overview)).Error == "ScanChoose", "Auftrag außerhalb des Überblicks gesperrt");

        var history = Path.Join(temp, "OverviewHistory");
        var csv = Path.Join(temp, "Overview.csv");
        foreach (var snapshot in new[] { overview, details, direct })
        {
            Check(new ScanHistory(history).Save(snapshot, snapshot.Root.Name, default).Status == HistorySaveStatus.Unavailable &&
                new FolderCsv(1, true).Save(snapshot, snapshot.Root.Name, csv, default).Status == HistorySaveStatus.Unavailable &&
                !Directory.Exists(history) && !File.Exists(csv), "Schreibbefehle für Momentaufnahmen abweisen");
        }

        Check(ScanExclusions.Save(profile, root, exclusions, "Cache*"), "Regelwechsel im separaten Profil");
        Check((await ReadDetails(left, overview)).Error == "OverviewRulesChanged", "Veralteten Regelstand abweisen");
        var updated = await ReadOverview(root);
        Check((await ReadDetails(left, updated)).Root.FileCount == 2, "Frisch geladene Regeln anwenden");
        var former = Path.Join(root, "Davor");
        Directory.Move(right, former);
        Check((await ReadDetails(second, updated)).Error == "PathMissing", "Verschwundener Detailpfad");
        Junction(root, "Archiv", "Davor");
        try { Check((await ReadDetails(second, updated)).Error == "ScanLink", "Ersetzten Vorfahren vor Zugriff abweisen"); }
        finally { Directory.Delete(right); }

        for (int i = 0; i < 2048; i++) File.WriteAllBytes(Path.Join(first, $"Probe {i:D4}.bin"), [1]);
        using var cancel = new CancellationTokenSource();
        bool partial = false;
        try
        {
            await Scanner.RunFolderOverviewAsync(root, state =>
            {
                Check(state.Scanning, "Kein Abschluss nach Abbruch");
                partial = true;
                cancel.Cancel();
            }, cancel.Token, profile);
            throw new InvalidOperationException("Abbruch im Überblick ignoriert.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        var repeated = await ReadOverview(root);
        var repeatedDetails = await ReadDetails(left, repeated);
        Check(partial && repeated.Root.FileCount == 2052 && repeated.Root.Bytes == 2150 &&
            repeatedDetails.Root.FileCount == 2050 && repeatedDetails.Root.Folders.Single(f => f.Name == "Kopie").Files.Length == 2049,
            "Nach Abbruch erneut lesen, Dateidetails nur im gewählten Teilbaum");
        Console.WriteLine("Ordnerüberblick, Dateidetails, Sperren, Ausschlüsse und Abbruch geprüft.");
    }
}
