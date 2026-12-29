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
        var file = Path.Join(root, "Prüfung 你好.txt");
        File.WriteAllText(file, "Original");
        var target = await RecycleTarget.PrepareAsync(root, file, false);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            await Rejected(target.DeletePermanentlyAsync(), "gesperrt");
        await Rejected(target.MoveAsync(), "bereits gestartet");
        Check(File.ReadAllText(file) == "Original", "Sperre und Einmalfreigabe");

        foreach (var attribute in new[] { FileAttributes.ReadOnly, FileAttributes.Offline })
        {
            target = await RecycleTarget.PrepareAsync(root, file, false);
            File.SetAttributes(file, attribute);
            try
            {
                await Rejected(target.DeletePermanentlyAsync(), attribute == FileAttributes.ReadOnly ? "Schreibgeschützt" : "Cloud");
                Check(File.GetAttributes(file).HasFlag(attribute), "Attribut entfernt");
            }
            finally { File.SetAttributes(file, FileAttributes.Normal); }
        }

        target = await RecycleTarget.PrepareAsync(root, file, false);
        File.Move(file, file + ".alt");
        File.WriteAllText(file, "Ersatz");
        await Rejected(target.DeletePermanentlyAsync(), "ersetzt");
        Check(File.ReadAllText(file) == "Ersatz" && File.ReadAllText(file + ".alt") == "Original", "Ersatzdatei");
        target = await RecycleTarget.PrepareAsync(root, file, false);
        File.Delete(file);
        await Rejected(target.DeletePermanentlyAsync(), "entfernt");

        file += ".alt";
        target = await RecycleTarget.PrepareAsync(root, file, false);
        var first = target.DeletePermanentlyAsync();
        await Rejected(target.DeletePermanentlyAsync(), "bereits gestartet");
        await Rejected(target.MoveAsync(), "bereits gestartet");
        await first.WaitAsync(TimeSpan.FromSeconds(15));
        Check(!File.Exists(file), "Datei blieb bestehen");
        await Rejected(RecycleRestore.RestoreAsync(file), "Eigener Testeintrag fehlt im Papierkorb");

        var folder = Directory.CreateDirectory(Path.Join(root, "Ordner")).FullName;
        target = await RecycleTarget.PrepareAsync(root, folder, true);
        Directory.Move(folder, folder + "-alt");
        Directory.CreateDirectory(folder);
        await Rejected(target.DeletePermanentlyAsync(), "ersetzt");
        Check(Directory.Exists(folder), "Ersatzordner");
        await Junction(root);

        var child = Path.Join(folder, "A");
        File.WriteAllText(child, "eins");
        target = await RecycleTarget.PrepareAsync(root, folder, true);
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
        target = await RecycleTarget.PrepareAsync(root, folder, true);
        using (File.Open(entries[1], FileMode.Open, FileAccess.Read, FileShare.None))
            await Rejected(target.DeletePermanentlyAsync(), "nur teilweise");
        Check(!File.Exists(entries[0]) && File.Exists(entries[1]), "Teilerfolg");

        var nested = Directory.CreateDirectory(Path.Join(folder, "Unterordner", "Tiefer")).FullName;
        Directory.CreateDirectory(Path.Join(nested, new string('x', 175), "Leer"));
        for (int i = 0; i < 160; i++) File.WriteAllText(Path.Join(nested, $"Datei {i}"), "Test");
        File.SetAttributes(Path.Join(nested, "Datei 5"), FileAttributes.Hidden);
        target = await RecycleTarget.PrepareAsync(root + '\\', folder, true);
        await target.DeletePermanentlyAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Check(!Directory.Exists(folder) && Directory.Exists(folder + "-alt"), "Mehrere Verzeichnisblöcke und Nachbarordner");
        await Rejected(RecycleRestore.RestoreAsync(folder), "Eigener Testeintrag fehlt im Papierkorb");
        Console.WriteLine("Endgültiges Löschen von Datei und Ordner, Einmalfreigabe, Ersatz, Sperre, Umleitung und Teilerfolg geprüft.");
    }

    private static async Task Junction(string root)
    {
        string container = Path.Join(root, "Container");
        string folder = Directory.CreateDirectory(Path.Join(container, "Ordner")).FullName;
        var child = Path.Join(folder, "Kind");
        File.WriteAllText(child, "Original");
        var target = await RecycleTarget.PrepareAsync(root, child, false);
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
            var parent = await RecycleTarget.PrepareAsync(root, container, true);
            await Rejected(parent.DeletePermanentlyAsync(), "Umleitung");
            Check(File.ReadAllText(child) == "Original", "Junction zu anderem Verzeichnis verfolgt");
        }
        finally { Directory.Delete(folder); }
    }
}
