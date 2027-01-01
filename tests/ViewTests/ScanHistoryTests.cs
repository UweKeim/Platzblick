using System.Diagnostics;
using System.Text.Json.Nodes;
using Platzblick.Core;

static class ScanHistoryTests
{
    internal static void Run()
    {
        string work = Directory.CreateTempSubdirectory("Platzblick-Staende-").FullName;
        try
        {
            Csv(work);
            string root = Path.Join(work, "Ungespeichertes Original");
            string scope = Path.Join(root, "Prüfzweig");
            string directory = Path.Join(work, "Stände");
            var history = new ScanHistory(directory);
            Snapshot Sample(Folder[] children, DiskFile[] files, int skipped = 0) =>
                new(Folder(root, [Folder("Prüfzweig", children, files, skipped), Folder("Anders", [], [])], []), false, true);

            var before = Sample([Folder("Fotos", [], [new("Vertraulich.jpg", 7)]), Folder("Alt", [], [new("Alt", 3)])],
                [new("Nicht gespeichert.txt", 5)]);
            Require(history.List(default).Length == 0 && !Directory.Exists(directory), "Kein automatischer Speicherstand");
            foreach (var unavailable in new[] { before with { Scanning = true }, before with { Watching = false }, before with { Error = "ScanDenied" } })
                Require(history.Save(unavailable, scope, default).Status == HistorySaveStatus.Unavailable, "Keine Kopie von laufendem oder ausgefallenem Scan");
            Require(history.Save(before, Path.Join(root, "Nicht vorhanden"), default).Status == HistorySaveStatus.Unavailable &&
                !Directory.Exists(directory), "Ungültiger Zweig ohne Nebenwirkung");

            var original = Save(history, before, scope);
            history = new(directory);
            string FileName(Guid id) => Path.Join(directory, id.ToString("N") + ".scan");
            var path = FileName(original);
            var listed = history.List(default);
            Require(listed is [{ Id: var id, StorageBytes: > 0, Issue: HistoryIssue.None, Info: { Count: 3, Total: 15 } }] && id == original &&
                listed[0].StorageBytes == new FileInfo(path).Length, "Tatsächlicher Speicherbedarf und gespeicherter Stand");
            var saved = history.Open(original, default).Level;
            Require(saved != null && saved.Info is { Format: 1, Captured.Offset: { Ticks: 0 }, Rules: "skip-links-and-offline/1", Measure: "logical-bytes" } &&
                saved.Info.Target == root && saved.Info.Scope == scope && saved.Sizes["Fotos"] == 7 && saved.Sizes[""] == 5 &&
                !Directory.Exists(root) && !File.ReadAllText(path).Contains("Nicht gespeichert") && !File.ReadAllText(path).Contains("Vertraulich"),
                "Schreibgeschütztes Öffnen ohne Einzeldateinamen oder Zugriff auf Original");

            var after = Sample([Folder("Fotos", [], [new("Bild", 11)]), Folder("Neu", [], [new("Heute", 13)])], [new("Direkt", 2)]);
            var compare = new FolderComparison(history);
            var request = new CompareRequest(1, scope, SavedId: original);
            var page = compare.Build(after, request, default);
            Require(page.Issue == CompareIssue.None && page.Change == 11 && page.Started == saved!.Info.Captured &&
                page.Rows is [{ Name: "Neu", IsNew: true, Change: 13 }, { Name: "Fotos", Change: 4 },
                    { Change: -3 }, { Change: -3 }] && page.Rows.Single(row => row.Name == "Alt").IsRemoved,
                "Gespeicherter Abgleich nach Hinzufügen, Ändern und Entfernen");
            Require(compare.Build(after, request with { Descending = false }, default).Change == 11, "Sortierung erhält den Bezugsstand");
            Require(compare.Build(after with { Root = after.Root with { Name = root.ToUpperInvariant() } }, request, default).Issue ==
                CompareIssue.HistoryTarget && compare.Build(after, request with { Scope = Path.Join(root, "Anders") }, default).Issue == CompareIssue.HistoryTarget,
                "Falscher Zielpfad und falscher Zweig trotz guter Daten bleiben gesperrt");
            Require(compare.Build(after with { Scanning = true }, request, default).Issue == CompareIssue.Scanning &&
                compare.Build(after with { Watching = false }, request, default).Issue == CompareIssue.Offline &&
                compare.Build(after with { Root = Folder(root, [], []) }, request, default).Issue == CompareIssue.Missing,
                "Abgleich mit noch laufendem, angehaltenem oder verschwundenem Ziel gesperrt");

            var empty = Save(history, Sample([], []), scope);
            Require(history.Open(empty, default).Level is { Info.Total: 0, Sizes.Count: 0 } &&
                compare.Build(after, request with { SavedId = empty }, default).Change == 26, "Leerer Stand und Wechsel der gespeicherten Basis");
            var partial = Sample([Folder("Fotos", [], [], 1)], [new("Direkt", 2)]);
            var incomplete = Save(history, partial, scope);
            Require(history.Open(incomplete, default).Level is { Info.Total: null, Info.DirectComplete: true } &&
                compare.Build(after, request with { SavedId = incomplete }, default) is { Incomplete: true, Change: null } unknown &&
                unknown.Rows.Single(row => row.Name == "Fotos").Change == null && unknown.Rows.Single(row => row.Name == "Neu").Change == 13,
                "Unvollständige Zweige bleiben unbekannt, sicher bekannte Nachbarwerte bleiben vergleichbar");
            var directGap = Save(history, Sample([], [], 1), scope);
            Require(compare.Build(after, request with { SavedId = directGap }, default).Rows.All(row => !row.IsNew && row.Change == null),
                "Bei direkten Lücken keine neuen Einträge unterstellen");

            var damaged = File.ReadAllLines(path);
            void ModifyHeader(string key, JsonNode? value)
            {
                var header = JsonNode.Parse(damaged[0])!.AsObject();
                header[key] = value;
                File.WriteAllLines(path, [header.ToJsonString(), .. damaged.Skip(1)]);
            }
            foreach (var (key, value) in new (string, JsonNode?)[] { ("Rules", "v2"), ("Measure", "allocated"), ("Format", 2) })
            {
                ModifyHeader(key, value);
                Require(history.List(default).Single(item => item.Id == original).Issue == HistoryIssue.Incompatible &&
                    new FolderComparison(history).Build(after, request, default).Issue == CompareIssue.HistoryRules,
                    "Abweichende Regeln, Größenmaße und Dateiformate gesperrt");
            }
            ModifyHeader("Scope", root + "-fremd");
            Require(history.Open(original, default).Issue == HistoryIssue.Invalid, "Scope muss zum Ziel gehören");
            ModifyHeader("Total", 77);
            Require(history.Open(original, default).Issue == HistoryIssue.Invalid, "Unstimmige Summen werden erkannt");
            foreach (var invalid in new[]
            {
                new[] { damaged[0], damaged[1] }, [damaged[0], damaged[1], damaged[1], damaged[3]],
                [damaged[0], "{\"Name\":\"..\",\"Bytes\":7}", damaged[2], damaged[3]],
                [damaged[0], "{\"Name\":\"Fotos\",\"Bytes\":-7}", damaged[2], damaged[3]],
                [damaged[0], "{\"Name\":\"Fotos\"}", damaged[2], damaged[3]], [.. damaged, "{}"]
            })
            {
                File.WriteAllLines(path, invalid);
                Require(history.Open(original, default).Issue == HistoryIssue.Invalid &&
                    new FolderComparison(history).Build(after, request, default).Issue == CompareIssue.HistoryInvalid,
                    "Abgeschnittene, doppelte, ungültige oder überschüssige Zeilen sperren den Abgleich");
            }
            using (var stream = File.OpenWrite(path)) stream.SetLength(33 * 1024 * 1024);
            Require(history.Open(original, default).Issue == HistoryIssue.Invalid, "Dateigröße vor dem Lesen begrenzt");
            File.WriteAllLines(path, damaged);

            var wide = Sample(Enumerable.Range(0, 100_000).Select(i => Folder($"{i:D6}-{new string('x', 180)}", [], [])).ToArray(), []);
            var tooWide = Sample([.. wide.Root.Folders[0].Folders, Folder("Eins mehr", [], [])], []);
            Require(history.Save(tooWide, scope, default).Status == HistorySaveStatus.TooLarge, "Breitere Ebene gesperrt");
            using var cancel = new CancellationTokenSource();
            var writing = Task.Run(() => history.Save(wide, scope, cancel.Token));
            bool started = SpinWait.SpinUntil(() => Directory.EnumerateFiles(directory, "*.tmp").Any(), 5000);
            cancel.Cancel();
            Require(started && writing.GetAwaiter().GetResult().Status == HistorySaveStatus.Canceled &&
                !Directory.EnumerateFiles(directory, "*.tmp").Any() && history.List(default).Length == 4,
                "Abbruch nach Beginn verhindert einen sichtbaren Teilstand und entfernt die temporäre Datei");
            Require(history.Save(wide, scope, cancel.Token).Status == HistorySaveStatus.Canceled, "Vorab abgebrochener Auftrag");
            var wideId = Save(history, wide, scope);
            Require(history.Open(wideId, default).Level?.Sizes.Count == 100_000 &&
                compare.Build(wide, request with { SavedId = wideId, Offset = 99_999 }, default) is { Offset: 99_900, Rows.Length: 100 },
                "Wiederholter Auftrag und Seiten bei 100.000 Unterordnern");

            var saves = new[] { Task.Run(() => Save(history, before, scope)), Task.Run(() => Save(history, after, scope)) };
            Task.WaitAll(saves);
            Require(saves[0].Result != saves[1].Result && history.List(default).Length == 7 &&
                history.Open(saves[0].Result, default).Level?.Info.Total == 15 &&
                history.Open(saves[1].Result, default).Level?.Info.Total == 26, "Paralleles Speichern erhält unabhängige Stände");
            var other = Path.Join(work, "Fremddatei.txt");
            File.WriteAllText(other, "bleibt");
            Require(new ScanHistory(other).Save(before, scope, default).Status == HistorySaveStatus.Failed && File.ReadAllText(other) == "bleibt",
                "Speicherfehler verändert keine vorhandene Datei");
            using (var junction = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = { "/d", "/c", "mklink", "/J", "Umleitung", Path.GetFileName(directory) }
            })!)
            {
                junction.WaitForExit();
                Require(junction.ExitCode == 0, "Test-Junction angelegt");
            }
            var link = Path.Join(work, "Umleitung");
            var redirected = new ScanHistory(link);
            Require(redirected.Open(original, default).Issue == HistoryIssue.Invalid &&
                redirected.Save(before, scope, default).Status == HistorySaveStatus.Failed,
                "Umgeleitete Ablage kann weder gelesen noch beschrieben werden");
            try
            {
                redirected.Remove(original);
                throw new InvalidOperationException("Entfernen durch Junction angenommen");
            }
            catch (IOException) { Require(File.Exists(path), "Ziel der Umleitung bleibt intakt"); }
            Directory.Delete(link);
            history.Remove(original);
            history.Remove(original);
            Require(!File.Exists(path) && history.List(default).Length == 6 && history.Open(empty, default).Issue == HistoryIssue.None && File.Exists(other),
                "Gezieltes und wiederholtes Entfernen betrifft nur den ausgewählten Stand");
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    static void Csv(string work)
    {
        string root = Path.Join(work, "Privat");
        var leaf = Folder("D", [], [new("Geheim.txt", 5_000_000_000)], 2);
        var nested = Folder("=A;Å", [Folder("B", [Folder("C", [leaf], [])], [])], []);
        var state = new Snapshot(Folder(root, [nested, Folder("Z", [leaf], [])], []), false, true);
        string file = Path.Join(work, "Bericht.csv");
        foreach (bool relative in new[] { true, false })
        foreach (int depth in new[] { 1, 3, int.MaxValue })
        {
            var csv = new FolderCsv(depth, relative);
            Require(csv.Save(state, root, file, default).Status == HistorySaveStatus.Saved, "CSV schreiben");
            string prefix = relative ? "." : root;
            var rows = File.ReadAllLines(file);
            Require(rows.Length == (depth == 1 ? 4 : depth == 3 ? 7 : 8) &&
                rows[0] == "Path;Depth;Bytes;Files;Skipped" &&
                rows[1] == $"\"{prefix}\";0;10000000000;2;4" &&
                rows[2] == $"\"{prefix}\\=A;Å\";1;5000000000;1;2" &&
                rows[^1] == (depth == 1 ? $"\"{prefix}\\Z\";1;5000000000;1;2" : $"\"{prefix}\\Z\\D\";2;5000000000;1;2") &&
                !rows.Any(line => line.Contains("Geheim.txt") || relative && line.Contains(root)), "CSV-Tiefe, Namen und Summen");
            Require(csv.Save(state, root, file, default).Status == HistorySaveStatus.Failed &&
                File.ReadAllLines(file).SequenceEqual(rows), "Kein Überschreiben");
            File.Delete(file);
        }
        var export = new FolderCsv(1, true);
        Require(export.Save(state, Path.Join(root, "Gone"), file, default).Status == HistorySaveStatus.Unavailable,
            "Verschwundener Zweig erzeugt keine Datei");
        foreach (var unavailable in new Snapshot?[] { null, state with { Scanning = true }, state with { Watching = false }, state with { Error = "x" } })
            Require(export.Save(unavailable, root, file, default).Status == HistorySaveStatus.Unavailable, "Kein veralteter Stand");
        Require(export.Save(state, root, file + ".txt", default).Status == HistorySaveStatus.Failed &&
            export.Save(state, root, Path.Join(work, "missing", "out.csv"), default).Status == HistorySaveStatus.Failed &&
            export.Save(state, root, file, new(true)).Status == HistorySaveStatus.Canceled && !File.Exists(file), "Fehler und Abbruch");
        using var cancel = new CancellationTokenSource();
        var wide = new Snapshot(new Folder(root, Enumerable.Repeat(leaf, 500_000).ToArray(), [], 0, 0, 0), false, true);
        var writing = Task.Run(() => export.Save(wide, root, file, cancel.Token));
        Require(SpinWait.SpinUntil(() => Directory.EnumerateFiles(work, "*.tmp").Any() || writing.IsCompleted,
            TimeSpan.FromSeconds(10)), "CSV-Start");
        cancel.Cancel();
        Require(writing.GetAwaiter().GetResult().Status == HistorySaveStatus.Canceled &&
            !File.Exists(file) && !Directory.EnumerateFiles(work, "*.tmp").Any(), "Abbruch während des Schreibens");
        var empty = new Snapshot(Folder(root, [], []), false, true);
        var results = Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            export.Save(empty, root, file, default)))).GetAwaiter().GetResult();
        Require(results.Count(x => x.Status == HistorySaveStatus.Saved) == 1 &&
            File.ReadAllLines(file)[1] == "\".\";0;0;0;0" && !Directory.EnumerateFiles(work, "*.tmp").Any(), "Exklusives Ziel");
        File.Delete(file);
    }

    static Folder Folder(string name, Folder[] folders, DiskFile[] files, int skipped = 0) =>
        new(name, folders, files, folders.Sum(folder => folder.Bytes) + files.Sum(file => file.Bytes),
            folders.Sum(folder => folder.FileCount) + files.Length, skipped + folders.Sum(folder => folder.Skipped));

    static Guid Save(ScanHistory history, Snapshot state, string scope)
    {
        var result = history.Save(state, scope, default);
        Require(result.Status == HistorySaveStatus.Saved && result.Id != Guid.Empty, $"Speichern fehlgeschlagen ({result.Status})");
        return result.Id;
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
