using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Platzblick.Core;

// This optional pass measures the selected subtree without retaining a second index.
public sealed record DiskUsage(long Logical, long Allocated, long Files, long Shared, long Skipped)
{
    const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000;

    public static DiskUsage Measure(string path, CancellationToken token)
    {
        long logical = 0, allocated = 0, files = 0, shared = 0, skipped = 0;
        var seen = new HashSet<Identity>();
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var flags = File.GetAttributes(current);
                if ((flags & Skip) != 0) { skipped++; continue; }
                if ((flags & FileAttributes.Directory) == 0) { Add(current); continue; }
                foreach (var item in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes & Skip) != 0) skipped++;
                    else if ((item.Attributes & FileAttributes.Directory) != 0) pending.Push(item.FullName);
                    else Add(item.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        return new(logical, allocated, files, shared, skipped);

        void Add(string name)
        {
            // Attribute access only. Never open a reparse target or recall offline contents.
            if (name.Length >= 260 && !name.StartsWith(@"\\?\", StringComparison.Ordinal))
                name = name.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + name[2..] : @"\\?\" + name;
            using var handle = CreateFileW(name, 0x80, 7, 0, 3, 0x00200000 | 0x00100000, 0);
            if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 1, out Standard info, 24)
                || info.Directory != 0 || info.Length < 0 || info.Space < 0)
            { skipped++; return; }
            FileAttributes attributes;
            try { attributes = File.GetAttributes(handle); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; return; }
            if ((attributes & Skip) != 0) { skipped++; return; }
            var size = info.Space;
            if ((attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) != 0)
            {
                if (!GetFileInformationByHandleEx(handle, 8, out Compression compression, 16) || compression.Bytes < 0)
                { skipped++; return; }
                size = compression.Bytes;
            }
            if (info.Links > 1)
            {
                if (!GetFileInformationByHandleEx(handle, 18, out Identity id, 24) || id.Id == Guid.Empty)
                { skipped++; return; }
                if (!seen.Add(id)) size = 0;
                shared++;
            }
            checked { logical += info.Length; allocated += size; files++; }
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 24)]
    struct Standard { public long Space, Length; public uint Links; public byte DeletePending, Directory; }
    [StructLayout(LayoutKind.Sequential, Size = 16)]
    struct Compression { public long Bytes; }
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Identity(ulong Volume, Guid Id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out Standard data, int size);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out Compression data, int size);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out Identity data, int size);
}
