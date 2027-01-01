using Platzblick.Core;

static class JournalTests
{
    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        Parser();
        var temp = Directory.CreateTempSubdirectory("Platzblick Journal ").FullName;
        try
        {
            var file = Path.Join(temp, "Änderung");
            Check(NtfsJournal.DirectoryId(file) == 0 && NtfsJournal.Open(file) == null, "Fehlendes Ziel akzeptiert.");
            File.WriteAllText(file, "1");
            Check(NtfsJournal.DirectoryId(file) == 0 && NtfsJournal.Open(file) == null, "Datei als Ordner akzeptiert.");
            using var before = NtfsJournal.Open(temp);
            if (before == null)
            {
                Console.WriteLine("Journal im Testordner nicht verfügbar. Nur Parser und ungültige Ziele geprüft.");
                return;
            }

            var folder = Directory.CreateDirectory(Path.Join(temp, "Übergang")).FullName;
            ulong id = NtfsJournal.DirectoryId(folder);
            Check(id != 0 && before.RootId == NtfsJournal.DirectoryId(temp) && before.RootId != id, "Ordner-ID falsch.");
            for (int i = 0; i < 550; i++) File.WriteAllText(Path.Join(folder, i.ToString()), "abc");
            var moved = Path.Join(temp, "Verschoben");
            File.Move(file, Path.Join(folder, "Neu"));
            Directory.Move(folder, moved);
            File.Delete(Path.Join(moved, "Neu"));
            using var after = NtfsJournal.Open(temp) ?? throw new InvalidOperationException("Journal nicht erneut lesbar.");
            var later = NtfsJournal.DirectoryId(Directory.CreateDirectory(Path.Join(temp, "Später")).FullName);
            Check(after.NextUsn > before.NextUsn && after.Volume == before.Volume && after.RootId == before.RootId
                && after.JournalId == before.JournalId && id == NtfsJournal.DirectoryId(moved), "Journalstand unplausibel.");

            static void Unexpected(ulong parent, ulong child, string name, bool replace)
                => throw new InvalidOperationException("Unerwartetes Journalereignis.");
            Check(!after.Replay(before.JournalId ^ 1, before.NextUsn, Unexpected, default)
                && !after.Replay(after.JournalId, -1, Unexpected, default)
                && !after.Replay(after.JournalId, after.NextUsn + 1, Unexpected, default)
                && after.Replay(after.JournalId, after.NextUsn, Unexpected, default), "Journalgrenzen falsch.");

            using var cancel = new CancellationTokenSource();
            try
            {
                after.Replay(before.JournalId, before.NextUsn, (_, _, _, _) => cancel.Cancel(), cancel.Token);
                throw new InvalidOperationException("Journalabbruch ignoriert.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }

            var children = new HashSet<ulong>();
            bool directory = false;
            Check(after.Replay(before.JournalId, before.NextUsn, (parent, child, _, replace) =>
            {
                if (parent == before.RootId && child == id && replace) directory = true;
                if (parent == id) children.Add(child);
                Check(child != later, "Spätere Änderung in früherem Stand.");
            }, default) && directory && children.Count == 551, "Unvollständige Wiedergabe über mehrere Blöcke.");
            Console.WriteLine("NTFS-Journal einschließlich Abbruch und Wiederholung geprüft.");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void Parser()
    {
        var block = new byte[8 + 64];
        BitConverter.TryWriteBytes(block, 200L);
        block[8] = 64;
        block[12] = 2;
        block[16] = 17;
        block[24] = 19;
        block[32] = 100;
        block[48] = 1;
        block[60] = (byte)FileAttributes.Directory;
        block[64] = 2;
        block[66] = 60;
        block[68] = (byte)'Ä';

        int calls = 0;
        bool replace = false;
        string? name = null;
        long Parse(byte[] data, int remaining = 1, long end = 200) =>
            NtfsJournal.Parse(data, 100, end, ref remaining, (parent, file, value, full) =>
            {
                Check(parent == 19 && file == 17, "Vertauschte Dateireferenzen.");
                calls++;
                replace = full;
                name = value;
            }, default);

        Check(Parse(block) == 200 && calls == 1 && !replace && name == "Ä", "Falscher V2-Eintrag.");
        Check(Parse(block, end: 100) == 200 && calls == 1, "Journalende ignoriert.");
        foreach (var (index, invalid) in new (int, byte)[] { (0, 100), (8, 0), (8, 63), (8, 72), (12, 3),
            (16, 0), (24, 0), (32, 99), (32, 200), (48, 0), (64, 1), (64, 6), (66, 58), (66, 61), (68, 0) })
        {
            var bad = block.ToArray();
            bad[index] = invalid;
            Check(Parse(bad) < 0 && calls == 1, $"Ungültiges Journalfeld bei {index} akzeptiert.");
        }
        Check(Parse(block[..7]) < 0 && Parse(block[..8]) < 0 && Parse(block[..67]) < 0
            && Parse(block, 0) < 0 && calls == 1, "Kurzer Block oder Überlauf akzeptiert.");
        block[64] = 0;
        foreach (var reason in new uint[] { 0x100, 0x200, 0x800, 0x1000, 0x2000, 0x8000, 0x10000, 0x100000 })
        {
            BitConverter.TryWriteBytes(block.AsSpan(48), reason);
            Check(Parse(block) == 200 && replace && name == "", "Verdeckte Strukturänderung übergangen.");
        }
    }
}
