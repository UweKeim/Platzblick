using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Platzblick.Core;

public static partial class Scanner
{
    private static bool IsLocalNtfs(string path)
    {
        if (!OperatingSystem.IsWindows() || path.StartsWith('\\')) return false;
        try
        {
            var drive = new DriveInfo(path);
            return drive.DriveType == DriveType.Fixed && drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (FileError(ex)) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
        [Out] byte[] data, int length);

    private static bool TryReadNtfs(string path, Listing result, HashSet<ulong>? changedIds, CancellationToken token)
    {
        // FILE_LIST_DIRECTORY, FILE_FLAG_BACKUP_SEMANTICS (Ordner), FILE_FLAG_OPEN_REPARSE_POINT.
        using var handle = CreateFileW(@"\\?\" + path, 1, FileShare.ReadWrite | FileShare.Delete,
            0, FileMode.Open, 0x02200000, 0);
        if (handle.IsInvalid) return false;

        // FILE_ID_BOTH_DIR_INFO stores the file reference at byte 96.
        int infoClass = result.FileIds == null ? 14 : 10;
        int header = result.FileIds == null ? 68 : 104;
        const int noMoreFiles = 18;
        var dataForLength = changedIds == null ? [] : new byte[24];
        var data = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            while (GetFileInformationByHandleEx(handle, infoClass, data, data.Length))
            {
                var block = data.AsSpan();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    // FILE_FULL_DIR_INFO: Dateiname in UTF-16, alle Längen und Abstände in Byte.
                    if (block.Length < header) return false;
                    int next = BitConverter.ToInt32(block);
                    int length = BitConverter.ToInt32(block[60..]);
                    if (length <= 0 || (length & 1) != 0 || length > block.Length - header) return false;
                    var name = MemoryMarshal.Cast<byte, char>(block.Slice(header, length));
                    if (!name.SequenceEqual(".") && !name.SequenceEqual(".."))
                    {
                        long id = result.FileIds == null ? 0 : BitConverter.ToInt64(block[96..]);
                        var flags = (FileAttributes)BitConverter.ToInt32(block[56..]);
                        long lengthOnDisk = BitConverter.ToInt64(block[40..]);
                        // An NTFS directory entry can retain the old length after a write via another hard link.
                        if (changedIds?.Contains((ulong)id) == true && (flags & (Skip | FileAttributes.Directory)) == 0)
                        {
                            using var file = CreateFileW(@"\\?\" + Path.Join(path, name), 0x80,
                                FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, 0x00300000, 0);
                            if (!file.IsInvalid && GetFileInformationByHandleEx(file, 1, dataForLength, 24))
                                lengthOnDisk = BitConverter.ToInt64(dataForLength, 8);
                        }
                        result.Add(name, lengthOnDisk, flags, id);
                    }
                    if (next == 0) break;
                    if (next < header + length || next > block.Length) return false;
                    block = block[next..];
                }
            }
            return Marshal.GetLastPInvokeError() == noMoreFiles;
        }
        finally { ArrayPool<byte>.Shared.Return(data); }
    }
}
