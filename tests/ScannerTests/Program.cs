using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using Platzblick.Core;

static class Program
{
    static async Task Main(string[] args)
    {
        string temp = Directory.CreateTempSubdirectory("Platzblick Prüflauf ").FullName;
        try
        {
            await InvalidTargets(temp);
            await Contents(Directory.CreateDirectory(Path.Join(temp, "Inhalt")).FullName);
            await Changes(Directory.CreateDirectory(Path.Join(temp, "Live")).FullName);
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

    static async Task InvalidTargets(string root)
    {
        var file = Path.Join(root, "Datei");
        File.WriteAllText(file, "x");
        foreach (var target in new[] { file, "", Path.Join(root, "fehlt"), "ungültig\0" })
        {
            Snapshot? result = null;
            await Scanner.RunAsync(target, s => result = s, default).WaitAsync(TimeSpan.FromSeconds(5));
            Check(result is { Scanning: false, Watching: false, Error.Length: > 0, Root.Skipped: 1 }, "Fehler nicht gemeldet.");
        }
        Console.WriteLine("Ungültiges Ziel, Datei, fehlender Ordner geprüft.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint control, IntPtr input, uint inputSize,
        IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);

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
        var loop = Path.Join(root, "Schleife");
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /J Schleife .")
        {
            WorkingDirectory = root,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        })!;
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, "Test-Junction fehlgeschlagen.");
        try
        {
            await using var scan = new Scan(root + @"\.\");
            var snapshot = await scan.Until(s => !s.Scanning);
            Check(snapshot.Root.Name == root, "Zielpfad nicht normalisiert.");
            Check(snapshot.Root is { FileCount: 3, Bytes: size + 3, Skipped: 2 }, $"Summen falsch: {snapshot.Root}");
            var folder = snapshot.Root;
            for (int i = 0; i < 48; i++)
            {
                folder = folder.Folders.Single();
                Check(folder is { Name: "Größe 你好", Bytes: size, FileCount: 1, Skipped: 1 }, "Teilbaum fehlerhaft.");
            }
            Check(folder.Files.Single() == new DiskFile("groß.bin", size), "Gesperrte Datei fehlt.");
            Snapshot? error = null;
            await Scanner.RunAsync(loop, s => error = s, default).WaitAsync(TimeSpan.FromSeconds(5));
            Check(error is { Error: not null, Watching: false, Root.Skipped: 1 }, "Junction als Ziel verfolgt.");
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
        await scan.Until(s => s.Root is { FileCount: 0, Skipped: 1 });
        File.SetAttributes(placeholder, FileAttributes.Normal);
        await scan.Match(root);
        Directory.Delete(root, true);
        await scan.Until(s => !s.Watching && !s.Scanning && s.Error != null && s.Root.FileCount == 0);
        Console.WriteLine("Erstellen, Vergrößern, Verschieben, Löschen, Ersetzen und Entfernen der Wurzel geprüft.");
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
                await Scanner.RunAsync(root, _ => { count++; stop.Cancel(); }, stop.Token).WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Abbruch nicht erkannt.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Check(count == 1, "Weiterer Stand nach Abbruch.");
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

        public Scan(string path, Action<Snapshot>? onSnapshot = null)
        {
            _task = Task.Run(() => Scanner.RunAsync(path, s =>
            {
                Check(Interlocked.Exchange(ref _publishing, 1) == 0, "Gleichzeitige Meldungen.");
                onSnapshot?.Invoke(s);
                _snapshots.Writer.TryWrite(s);
                Interlocked.Exchange(ref _publishing, 0);
            }, _stop.Token));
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
