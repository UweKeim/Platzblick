using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Platzblick.Core;

public sealed partial class RecycleTarget
{
    public Task DeletePermanentlyAsync() => ExecuteOnce(DeletePermanently);

    private const uint ListDirectory = 1;
    private const string DeleteFailed = "Windows konnte den Eintrag nicht endgültig löschen.";

    private void DeletePermanently()
    {
        var parents = new List<SafeFileHandle>();
        bool changed = false;
        try
        {
            if (new DriveInfo(path[..3]).DriveType != DriveType.Fixed) throw new IOException(DeleteFailed);
            // Auch oberhalb des Scanbereichs darf sich kein Pfadbestandteil austauschen lassen.
            for (int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
            {
                var parent = Open(path[..i], ListDirectory, FileShare.ReadWrite);
                parents.Add(parent);
                if ((File.GetAttributes(parent) & Skip) != 0)
                    throw new IOException("Der Pfad führt über eine Umleitung oder einen Cloud-Platzhalter.");
            }
            DeleteEntry(path, isFolder, original, ref changed);
        }
        catch (Exception ex) when (changed && ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new IOException("Der Ordner wurde nur teilweise gelöscht. Bitte den verbleibenden Inhalt prüfen.", ex);
        }
        finally
        {
            foreach (var parent in parents) parent.Dispose();
        }
    }

    private static void DeleteEntry(string path, bool folder, FileId expected, ref bool changed)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new IOException(DeleteFailed);
        const uint delete = 0x10000;
        using var handle = Open(path, folder ? delete | ListDirectory : delete, folder ? FileShare.Read : FileShare.None);
        if (Identify(handle, path, folder, true) != expected)
            throw new IOException("Der Eintrag wurde inzwischen ersetzt. Bitte neu auswählen.");

        if (folder)
        {
            // Die Auflistung liefert die ID mit. So erkennen wir auch ausgetauschte Kinder beim Öffnen.
            const int fileIdExtdDirectoryInfo = 19, noMoreFiles = 18;
            var buffer = new byte[8192];
            while (GetFileInformationByHandleEx(handle, fileIdExtdDirectoryInfo, buffer, buffer.Length))
            {
                int offset = 0;
                DirectoryEntry entry;
                do
                {
                    entry = MemoryMarshal.Read<DirectoryEntry>(buffer.AsSpan(offset));
                    var bytes = buffer.AsSpan(offset + Marshal.SizeOf<DirectoryEntry>(), entry.NameBytes);
                    var name = new string(MemoryMarshal.Cast<byte, char>(bytes));
                    if (name is not ("." or ".."))
                        DeleteEntry(path + '\\' + name, entry.Attributes.HasFlag(FileAttributes.Directory),
                            new FileId(expected.Volume, entry.Id), ref changed);
                    offset += entry.Next;
                } while (entry.Next != 0);
            }
            if (Marshal.GetLastPInvokeError() != noMoreFiles) throw DeleteError();
        }

        // Nur das geprüfte Objekt löschen, niemals erneut anhand des Namens auflösen.
        const int fileDispositionInfo = 4;
        byte remove = 1;
        if (!SetFileInformationByHandle(handle, fileDispositionInfo, in remove, 1)) throw DeleteError();
        changed = true;
    }

    private static IOException DeleteError()
    {
        int hr = Marshal.GetHRForLastWin32Error();
        return (uint)hr switch
        {
            0x80070002 or 0x80070003 or 0x80070020 => RecycleShell.Error(hr),
            0x80070005 => new IOException("Die Berechtigung zum Löschen fehlt.", hr),
            _ => new IOException(DeleteFailed, hr)
        };
    }

    // Fester Teil von FILE_ID_EXTD_DIR_INFO vor dem UTF-16-Dateinamen.
    [StructLayout(LayoutKind.Explicit, Size = 88)]
    private struct DirectoryEntry
    {
        [FieldOffset(0)] public int Next;
        [FieldOffset(56)] public FileAttributes Attributes;
        [FieldOffset(60)] public int NameBytes;
        [FieldOffset(72)] public Guid Id;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, [Out] byte[] buffer, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, in byte remove, int size);
}
