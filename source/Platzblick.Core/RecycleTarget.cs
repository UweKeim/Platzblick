using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace Platzblick.Core;

public enum WindowsFile { None, PageFile, Hibernate, SwapFile, Boot, Registry }

public sealed partial class RecycleTarget
{
    private readonly string path;
    private readonly bool isFolder;
    private readonly FileId original;
    private int used;

    private RecycleTarget(string path, bool isFolder)
    {
        this.path = path;
        this.isFolder = isFolder;
        original = Identify();
    }

    private static readonly (string Path, WindowsFile Kind)[] ProtectedPaths =
    [
        (@"Boot\BCD", WindowsFile.Boot),
        (@"EFI\Microsoft\Boot\BCD", WindowsFile.Boot),
        (@"EFI\Microsoft\Boot\bootmgfw.efi", WindowsFile.Boot),
        (@"Windows\System32\winload.exe", WindowsFile.Boot),
        (@"Windows\System32\winload.efi", WindowsFile.Boot),
        (@"Windows\System32\winresume.exe", WindowsFile.Boot),
        (@"Windows\System32\winresume.efi", WindowsFile.Boot),
        (@"Windows\System32\ntoskrnl.exe", WindowsFile.Boot),
        (@"Windows\System32\config\DEFAULT", WindowsFile.Registry),
        (@"Windows\System32\config\SAM", WindowsFile.Registry),
        (@"Windows\System32\config\SECURITY", WindowsFile.Registry),
        (@"Windows\System32\config\SOFTWARE", WindowsFile.Registry),
        (@"Windows\System32\config\SYSTEM", WindowsFile.Registry)
    ];

