using Platzblick.Core;
using System.Diagnostics;

internal static class PermanentTests
{
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }

    private static async Task Rejected(Task task, string message)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (IOException ex) when (ex.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException("Erwarteter Abbruch fehlt: " + message);
    }

    internal static async Task Run(string temporaryRoot)
    {
        string root = Directory.CreateDirectory(Path.Join(temporaryRoot, "Endgültig")).FullName;
        var changed = Directory.CreateDirectory(Path.Join(root, "Geändert")).FullName;
        var existing = Path.Join(changed, "Original");
        var added = Path.Join(changed, "Neu");
        File.WriteAllText(existing, "Vorhanden");
        var stale = await RecycleTarget.PreparePermanentAsync(root, changed, true);
        File.WriteAllText(added, "Neu");
        await Rejected(stale.DeletePermanentlyAsync(), "ersetzt");
        Check(File.Exists(existing) && File.Exists(added), "Neue Datei nach Vorschau");
        var unverified = await RecycleTarget.PrepareAsync(root, changed, true);
        await Rejected(unverified.DeletePermanentlyAsync(), "nicht endgültig löschen");
        File.Delete(added);
        stale = await RecycleTarget.PreparePermanentAsync(root, changed, true);
        File.Delete(existing);
        await Rejected(stale.DeletePermanentlyAsync(), "ersetzt");
        File.WriteAllText(existing, "Vorhanden");
        stale = await RecycleTarget.PreparePermanentAsync(root, changed, true);
        File.Move(existing, added);
        File.WriteAllText(existing, "Vorhanden");
        File.Move(added, Path.Join(root, "Alt"));
        await Rejected(stale.DeletePermanentlyAsync(), "ersetzt");
        stale = await RecycleTarget.PreparePermanentAsync(root, changed, true);
        File.AppendAllText(existing, "!");
        await Rejected(stale.DeletePermanentlyAsync(), "ersetzt");
        Check(File.ReadAllText(existing) == "Vorhanden!", "Geänderte Unterdatei");
        var timestamp = File.GetLastWriteTimeUtc(existing);
        stale = await RecycleTarget.PreparePermanentAsync(root, changed, true);
        await Task.Delay(20);
        File.WriteAllText(existing, "Vorhanden?");
        File.SetLastWriteTimeUtc(existing, timestamp);
        await Rejected(stale.DeletePermanentlyAsync(), "ersetzt");
        Check(File.ReadAllText(existing) == "Vorhanden?", "Gleiche Länge und wiederhergestellte Schreibzeit");

        var file = Path.Join(root, "Prüfung 你好.txt");
        File.WriteAllText(file, "Original");
        var target = await RecycleTarget.PreparePermanentAsync(root, file, false);
        Check(target.FileCount == 1 && target.Bytes == 8, "Dateivorschau");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            await Rejected(target.DeletePermanentlyAsync(), "gesperrt");
        await Rejected(target.MoveAsync(), "bereits gestartet");
        Check(File.ReadAllText(file) == "Original", "Sperre und Einmalfreigabe");

        foreach (var attribute in new[] { FileAttributes.ReadOnly, FileAttributes.Offline })
        {
            target = await RecycleTarget.PreparePermanentAsync(root, file, false);
            File.SetAttributes(file, attribute);
            try
            {
                await Rejected(target.DeletePermanentlyAsync(), attribute == FileAttributes.ReadOnly ? "Schreibgeschützt" : "Cloud");
                Check(File.GetAttributes(file).HasFlag(attribute), "Attribut entfernt");
            }
            finally { File.SetAttributes(file, FileAttributes.Normal); }
        }

        target = await RecycleTarget.PreparePermanentAsync(root, file, false);
        File.Move(file, file + ".alt");
        File.WriteAllText(file, "Ersatz");
        await Rejected(target.DeletePermanentlyAsync(), "ersetzt");
        Check(File.ReadAllText(file) == "Ersatz" && File.ReadAllText(file + ".alt") == "Original", "Ersatzdatei");
        target = await RecycleTarget.PreparePermanentAsync(root, file, false);
        File.Delete(file);
        await Rejected(target.DeletePermanentlyAsync(), "entfernt");

        file += ".alt";
        target = await RecycleTarget.PreparePermanentAsync(root, file, false);
        var first = target.DeletePermanentlyAsync();
        await Rejected(target.DeletePermanentlyAsync(), "bereits gestartet");
        await Rejected(target.MoveAsync(), "bereits gestartet");
        await first.WaitAsync(TimeSpan.FromSeconds(15));
        Check(!File.Exists(file), "Datei blieb bestehen");
        await Rejected(RecycleRestore.RestoreAsync(file), "Eigener Testeintrag fehlt im Papierkorb");

        var folder = Directory.CreateDirectory(Path.Join(root, "Ordner")).FullName;
        target = await RecycleTarget.PreparePermanentAsync(root, folder, true);
        Directory.Move(folder, folder + "-alt");
        Directory.CreateDirectory(folder);
        await Rejected(target.DeletePermanentlyAsync(), "ersetzt");
        Check(Directory.Exists(folder), "Ersatzordner");
        await Junction(root);
        await HardLinks(root);

        var child = Path.Join(folder, "A");
        File.WriteAllText(child, "eins");
        target = await RecycleTarget.PreparePermanentAsync(root, folder, true);
        File.SetAttributes(folder, FileAttributes.ReadOnly);
        try
        {
            await Rejected(target.DeletePermanentlyAsync(), "Schreibgeschützt");
            Check(File.ReadAllText(child) == "eins", "Schreibgeschützter Ordner verändert");
        }
        finally { File.SetAttributes(folder, FileAttributes.Normal); }

        string other = Path.Join(folder, "B");
        File.WriteAllText(other, "zwei");
        var entries = Directory.GetFiles(folder);
        target = await RecycleTarget.PreparePermanentAsync(root, folder, true);
        using (File.Open(entries[1], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Rejected(RecycleTarget.PreparePermanentAsync(root, folder, true), "gesperrt");
            await Rejected(target.DeletePermanentlyAsync(), "gesperrt");
        }
        Check(entries.All(File.Exists), "Gesperrtes Kind vor dem Löschen erkannt");
        await LargeFolder(root);

        var nested = Directory.CreateDirectory(Path.Join(folder, "Unterordner", "Tiefer")).FullName;
        Directory.CreateDirectory(Path.Join(nested, new string('x', 175), "Leer"));
        for (int i = 0; i < 160; i++) File.WriteAllText(Path.Join(nested, $"Datei {i}"), "Test");
        File.SetAttributes(Path.Join(nested, "Datei 5"), FileAttributes.Hidden);
        target = await RecycleTarget.PreparePermanentAsync(root + '\\', folder, true);
        Check(target.FileCount == 162 && target.Bytes == 648, "Verschachtelter Ordner mit versteckter Datei");
        await target.DeletePermanentlyAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Check(!Directory.Exists(folder) && Directory.Exists(folder + "-alt"), "Mehrere Verzeichnisblöcke und Nachbarordner");
        await Rejected(RecycleRestore.RestoreAsync(folder), "Eigener Testeintrag fehlt im Papierkorb");
        Console.WriteLine("Endgültiges Löschen von Datei und Ordner, Einmalfreigabe, Ersatz, Sperre, Umleitung und Teilerfolg geprüft.");
    }

    private static async Task LargeFolder(string root)
    {
        var folder = Directory.CreateDirectory(Path.Join(root, "Groß")).FullName;
        const int count = 4500;
        for (int i = 0; i < count; i++) File.WriteAllText(Path.Join(folder, $"{i:D4}"), "ABC");
        var first = Path.Join(folder, "0000");
        var last = Path.Join(folder, $"{count - 1:D4}");
        using var cancel = new CancellationTokenSource();
        var pending = RecycleTarget.PreparePermanentAsync(root, folder, true, cancel.Token);
        cancel.CancelAfter(10);
        try { await pending; throw new InvalidOperationException("Vorschau lief nach Abbruch weiter"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Check(Directory.GetFiles(folder).Length == count, "Abbruch änderte Dateien");

        var timer = Stopwatch.StartNew();
        var target = await RecycleTarget.PreparePermanentAsync(root, folder, true);
        Check(target.FileCount == count && target.Bytes == count * 3, "Vollständige Vorschau");
        Console.WriteLine($"Vorschau für {count} Dateien in {timer.ElapsedMilliseconds} ms");
        var deletion = target.DeletePermanentlyAsync();
        Check(SpinWait.SpinUntil(() => !File.Exists(first) || deletion.IsCompleted, TimeSpan.FromSeconds(30)),
            "Löschung nicht gestartet");
        var extra = Path.Join(folder, "Neu");
        File.WriteAllText(extra, "Hinzugekommen");
        File.Move(last, Path.Join(root, "Gerettet"));
        File.WriteAllText(last, "Ersatz");
        await Rejected(deletion, "nur teilweise");
        Check(!File.Exists(first) && File.ReadAllText(extra) == "Hinzugekommen" && File.ReadAllText(last) == "Ersatz",
            "Neue oder ausgetauschte Datei während Löschung");
        target = await RecycleTarget.PreparePermanentAsync(root, folder, true);
        await target.DeletePermanentlyAsync();
        Check(!Directory.Exists(folder), "Neue Vorschau nach Teilfehler");
    }

    private static async Task HardLinks(string root)
    {
        var folder = Directory.CreateDirectory(Path.Join(root, "Links")).FullName;
        var original = Path.Join(root, "Außen");
        File.WriteAllText(original, "Test");
        foreach (var name in new[] { "A", "B" })
        {
            using var link = Process.Start(new ProcessStartInfo("cmd.exe", $@"/d /c mklink /H Links\{name} Außen")
            {
                WorkingDirectory = root,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            })!;
            await link.WaitForExitAsync();
            Check(link.ExitCode == 0, "Test-Hardlink");
        }
        await Rejected(RecycleTarget.PreparePermanentAsync(root, folder, true), "dieselbe Datei");
        Check(Directory.GetFiles(folder).Length == 2, "Beide Hardlinks unverändert");
        var target = await RecycleTarget.PreparePermanentAsync(root, Path.Join(folder, "A"), false);
        await target.DeletePermanentlyAsync();
        target = await RecycleTarget.PreparePermanentAsync(root, folder, true);
        Check(target.FileCount == 1 && target.Bytes == 4, "Ein Hardlink");
        await target.DeletePermanentlyAsync();
        Check(!Directory.Exists(folder) && File.ReadAllText(original) == "Test", "Hardlink außerhalb");
    }

    private static async Task Junction(string root)
    {
        string container = Path.Join(root, "Container");
        string folder = Directory.CreateDirectory(Path.Join(container, "Ordner")).FullName;
        var child = Path.Join(folder, "Kind");
        File.WriteAllText(child, "Original");
        var target = await RecycleTarget.PreparePermanentAsync(root, child, false);
        Directory.Move(folder, Path.Join(root, "Nachbar"));
        using var link = Process.Start(new ProcessStartInfo("cmd.exe", @"/d /c mklink /J Container\Ordner Nachbar")
        {
            WorkingDirectory = root,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        })!;
        await link.WaitForExitAsync();
        Check(link.ExitCode == 0, "Test-Junction");
        try
        {
            await Rejected(target.DeletePermanentlyAsync(), "Umleitung");
            await Rejected(RecycleTarget.PreparePermanentAsync(root, container, true), "Umleitung");
            Check(File.ReadAllText(child) == "Original", "Junction zu anderem Verzeichnis verfolgt");
        }
        finally { Directory.Delete(folder); }
    }
}
