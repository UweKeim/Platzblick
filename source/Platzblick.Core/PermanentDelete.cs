using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Platzblick.Core;

public sealed partial class RecycleTarget
{
    public long FileCount { get; private set; }
    public long Bytes { get; private set; }

    private sealed record Entry(FileId Id, long Length, long Written, long Modified, List<(string Name, Entry Item)>? Children);
    private Entry? preview;
    private const uint ListDirectory = 1;
    private const string DeleteFailed = "Windows konnte den Eintrag nicht endgültig löschen.";
    private const string Changed = "Der Eintrag wurde inzwischen ersetzt. Bitte neu auswählen.";

    public static Task<RecycleTarget> PreparePermanentAsync(string root, string path, bool isFolder,
        CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var target = Prepare(root, path, isFolder);
        target.ProcessPermanent(false, token);
        token.ThrowIfCancellationRequested();
        return target;
    }, token);

    public Task DeletePermanentlyAsync() => ExecuteOnce(() => ProcessPermanent(true, default));

    private void ProcessPermanent(bool delete, CancellationToken token)
    {
        if (delete && preview == null) throw new IOException(DeleteFailed);
        var parents = new List<SafeFileHandle>();
        bool changed = false;
        try
        {
            if (new DriveInfo(path[..3]).DriveType != DriveType.Fixed) throw new IOException(DeleteFailed);
            // Auch oberhalb des Scanbereichs darf sich kein Pfadbestandteil austauschen lassen.
            for (int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
            {
                token.ThrowIfCancellationRequested();
                var parent = Open(path[..i], ListDirectory, FileShare.ReadWrite);
                parents.Add(parent);
                if ((File.GetAttributes(parent) & Skip) != 0)
                    throw new IOException("Der Pfad führt über eine Umleitung oder einen Cloud-Platzhalter.");
            }
            // Erst den ganzen Baum abgleichen. Beim Löschen nur die bestätigten Namen erneut öffnen.
            if (delete)
            {
                Inspect(path, isFolder, original, preview, [], token);
                if (isFolder) CheckSystemFolder(path, 3);
                DeleteEntry(path, preview!, ref changed);
            }
            else preview = Inspect(path, isFolder, original, null, [], token);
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

    private static SafeFileHandle OpenForDelete(string path, bool folder)
    {
        const uint delete = 0x10000;
        return Open(path, folder ? delete | ListDirectory : delete, folder ? FileShare.Read : FileShare.None);
    }

    private static (long Length, BasicInfo Times) CheckEntry(SafeFileHandle handle, string path, bool folder,
        FileId id, Entry? prior, HashSet<FileId>? links = null)
    {
        if (Identify(handle, path, folder, true) != id) throw new IOException(Changed);
        // Auch wenn ein Programm die ursprüngliche Schreibzeit wiederherstellt, ändert sich ChangeTime.
        const int fileBasicInfo = 0, fileStandardInfo = 1;
        StandardInfo info = default;
        BasicInfo times = default;
        if (!folder && (!GetFileInformationByHandleEx(handle, fileStandardInfo, out info, Marshal.SizeOf<StandardInfo>()) ||
            !GetFileInformationByHandleEx(handle, fileBasicInfo, out times, Marshal.SizeOf<BasicInfo>())))
            throw DeleteError();
        if (prior != null && (prior.Id != id || (prior.Children != null) != folder ||
            prior.Length != info.Length || prior.Written != times.LastWriteTime || prior.Modified != times.ChangeTime))
            throw new IOException(Changed);
        // Der erste gelöschte Hardlink würde ChangeTime der übrigen Links im selben Baum verändern.
        if (info.Links > 1 && links?.Add(id) == false)
            throw new IOException("Mehrere Einträge verweisen auf dieselbe Datei. Bitte diese einzeln löschen.");
        return (info.Length, times);
    }

    private Entry Inspect(string path, bool folder, FileId id, Entry? prior, HashSet<FileId> links, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new IOException(DeleteFailed);
        using var handle = OpenForDelete(path, folder);
        var (length, times) = CheckEntry(handle, path, folder, id, prior, links);
        if (!folder)
        {
            if (prior != null) return prior;
            FileCount++;
            Bytes += length;
            return new Entry(id, length, times.LastWriteTime, times.ChangeTime, null);
        }

        var children = prior?.Children ?? [];
        int index = 0;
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
                {
                    if (prior != null && (index >= children.Count || children[index].Name != name))
                        throw new IOException(Changed);
                    var child = Inspect(path + '\\' + name, entry.Attributes.HasFlag(FileAttributes.Directory),
                        new FileId(id.Volume, entry.Id), prior == null ? null : children[index].Item, links, token);
                    if (prior == null) children.Add((name, child));
                    index++;
                }
                offset += entry.Next;
            } while (entry.Next != 0);
        }
        if (Marshal.GetLastPInvokeError() != noMoreFiles) throw DeleteError();
        if (index != children.Count) throw new IOException(Changed);
        return prior ?? new Entry(id, 0, 0, 0, children);
    }

    private static void DeleteEntry(string path, Entry entry, ref bool changed)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new IOException(DeleteFailed);
        bool folder = entry.Children != null;
        using var handle = OpenForDelete(path, folder);
        CheckEntry(handle, path, folder, entry.Id, entry);
        if (entry.Children != null)
            foreach (var (name, child) in entry.Children)
                DeleteEntry(path + '\\' + name, child, ref changed);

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

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct StandardInfo
    {
        [FieldOffset(8)] public long Length;
        [FieldOffset(16)] public uint Links;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out StandardInfo info, int size);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct BasicInfo
    {
        [FieldOffset(16)] public long LastWriteTime;
        [FieldOffset(24)] public long ChangeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out BasicInfo info, int size);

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