    // Nur vollständige Pfade ab Laufwerksstamm. Keine Dateizugriffe beim Zeichnen einer Zeile.
    public static WindowsFile Classify(string path, bool isFolder)
    {
        if (isFolder || path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return WindowsFile.None;

        var name = path.AsSpan(3);
        if (name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase)) return WindowsFile.PageFile;
        if (name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase)) return WindowsFile.Hibernate;
        if (name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase)) return WindowsFile.SwapFile;
        if (name.Equals("bootmgr", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ntldr", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ntdetect.com", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("boot.ini", StringComparison.OrdinalIgnoreCase)) return WindowsFile.Boot;
        foreach (var (relativePath, kind) in ProtectedPaths)
            if (name.Equals(relativePath, StringComparison.OrdinalIgnoreCase)) return kind;
        return WindowsFile.None;
    }

    // Nur beim Löschversuch, auch für den Papierkorb und bei Teilscans.
    internal static void CheckSystemFolder(string folder, int rootLength)
    {
        var relative = folder.AsSpan(rootLength);
        foreach (var (relativePath, kind) in ProtectedPaths)
        {
            if (relativePath.Length <= relative.Length || relativePath[relative.Length] != '\\' ||
                !relativePath.AsSpan().StartsWith(relative, StringComparison.OrdinalIgnoreCase)) continue;
            var current = folder;
            foreach (var part in relativePath[(relative.Length + 1)..].Split('\\'))
            {
                current = Path.Join(current, part);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(current); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
                if ((attributes & Skip) != 0)
                    throw new IOException("Der Pfad führt über eine Umleitung oder einen Cloud-Platzhalter.");
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if (current.Length == rootLength + relativePath.Length)
                        throw new IOException(kind == WindowsFile.Registry
                            ? "Dieser Ordner enthält eine geschützte Datei der Windows-Registrierung."
                            : "Dieser Ordner enthält eine geschützte Windows-Startdatei.");
                    break;
                }
            }
        }
    }

    public static bool IsRecyclePath(string path)
    {
        const string bin = @":\$Recycle.Bin";
        int end = 1 + bin.Length;
        return path.Length >= end && char.IsAsciiLetter(path[0]) &&
            path.AsSpan(1, bin.Length).Equals(bin, StringComparison.OrdinalIgnoreCase) &&
            (path.Length == end || path[end] == '\\');
    }

    public static Task<RecycleTarget> PrepareAsync(string root, string path, bool isFolder) =>
        Task.Run(() => Prepare(root, path, isFolder));

    private static RecycleTarget Prepare(string root, string path, bool isFolder)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1..3] != @":\")
            throw new IOException("Bitte einen Eintrag auf einem lokalen Laufwerk auswählen.");

        var parts = path[3..].Split('\\');
        var invalid = Path.GetInvalidFileNameChars();
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) ||
            !path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + '\\', StringComparison.Ordinal) ||
            parts.Any(part => part.Length == 0 || part[^1] is '.' or ' ' || part.IndexOfAny(invalid) >= 0))
            throw new IOException("Bitte eine Datei oder einen Unterordner innerhalb des Scanbereichs auswählen.");

        if (IsRecyclePath(path))
            throw new IOException("Der Papierkorb und sein Inhalt sind geschützt.");
        if (Classify(path, isFolder) != WindowsFile.None)
            throw new IOException("Geschützte Systemdatei.");
        return new RecycleTarget(path, isFolder);
    }

    public Task MoveAsync() => ExecuteOnce(() =>
    {
        Verify();
        RecycleShell.Move(path, Verify);
    });

    private Task ExecuteOnce(Action action)
    {
        if (Interlocked.Exchange(ref used, 1) != 0)
            return Task.FromException(new IOException("Dieser Vorgang wurde bereits gestartet."));
        return Task.Run(action);
    }

    private void Verify()
    {
        if (Identify() != original)
            throw new IOException(Changed);
    }

    private const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private FileId Identify()
    {
        if (new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new IOException("Der Papierkorb steht hier nur auf lokalen Festplatten zur Verfügung.");

        // Bereits oberhalb des Scanbereichs kann eine Junction auf ein anderes Ziel verweisen.
        for (int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
            if ((File.GetAttributes(path[..i]) & Skip) != 0)
                throw new IOException("Der Pfad führt über eine Umleitung oder einen Cloud-Platzhalter.");

        using var handle = Open(path, 0, FileShare.ReadWrite | FileShare.Delete);
        var id = Identify(handle, path, isFolder, false);
        if (isFolder) CheckSystemFolder(path, 3);
        return id;
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share)
    {
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        var handle = CreateFileW(@"\\?\" + path, access, share, 0, FileMode.Open,
            backupSemantics | openReparsePoint, 0);
        if (handle.IsInvalid)
            throw access == 0 ? RecycleShell.Error(Marshal.GetHRForLastWin32Error()) : DeleteError();
        return handle;
    }

    private static FileId Identify(SafeFileHandle handle, string path, bool isFolder, bool permanent)
    {
        var attributes = File.GetAttributes(handle);
        if ((attributes & Skip) != 0)
            throw new IOException(permanent ? "Umleitungen und Cloud-Platzhalter können nicht endgültig gelöscht werden."
                : "Umleitungen und Cloud-Platzhalter können nicht verschoben werden.");
        if (permanent && attributes.HasFlag(FileAttributes.ReadOnly))
            throw new IOException("Schreibgeschützte Einträge können nicht endgültig gelöscht werden.");
        if (attributes.HasFlag(FileAttributes.Directory) != isFolder)
            throw new IOException("Die Art des Eintrags hat sich geändert. Bitte neu auswählen.");

        // Kurznamen und Laufwerksaliase dürfen die Pfadprüfung nicht umgehen.
        var finalPath = new StringBuilder(path.Length + 5);
        if (GetFinalPathNameByHandleW(handle, finalPath, finalPath.Capacity, 0) != path.Length + 4 ||
            !finalPath.ToString().Equals(@"\\?\" + path, StringComparison.Ordinal))
            throw new IOException("Windows konnte den ausgewählten Pfad nicht eindeutig bestätigen.");

        const int fileIdInfo = 18;
        if (!GetFileInformationByHandleEx(handle, fileIdInfo, out FileId id, Marshal.SizeOf<FileId>()) ||
            id.Id == Guid.Empty)
            throw new IOException("Windows konnte die Identität des Eintrags nicht bestätigen.");
        return id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileId(ulong Volume, Guid Id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int size, uint flags);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out FileId id, int size);
}
