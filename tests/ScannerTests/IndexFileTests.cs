using System.Buffers.Binary;
using System.Security.Cryptography;
using Platzblick.Core;

static class IndexFileTests
{
    internal static void Run()
    {
        string directory = Directory.CreateTempSubdirectory("Platzblick Index ").FullName;
        try
        {
            string file = Path.Join(directory, "lokal", "Stand.index");
            var header = new IndexHeader(directory, 17, 23, 43, 61, "S-1-5-21-19", false);
            long big = DiskFile.SizeMask + 1;
            IndexEntry[] entries =
            [
                new("", 23, 2, [new("Größe 🚲.dat", big), new(new('ü', 255), 0)], [0, 1, 0, 0, 0], false, [99, -77]),
                new("Gleicher Name", 89, 1, [], null, false, []),
                new("Gesperrt", 0, 0, [], [0, 0, 1, 0, 0], true, []),
                new("gleicher Name", 97, 0, [new("Größe 🚲.dat", 42)], null, false, [99])
            ];

            Check(!IndexFile.Load(file, _ => true, _ => throw new InvalidOperationException(), default), "Fehlende Datei geladen.");
            Check(IndexFile.Save(file, header, entries, default), "Index nicht geschrieben.");
            var loaded = Read(file, header);
            Check(loaded.Count == entries.Length && loaded.Zip(entries).All(pair => Equivalent(pair.First, pair.Second)),
                "Indexinhalt im Rundlauf verändert.");
            Check(!IndexFile.Load(file, value => value == (header with { Elevated = true }),
                _ => throw new InvalidOperationException(), default), "Falscher Anmeldekontext akzeptiert.");
            byte[] valid = File.ReadAllBytes(file);
            Check(IndexFile.Fits(header, loaded, default, valid.Length), "Exakt passender Index abgelehnt.");
            Check(!IndexFile.Fits(header, entries, default, valid.Length - 1), "Zu großer Index angenommen.");
            using var stop = new CancellationTokenSource();
            IEnumerable<IndexEntry> Interrupted()
            {
                yield return entries[0];
                stop.Cancel();
                yield return entries[1];
            }
            try
            {
                IndexFile.Fits(header, Interrupted(), stop.Token);
                throw new InvalidOperationException("Abbruch der Größenprüfung ignoriert.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

            Check(!IndexFile.Save(file, header, [], default), "Leerer Baum gespeichert.");
            Check(!IndexFile.Save(file, header, entries[..^1], default), "Unvollständiger Baum gespeichert.");
            Check(!IndexFile.Save(file, header, [.. entries, entries[^1]], default), "Überzähliger Knoten gespeichert.");
            Check(!IndexFile.Save(file, header, [entries[0] with { Name = ".." }], default), "Ungültige Wurzel geschrieben.");
            Check(!IndexFile.Save(file, header, [entries[0] with { FileIds = [] }], default), "Fehlende Dateikennungen erlaubt.");
            Check(!IndexFile.Save(file, header, [entries[0] with { Id = 13 }], default), "Abweichende Wurzelkennung erlaubt.");
            Check(valid.AsSpan().SequenceEqual(File.ReadAllBytes(file)), "Fehler hat die gültige Datei ersetzt.");

            Cancellation(file, header, entries, valid);
            Corruption(file, header, valid);
            ParallelWrites(file, header, entries);
            ReparsePoints(directory, file, header, entries);
            Check(!Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.tmp").Any(), "Temporäre Indexdatei geblieben.");
        }
        finally { Directory.Delete(directory, recursive: true); }
        Console.WriteLine("Indexdateiprüfungen erfolgreich.");
    }

    private static void Cancellation(string file, IndexHeader header, IndexEntry[] entries, byte[] valid)
    {
        using var saving = new CancellationTokenSource();
        try
        {
            IndexFile.Save(file, header, InterruptedEntries(), saving.Token);
            throw new InvalidOperationException("Speicherabbruch fehlte.");
        }
        catch (OperationCanceledException) when (saving.IsCancellationRequested) { }
        Check(valid.AsSpan().SequenceEqual(File.ReadAllBytes(file)), "Abbruch hat die gültige Datei ersetzt.");

        using var loading = new CancellationTokenSource();
        int callbacks = 0;
        try
        {
            IndexFile.Load(file, _ => true, _ => { callbacks++; loading.Cancel(); }, loading.Token);
            throw new InvalidOperationException("Leseabbruch fehlte.");
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        Check(callbacks == 1, "Nach Abbruch weitere Einträge gemeldet.");

        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(!IndexFile.Load(file, _ => true, _ => throw new InvalidOperationException(), default), "Gesperrte Datei gelesen.");
            Check(!IndexFile.Save(file, header, entries, default), "Gesperrte Datei ersetzt.");
        }
        Check(valid.AsSpan().SequenceEqual(File.ReadAllBytes(file)), "Dateisperre hat den vorigen Index verändert.");

        IEnumerable<IndexEntry> InterruptedEntries()
        {
            yield return entries[0];
            saving.Cancel();
            yield return entries[1];
        }
    }

    private static void Corruption(string file, IndexHeader header, byte[] valid)
    {
        int start = 8 + 2 + header.Path.Length * 2 + 32 + 2 + header.User.Length * 2 + 1;
        VerifyRejected([], "Leere Datei geladen.");
        VerifyRejected(valid[..^1], "Abgeschnittene Datei geladen.");
        var damaged = valid.ToArray();
        damaged[start + 3] ^= 0x20;
        VerifyRejected(damaged, "Veränderte Datei mit alter Prüfsumme geladen.");
        VerifySignedRejection(4, 2, "Fremde Version geladen.");
        VerifySignedRejection(start + 14, int.MaxValue, "Unmögliche Dateizahl geladen.");
        VerifySignedRejection(start + 10, int.MaxValue, "Unmögliche Ordnerzahl geladen.");
        VerifySignedRejection(start + 19, -1, "Negative Auslassungen geladen.");
        VerifySignedRejection(start + 19 + 5 * sizeof(int) + 2 * sizeof(long) + sizeof(ushort), '\\',
            "Pfadtrennzeichen als Dateiname geladen.");
        using (var sparse = File.Open(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Check(Program.DeviceIoControl(sparse.SafeFileHandle, 0x900c4, 0, 0, 0, 0, out _, 0), "Sparse-Datei nicht verfügbar.");
            sparse.SetLength(1024L * 1024 * 1024 + 1);
        }
        Check(!IndexFile.Load(file, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), default),
            "Index oberhalb der Dateigrößengrenze geöffnet.");
        File.WriteAllBytes(file, valid);
        Check(Read(file, header).Count == 4, "Gültige Datei nach Fehlschlägen nicht geladen.");

        void VerifyRejected(byte[] data, string message)
        {
            File.WriteAllBytes(file, data);
            Check(!IndexFile.Load(file, _ => true, _ => throw new InvalidOperationException(message), default), message);
        }

        void VerifySignedRejection(int offset, int replacement, string message)
        {
            byte[] data = valid.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), replacement);
            SHA256.HashData(data.AsSpan(0, data.Length - 32), data.AsSpan(data.Length - 32));
            VerifyRejected(data, message);
        }
    }

    private static void ParallelWrites(string file, IndexHeader header, IndexEntry[] entries)
    {
        using var ready = new Barrier(2);
        var first = Task.Run(() => IndexFile.Save(file, header with { NextUsn = 101 }, Synchronized(), default));
        var second = Task.Run(() => IndexFile.Save(file, header with { NextUsn = 202 }, Synchronized(), default));
        Task.WaitAll(first, second);
        Check(first.Result && second.Result, "Parallele Stände konnten nicht atomar geschrieben werden.");
        var received = new List<IndexEntry>();
        Check(IndexFile.Load(file, value => value.NextUsn is 101 or 202, received.Add, default) &&
            received.Count == entries.Length && received.Zip(entries).All(pair => Equivalent(pair.First, pair.Second)),
            "Parallele Schreibvorgänge hinterließen einen unvollständigen Index.");

        IEnumerable<IndexEntry> Synchronized()
        {
            Check(ready.SignalAndWait(TimeSpan.FromSeconds(10)), "Paralleler Schreibvorgang nicht erreicht.");
            foreach (var entry in entries) yield return entry;
        }
    }

    private static void ReparsePoints(string directory, string file, IndexHeader header, IndexEntry[] entries)
    {
        string alias = Path.Join(directory, "Verweis");
        Program.Junction(directory, "Verweis", "lokal");
        string redirected = Path.Join(alias, Path.GetFileName(file));
        Check(!IndexFile.Save(redirected, header, entries, default), "Index über eine Ordnerumleitung geschrieben.");
        Check(!IndexFile.Load(redirected, _ => true, _ => throw new InvalidOperationException(), default),
            "Index über eine Ordnerumleitung geladen.");
        alias = Path.Join(directory, "Verweis.index");
        try { File.CreateSymbolicLink(alias, file); }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == 1314) { return; }
        Check(!IndexFile.Save(alias, header, entries, default), "Index über eine Dateiumleitung geschrieben.");
        Check(!IndexFile.Load(alias, _ => true, _ => throw new InvalidOperationException(), default),
            "Index über eine Dateiumleitung geladen.");
    }

    private static List<IndexEntry> Read(string file, IndexHeader header)
    {
        var received = new List<IndexEntry>();
        Check(IndexFile.Load(file, value => value == header, received.Add, default), "Index nicht geladen.");
        return received;
    }

    private static bool Equivalent(IndexEntry current, IndexEntry expected) => current.Name == expected.Name &&
        current.Id == expected.Id && current.Children == expected.Children && current.ReadError == expected.ReadError &&
        current.Files.SequenceEqual(expected.Files) && current.FileIds.SequenceEqual(expected.FileIds) &&
        (current.DirectSkipped == null) == (expected.DirectSkipped == null) &&
        (current.DirectSkipped ?? []).SequenceEqual(expected.DirectSkipped ?? []);

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
