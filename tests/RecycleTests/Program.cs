using Platzblick.Core;
using System.Diagnostics;

static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}

static async Task Rejected(Task task, string scenario)
{
    try { await task.WaitAsync(TimeSpan.FromSeconds(15)); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Check(ex.Message.Length > 0, "Fehlermeldung fehlt.");
        Console.WriteLine($"{scenario}: {ex.Message}");
        return;
    }
    throw new InvalidOperationException($"{scenario} wurde nicht verhindert.");
}

static async Task RoundTrip(string root, string path, bool folder)
{
    if (folder) Directory.CreateDirectory(path);
    string file = folder ? Path.Combine(path, "Inhalt") : path;
    File.WriteAllText(file, "Grüße aus dem Papierkorb");
    if (!folder) File.SetAttributes(file, FileAttributes.Hidden);
    var target = await RecycleTarget.PrepareAsync(root, path, folder);
    Check(File.Exists(file), "Vorbereitung hat den Eintrag verändert.");
    try
    {
        var move = target.MoveAsync();
        await Rejected(target.MoveAsync(), "Zweiter Klick");
        await move.WaitAsync(TimeSpan.FromSeconds(15));
        Check(!Path.Exists(path), "Original ist noch vorhanden.");
    }
    finally
    {
        if (!Path.Exists(path)) await RecycleRestore.RestoreAsync(path);
    }
    await Rejected(target.MoveAsync(), "Erneute Verwendung nach Wiederherstellung");
    Check(File.ReadAllText(file) == "Grüße aus dem Papierkorb", "Inhalt der Wiederherstellung stimmt nicht.");
    if (!folder)
    {
        Check(File.GetAttributes(file).HasFlag(FileAttributes.Hidden), "Versteckt-Attribut fehlt.");
        File.SetAttributes(file, FileAttributes.Normal);
    }
    Console.WriteLine(folder ? "Ordner mit Inhalt wiederhergestellt." : "Datei wiederhergestellt.");
}

static async Task SimilarNames(string root, bool folder, bool permanent, bool marked)
{
    var scenario = $"{(folder ? "Ordner" : "Datei")} {(permanent ? "endgültig" : "Papierkorb")} {(marked ? "mit" : "ohne")} U+200E";
    var parent = Directory.CreateDirectory(Path.Join(root, scenario)).FullName;
    var plain = Path.Join(parent, "Bericht.pdf");
    var withMark = Path.Join(parent, "Bericht\u200E.pdf");
    var selected = marked ? withMark : plain;
    var other = marked ? plain : withMark;
    string FileIn(string path) => folder ? Path.Join(path, "Inhalt") : path;
    foreach (var path in new[] { plain, withMark })
    {
        if (folder) Directory.CreateDirectory(path);
        File.WriteAllText(FileIn(path), path == plain ? "ABC" : "XYZ");
    }

    void CheckOriginal(string path)
    {
        Check(File.ReadAllText(FileIn(path)) == (path == plain ? "ABC" : "XYZ"), scenario);
        if (folder) Check(Directory.GetFileSystemEntries(path).Single() == FileIn(path), scenario);
    }

    var target = permanent ? await RecycleTarget.PreparePermanentAsync(root, selected, folder)
                           : await RecycleTarget.PrepareAsync(root, selected, folder);
    if (permanent) Check(target.FileCount == 1 && target.Bytes == 3, scenario);
    try
    {
        await (permanent ? target.DeletePermanentlyAsync() : target.MoveAsync()).WaitAsync(TimeSpan.FromSeconds(15));
        Check(Directory.GetFileSystemEntries(parent).Single() == other, scenario);
        CheckOriginal(other);
    }
    finally
    {
        if (!permanent && !Path.Exists(selected)) await RecycleRestore.RestoreAsync(selected);
    }
    if (!permanent)
    {
        Check(Directory.GetFileSystemEntries(parent).Length == 2, scenario);
        CheckOriginal(selected);
        CheckOriginal(other);
    }
    Console.WriteLine(scenario + " geprüft.");
}

