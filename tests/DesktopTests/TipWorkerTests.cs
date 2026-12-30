using System.IO;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task TipWorkerTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, nameof(TipWorkerTests))).FullName;
        var a = new string('a', 92);
        var folder = Directory.CreateDirectory(Path.Join(root, a, a, a)).FullName;
        var file = Path.Join(folder, "Probe mit Umlaut ä.txt");
        var missing = Path.Join(root, "Fehlt");
        File.WriteAllText(file, "Test");
        var written = new DateTime(2024, 10, 27, 0, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, written);
        File.SetLastAccessTimeUtc(file, written.AddHours(1));
        Directory.SetLastWriteTimeUtc(folder, written.AddDays(-1));

        // Ohne Antwort darf der Aufrufer weder warten bleiben noch einen Vorgänger sehen.
        using var silent = new ScanSession();
        var timeout = silent.ReadTimesAsync(file);
        using var session = new ScanSession();
        Frame? latest = null;
        int frames = 0;
        string? failure = null;
        var worker = Task.Run(() => session.Run(f =>
        {
            Interlocked.Increment(ref frames);
            Volatile.Write(ref latest, f);
        }, error => Volatile.Write(ref failure, error), _ => false));

        try
        {
            Request view = new(1, root, [], "", Order.Name, false, false);
            session.Send(view);
            await Until(() => Volatile.Read(ref latest) is { State: { Scanning: false, Watching: true } }, "Zeitabfrage nach Scan");
            var count = Volatile.Read(ref frames);
            var times = await session.ReadTimesAsync(file);
            Check(file.Length > 260 && times is { CreatedUtc.Kind: DateTimeKind.Utc, ModifiedUtc.Kind: DateTimeKind.Utc,
                    AccessedUtc.Kind: DateTimeKind.Utc } &&
                times.CreatedUtc == File.GetCreationTimeUtc(file) && times.ModifiedUtc == written &&
                times.AccessedUtc == File.GetLastAccessTimeUtc(file), "Langer Dateipfad und drei UTC-Zeitangaben");
            var directory = await session.ReadTimesAsync(folder);
            Check(directory?.ModifiedUtc == written.AddDays(-1) && directory.CreatedUtc == Directory.GetCreationTimeUtc(folder),
                "Ordnerzeiten statt Zeiten einer enthaltenen Datei");
            Check(await session.ReadTimesAsync(missing) == null && await session.ReadTimesAsync("") == null &&
                await session.ReadTimesAsync("\0" + folder) == null, "Fehlender Eintrag und virtuelle Gruppen");
            Check(Volatile.Read(ref frames) == count, "Keine neue Ansicht durch Zeitabfragen");

            var lookups = new List<Task<EntryTimes?>>();
            for (int i = 0; i < 150; i++)
            {
                session.Send(view with { Revision = i + 2, Search = i % 2 == 0 ? "Test" : "Probe" });
                lookups.Add(session.ReadTimesAsync(i % 2 == 0 ? file : folder));
            }
            session.Send(view with { Revision = 152, Search = "Probe", Stop = true });
            var last = await session.ReadTimesAsync(file);
            var results = await Task.WhenAll(lookups).WaitAsync(Limit);
            Check(last?.ModifiedUtc == written && results.Select((t, i) =>
                t == null || t.ModifiedUtc == (i % 2 == 0 ? written : written.AddDays(-1))).All(ok => ok),
                "Schnelle Wechsel liefern ausschließlich passende Zeiten");
            await Until(() => Volatile.Read(ref latest) is { Revision: 152, Table.Rows: [{ FullPath: var found }] } && found == file,
                "Suchergebnis bei gleichzeitigem Stopp und Zeitabfragen");

            File.SetLastWriteTimeUtc(file, written.AddDays(1));
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var locked = await session.ReadTimesAsync(file);
                Check(locked == null || locked.ModifiedUtc == written.AddDays(1), "Keine alten Zeiten bei Dateisperre");
            }
            Check((await session.ReadTimesAsync(file))?.ModifiedUtc == written.AddDays(1), "Zeit erneut abfragen");
            File.Delete(file);
            Check(await session.ReadTimesAsync(file) == null, "Entfernter Eintrag liefert keine alten Daten");
            Check(await timeout.WaitAsync(Limit) == null, "Zeitgrenze ohne Antwort");
            var old = silent.ReadTimesAsync(folder);
            var current = silent.ReadTimesAsync(root);
            silent.Dispose();
            Check(await old == null && await current == null && await silent.ReadTimesAsync(root) == null,
                "Sitzungswechsel beendet offene Abfragen");
        }
        finally
        {
            session.Dispose();
            await worker.WaitAsync(Limit);
        }
        Check(failure == null && await session.ReadTimesAsync(folder) == null, "Beendeter Scanprozess");
        Console.WriteLine("Datei- und Ordnerzeiten, 150 Zeilenwechsel, parallele Suche, Stopp, Dateisperre und fehlende Antworten geprüft.");
    }
}
