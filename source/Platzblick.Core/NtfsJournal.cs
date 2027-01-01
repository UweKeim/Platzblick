using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Platzblick.Core;

internal interface IIndexJournal : IDisposable
{
    ulong Volume { get; }
    ulong RootId { get; }
    ulong JournalId { get; }
    long NextUsn { get; }
    bool Replay(ulong journalId, long from, Action<ulong, ulong, string, bool> changed, CancellationToken token);
}

internal sealed class NtfsJournal : IIndexJournal
{
    private readonly SafeFileHandle folder;
    private readonly long first;
    public ulong Volume { get; }
    public ulong RootId { get; }
    public ulong JournalId { get; }
    public long NextUsn { get; }

    private NtfsJournal(SafeFileHandle folder, Identity root, Journal journal)
    {
        this.folder = folder;
        Volume = root.Volume;
        RootId = root.Id;
        JournalId = journal.Id;
        first = Math.Max(journal.First, journal.LowestValid);
        NextUsn = journal.Next;
    }

    public void Dispose() => folder.Dispose();

    private static SafeFileHandle OpenFolder(string path) =>
        CreateFileW(@"\\?\" + path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, 0x02200000, 0);

    private static bool Identify(SafeFileHandle handle, out Identity identity)
    {
        identity = default;
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, 9, out Attributes info, 8)
            && (info.Flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory
            && GetFileInformationByHandleEx(handle, 18, out identity, 24) && identity.High == 0 && identity.Id != 0;
    }

    internal static ulong DirectoryId(string path)
    {
        using var handle = OpenFolder(path);
        return Identify(handle, out var identity) ? identity.Id : 0;
    }

    internal static NtfsJournal? Open(string path)
    {
        var handle = OpenFolder(path);
        var format = new char[16];
        const uint queryUsnJournal = 0x900f4;
        if (Identify(handle, out var root) && root.Volume != 0
            && GetVolumeInformationByHandleW(handle, 0, 0, 0, 0, 0, format, format.Length)
            && format.AsSpan().StartsWith("NTFS\0")
            && DeviceIoControl(handle, queryUsnJournal, 0, 0, out Journal journal, 80, out int size, 0)
            && size >= 56 && journal.Id != 0 && journal.First >= 0 && journal.LowestValid >= 0
            && journal.Next >= Math.Max(journal.First, journal.LowestValid))
            return new(handle, root, journal);
        handle.Dispose();
        return null;
    }

    public bool Replay(ulong journalId, long from, Action<ulong, ulong, string, bool> changed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (journalId != JournalId || from < first || from > NextUsn || NextUsn - from > 64L * 1024 * 1024)
            return false;
        if (from == NextUsn) return true;

        const uint readUnprivilegedUsnJournal = 0x903ab;
        var request = new ReadRequest { Mask = uint.MaxValue, Id = JournalId, MinVersion = 2, MaxVersion = 2 };
        var buffer = new byte[64 * 1024];
        int remaining = 262_144;
        while (from < NextUsn)
        {
            token.ThrowIfCancellationRequested();
            request.Start = from;
            if (!DeviceIoControl(folder, readUnprivilegedUsnJournal, ref request, 48, buffer, buffer.Length,
                    out int size, 0) || size <= 8 || size > buffer.Length)
                return false;
            from = Parse(buffer.AsSpan(0, size), from, NextUsn, ref remaining, changed, token);
            if (from < 0) return false;
        }
        token.ThrowIfCancellationRequested();
        return true;
    }

    internal static long Parse(ReadOnlySpan<byte> block, long from, long end, ref int remaining,
        Action<ulong, ulong, string, bool> changed, CancellationToken token)
    {
        if (block.Length <= 8) return -1;
        long next = BitConverter.ToInt64(block);
        if (next <= from) return -1;
        block = block[8..];
        while (!block.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            // USN_RECORD_V2. Das unprivilegierte Lesen kann den Namen ausblenden.
            if (block.Length < 60 || BitConverter.ToUInt16(block[4..]) != 2) return -1;
            int length = BitConverter.ToInt32(block);
            if (length < 60 || (length & 7) != 0 || length > block.Length) return -1;
            long usn = BitConverter.ToInt64(block[24..]);
            if (usn < from || usn >= next) return -1;
            if (usn >= end) break;
            if (remaining-- <= 0) return -1;
            ulong file = BitConverter.ToUInt64(block[8..]);
            ulong parent = BitConverter.ToUInt64(block[16..]);
            uint reason = BitConverter.ToUInt32(block[40..]);
            var flags = (FileAttributes)BitConverter.ToUInt32(block[52..]);
            int bytes = BitConverter.ToUInt16(block[56..]);
            int offset = BitConverter.ToUInt16(block[58..]);
            if (file == 0 || parent == 0 || reason == 0 || offset < 60 || ((offset | bytes) & 1) != 0
                || offset + bytes > length || bytes > 510) return -1;
            var name = MemoryMarshal.Cast<byte, char>(block.Slice(offset, bytes));
            if (name.ContainsAny('\0', '/', '\\') || name.SequenceEqual(".") || name.SequenceEqual("..")) return -1;
            // Anlegen, Löschen, Rechte, Umbenennen, Hardlinks und Reparse Points.
            const uint replace = 0x100 | 0x200 | 0x800 | 0x1000 | 0x2000 | 0x10000 | 0x100000;
            bool attributes = (flags & FileAttributes.Directory) != 0 && (reason & 0x8000) != 0;
            changed(parent, file, name.ToString(), attributes || (reason & replace) != 0);
            from = usn + 1;
            block = block[length..];
        }
        return next;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Attributes { public FileAttributes Flags; public uint Tag; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Identity { public ulong Volume, Id, High; }

    [StructLayout(LayoutKind.Sequential, Size = 80)]
    private struct Journal { public ulong Id; public long First, Next, LowestValid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReadRequest
    {
        public long Start;
        public uint Mask, CloseOnly;
        public ulong Timeout, BytesToWaitFor, Id;
        public ushort MinVersion, MaxVersion;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int type, out Attributes info, int size);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int type, out Identity id, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle handle, nint name, int length,
        nint serial, nint maximum, nint flags, [Out] char[] format, int size);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, nint input, int length,
        out Journal data, int size, out int read, nint overlapped);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref ReadRequest input, int length,
        [Out] byte[] data, int size, out int read, nint overlapped);
}