static async Task SystemFiles(string root)
{
    foreach (var (name, kind) in new[] { ("pagefile.sys", WindowsFile.PageFile),
        ("hiberfil.sys", WindowsFile.Hibernate), ("swapfile.sys", WindowsFile.SwapFile),
        ("bootmgr", WindowsFile.Boot),
        ("ntldr", WindowsFile.Boot),
        ("ntdetect.com", WindowsFile.Boot),
        (@"Boot\BCD", WindowsFile.Boot),
        (@"EFI\Microsoft\Boot\BCD", WindowsFile.Boot),
        (@"EFI\Microsoft\Boot\bootmgfw.efi", WindowsFile.Boot),
        (@"Windows\System32\winload.exe", WindowsFile.Boot),
        (@"Windows\System32\winload.efi", WindowsFile.Boot),
        (@"Windows\System32\winresume.exe", WindowsFile.Boot),
        (@"Windows\System32\winresume.efi", WindowsFile.Boot),
        (@"Windows\System32\ntoskrnl.exe", WindowsFile.Boot),
        (@"Windows\System32\config\SYSTEM", WindowsFile.Registry),
        (@"Windows\System32\config\SOFTWARE", WindowsFile.Registry),
        (@"Windows\System32\config\SAM", WindowsFile.Registry),
        (@"Windows\System32\config\SECURITY", WindowsFile.Registry),
        (@"Windows\System32\config\DEFAULT", WindowsFile.Registry),
        ("boot.ini", WindowsFile.Boot) })
    {
        foreach (var path in new[] { @"Q:\" + name, @"z:\" + name.ToUpperInvariant() })
        {
            Check(RecycleTarget.Classify(path, false) == kind, path);
            Check(RecycleTarget.Classify(path, true) == WindowsFile.None, "Gleichnamiger Ordner");
            foreach (var scope in new[] { path[..3], Path.GetDirectoryName(path)! }.Distinct())
            foreach (var task in new[] { RecycleTarget.PrepareAsync(scope, path, false),
                RecycleTarget.PreparePermanentAsync(scope, path, false) })
            {
                try { await task; }
                catch (IOException ex) when (ex.Message == "Geschützte Systemdatei.")
                {
                    continue;
                }
                throw new InvalidOperationException("Systemdatei zur Löschung zugelassen.");
            }
        }

        // Nur selbst angelegte Kopien im temporären Unterordner tatsächlich löschen.
        var copy = Path.Join(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        if (name.Contains('\\'))
        {
            Check(RecycleTarget.Classify(copy, false) == WindowsFile.None, "Kopie");
            var parent = Path.GetDirectoryName(copy)!;
            File.WriteAllText(copy, "Test");
            while (parent.Length > root.Length)
            {
                try { RecycleTarget.CheckSystemFolder(parent, root.Length + 1); throw new Exception("Systemordner freigegeben"); }
                catch (IOException ex) when (ex.Message == (kind == WindowsFile.Registry
                    ? "Dieser Ordner enthält eine geschützte Datei der Windows-Registrierung."
                    : "Dieser Ordner enthält eine geschützte Windows-Startdatei.")) { }
                parent = Path.GetDirectoryName(parent)!;
            }
            File.Delete(copy);
            RecycleTarget.CheckSystemFolder(Path.Join(root, name.Split('\\')[0]), root.Length + 1);
        }
        await RoundTrip(root, copy, false);
        var target = await RecycleTarget.PreparePermanentAsync(root, copy, false);
        await target.DeletePermanentlyAsync();
        Check(!File.Exists(copy), "Testkopie blieb bestehen.");
    }
    foreach (var path in new[] { "", @"Q:\", @"9:\pagefile.sys", @"Q:pagefile.sys", @"Q:\pagefile.sys.bak",
        @"Q:\Windows\System32\config\SYSTEM.bak", @"Q:\Windows\System32\config\RegBack\DEFAULT",
        @"Q:\Windows\System32\winresume.efi.bak", @"Q:\Backup\Windows\System32\winresume.exe",
        @"Q:\Windows.old\System32\config\SAM", @"Q:\Windows\config\SECURITY", @"Q:\SOFTWARE",
        @"Q:\Boot\BCD.bak", @"Q:\EFI\Boot\BCD", @"Q:\bootmgfw.efi", @"Q:\bootmgr.bak", @"Q:\backup\boot.ini", @"\\server\share\NTLDR", @"Q:\other.sys", @"\\server\share\pagefile.sys", @"Q:\Fotos\hiberfil.sys", @"Q:\swapfile.sys\Inhalt" })
        Check(RecycleTarget.Classify(path, false) == WindowsFile.None, "Kein geschützter Pfad " + path);
    var testDrive = Directory.CreateDirectory(Path.Join(root, "Drive")).FullName;
    var efi = Directory.CreateDirectory(Path.Join(testDrive, "EFI")).FullName;
    Directory.CreateDirectory(Path.Join(testDrive, "Original"));
    using var junction = Process.Start(new ProcessStartInfo("cmd.exe", @"/d /c mklink /J EFI\Microsoft Original")
    {
        WorkingDirectory = testDrive, CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
    })!;
    await junction.WaitForExitAsync();
    Check(junction.ExitCode == 0, "Test-Junction im EFI-Ordner");
    try
    {
        RecycleTarget.CheckSystemFolder(efi, testDrive.Length + 1);
        throw new Exception("Umleitung im EFI-Ordner zugelassen");
    }
    catch (IOException ex) when (ex.Message.Contains("Umleitung")) { }
    finally { Directory.Delete(Path.Join(efi, "Microsoft")); }
    Console.WriteLine("Systemdateien und gleichnamige Kopien geprüft.");
}

static async Task Boundaries(string root)
{
    var volume = Path.GetPathRoot(root)!;
    var file = Path.Join(root, "Datei");
    File.WriteAllText(file, "Original");
    await Rejected(RecycleTarget.PrepareAsync(root, root, true), "Scanwurzel");
    await Rejected(RecycleTarget.PrepareAsync(volume, volume, true), "Laufwerkswurzel");
    await Rejected(RecycleTarget.PrepareAsync(root[..^1], file, false), "Ähnlicher Pfad außerhalb");
    await Rejected(RecycleTarget.PrepareAsync(root, Path.Join(root, "..", "Datei"), false), "Relativ");
    await Rejected(RecycleTarget.PrepareAsync(root, file + ":stream", false), "Datenstrom");
    await Rejected(RecycleTarget.PrepareAsync(root, file, true), "Falscher Typ");
    await Rejected(RecycleTarget.PrepareAsync(@"\\server\share", @"\\server\share\Datei", false), "Netzwerk");
    await Rejected(RecycleTarget.PrepareAsync(volume, volume + "$RECYCLE.BIN", true), "Papierkorb");
    await Rejected(RecycleTarget.PrepareAsync(volume, volume + @"$Recycle.Bin\Datei", false), "Im Papierkorb");
    var pending = await RecycleTarget.PrepareAsync(root, file, false);
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        await Rejected(pending.MoveAsync(), "Gesperrt");
    Check(File.ReadAllText(file) == "Original", "Geschützte Daten wurden verändert.");

    File.SetAttributes(file, FileAttributes.Offline);
    await Rejected(RecycleTarget.PrepareAsync(root, file, false), "Offline");
    File.SetAttributes(file, FileAttributes.Normal);
    pending = await RecycleTarget.PrepareAsync(root, file, false);
    File.Delete(file);
    await Rejected(pending.MoveAsync(), "Bereits entfernt");
    await Rejected(RecycleTarget.PrepareAsync(root, file, false), "Fehlt");
    File.WriteAllText(file, "alt");
    pending = await RecycleTarget.PrepareAsync(root, file, false);
    File.Delete(file);
    File.WriteAllText(file, "neu");
    await Rejected(pending.MoveAsync(), "Ersatzdatei");
    Check(File.ReadAllText(file) == "neu", "Ersatzdatei wurde verändert.");

    var folder = Directory.CreateDirectory(Path.Join(root, "Ordner")).FullName;
    pending = await RecycleTarget.PrepareAsync(root, folder, true);
    Directory.Move(folder, folder + "-alt");
    Directory.CreateDirectory(folder);
    await Rejected(pending.MoveAsync(), "Ersatzordner");
    Check(Directory.Exists(folder), "Ersatzordner wurde verändert.");

    var child = Path.Join(folder, "Kind");
    File.WriteAllText(child, "Original");
    pending = await RecycleTarget.PrepareAsync(root, folder, true);
    using (File.Open(child, FileMode.Open, FileAccess.Read, FileShare.None))
        await Rejected(pending.MoveAsync(), "Gesperrtes Kind im Ordner");
    Check(File.ReadAllText(child) == "Original", "Gesperrter Ordner wurde verändert.");

    pending = await RecycleTarget.PrepareAsync(root, child, false);
    Directory.Move(folder, folder + "-neu");
    using var junction = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /J Ordner Ordner-neu")
    {
        WorkingDirectory = root,
        CreateNoWindow = true,
        UseShellExecute = false,
        RedirectStandardOutput = true
    })!;
    await junction.WaitForExitAsync();
    Check(junction.ExitCode == 0, "Test-Junction fehlgeschlagen.");
    try
    {
        await Rejected(pending.MoveAsync(), "Nachträglich umgeleiteter Pfad zum selben Objekt");
        await Rejected(RecycleTarget.PrepareAsync(root, folder, true), "Junction");
        await Rejected(RecycleTarget.PrepareAsync(folder, child, false), "Umgeleitete Wurzel");
        Check(File.ReadAllText(child) == "Original", "Umgeleitete Daten wurden verändert.");
    }
    finally { Directory.Delete(folder); }
}

var root = Directory.CreateTempSubdirectory($"Platzblick Papierkorb {Guid.NewGuid():N} ").FullName;
try
{
    foreach (bool folder in new[] { false, true })
    foreach (bool permanent in new[] { false, true })
    foreach (bool marked in new[] { false, true })
        await SimilarNames(root, folder, permanent, marked);
    await PermanentTests.Run(root);
    await Boundaries(root);
    await SystemFiles(root);
    var file = Path.Join(root, "Prüfung 你好.txt");
    await RoundTrip(root, file, false);
    await RoundTrip(root, file, false);
    await RoundTrip(root + '\\', Path.Join(root, "Ordner mit Inhalt"), true);
}
finally
{
    Directory.Delete(root, true);
    Check(!Path.Exists(root), "Testverzeichnis blieb bestehen.");
}
Console.WriteLine("Alle Papierkorbprüfungen erfolgreich.");
