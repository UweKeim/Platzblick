using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Platzblick.Core;

internal sealed record IndexHeader(string Path, ulong Volume, ulong RootId, ulong JournalId, long NextUsn, string User, bool Elevated);
internal sealed record IndexEntry(string Name, ulong Id, int Children, DiskFile[] Files, int[]? DirectSkipped, bool ReadError, long[] FileIds);

internal static class IndexFile
{
    private const uint Magic = 0x58494250; // PBIX
    private const int Version = 1;
    private const long Limit = 1024L * 1024 * 1024;
    private const long Reserve = 256L * 1024 * 1024;
    private const long FreeCheckInterval = 4L * 1024 * 1024;
    private const int DigestSize = 32;
    private const int BufferSize = 128 * 1024;
    private const int NameLimit = 255, PathLimit = 32760, UserLimit = 1024;
    private const int MinimumDirectory = 19, MinimumFile = 20;
    private const int DirectEntryLimit = 4 * 1024 * 1024;
    private const int SkipReasons = (int)SkipReason.Other + 1;
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    // Version 1 stores UTF-16 names and fixed-width fields. Check large snapshots
    // before writing a temporary file that would be discarded at the size limit.
    internal static bool Fits(IndexHeader header, IEnumerable<IndexEntry> entries, CancellationToken token,
        long limit = Limit)
    {
        token.ThrowIfCancellationRequested();
        long bytes = 45 + DigestSize + 2L * (header.Path.Length + header.User.Length);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            bytes += MinimumDirectory + 2L * entry.Name.Length + 4L * (entry.DirectSkipped?.Length ?? 0);
            bytes += 18L * entry.Files.Length; // Size, file ID and name length.
            if (bytes > limit) return false;
            for (int i = 0; i < entry.Files.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                bytes += 2L * entry.Files[i].NameSpan.Length;
                if (bytes > limit) return false;
            }
        }
        return bytes <= limit;
    }

    internal static bool Save(string file, IndexHeader header, IEnumerable<IndexEntry> entries, CancellationToken token)
    {
        string? temporary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            CheckHeader(header);
            file = StoragePath(file);
            using var parents = new DirectoryChain(Path.GetDirectoryName(file)!, create: true);
            try
            {
                CheckDestination(file);
                var drive = new DriveInfo(Path.GetPathRoot(file)!);
                Check(drive.AvailableFreeSpace >= Reserve + FreeCheckInterval);
                string candidate = $"{file}.{Guid.NewGuid():N}.tmp";
                using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize))
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    temporary = candidate;
                    WriteHeader(writer, header);
                    var tree = new Tree(header);
                    long nextFreeCheck = FreeCheckInterval;
                    foreach (var entry in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        tree.Add(entry.Name, entry.Id, entry.Children, entry.Files.Length);
                        Check(entry.FileIds.Length == entry.Files.Length);
                        WriteName(writer, entry.Name);
                        writer.Write(entry.Id);
                        writer.Write(entry.Children);
                        writer.Write(entry.Files.Length);
                        writer.Write((byte)((entry.ReadError ? 1 : 0) | (entry.DirectSkipped != null ? 2 : 0)));
                        if (entry.DirectSkipped is { } counts)
                        {
                            Check(counts.Length == SkipReasons);
                            foreach (int count in counts)
                            {
                                tree.Skip(count);
                                writer.Write(count);
                            }
                        }
                        CheckSpace();
                        for (int i = 0; i < entry.Files.Length; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            var diskFile = entry.Files[i];
                            tree.File(diskFile.NameSpan, diskFile.Bytes);
                            writer.Write(diskFile.Bytes);
                            writer.Write(entry.FileIds[i]);
                            WriteName(writer, diskFile.NameSpan);
                            CheckSpace();
                        }
                    }
                    Check(tree.Pending == 0);
                    long end = stream.Position;
                    stream.Write(Digest(stream, end, token));
                    stream.Flush(flushToDisk: true);

                    void CheckSpace()
                    {
                        long position = stream.Position;
                        Check(position <= Limit - DigestSize);
                        if (position < nextFreeCheck) return;
                        Check(drive.AvailableFreeSpace >= Reserve + FreeCheckInterval);
                        nextFreeCheck = position + FreeCheckInterval;
                    }
                }

                Replace(temporary!, file, token);
                temporary = null;
                return true;
            }
            finally
            {
                if (temporary != null)
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (FileError(ex)) { }
            }
        }
        catch (Exception ex) when (FileError(ex)) { return false; }
    }

    internal static bool Load(string file, Func<IndexHeader, bool> accept, Action<IndexEntry> receive, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            file = StoragePath(file);
            using var parents = new DirectoryChain(Path.GetDirectoryName(file)!, create: false);
            using var handle = Open(file, 0x80000000, FileShare.Read | FileShare.Delete);
            Check((File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0);
            using var stream = new FileStream(handle, FileAccess.Read, BufferSize);
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            long end = stream.Length - DigestSize;
            Check(end >= MinimumDirectory && stream.Length <= Limit);
            var header = ReadHeader(reader);
            Check(stream.Position <= end - MinimumDirectory);
            if (!accept(header)) return false;
            long bodyStart = stream.Position;
            byte[] digest = Digest(stream, end, token);
            Span<byte> expected = stackalloc byte[DigestSize];
            stream.ReadExactly(expected);
            Check(expected.SequenceEqual(digest));
            stream.Position = bodyStart;

            var tree = new Tree(header);
            var names = new Scanner.NameBuffer();
            Span<char> nameBuffer = stackalloc char[NameLimit];
            while (tree.Pending > 0)
            {
                token.ThrowIfCancellationRequested();
                Check(tree.Pending <= (end - stream.Position) / MinimumDirectory);
                string name = ReadName(reader, nameBuffer).ToString();
                ulong id = reader.ReadUInt64();
                int children = reader.ReadInt32();
                int count = reader.ReadInt32();
                int flags = reader.ReadByte();
                Check(flags <= 3);
                tree.Add(name, id, children, count);
                int[]? counts = null;
                if ((flags & 2) != 0)
                {
                    counts = new int[SkipReasons];
                    for (int i = 0; i < counts.Length; i++)
                    {
                        counts[i] = reader.ReadInt32();
                        tree.Skip(counts[i]);
                    }
                }
                Check((long)count * MinimumFile + tree.Pending * MinimumDirectory <= end - stream.Position);
                var files = count == 0 ? [] : new DiskFile[count];
                var ids = count == 0 ? [] : new long[count];
                for (int i = 0; i < files.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    long bytes = reader.ReadInt64();
                    ids[i] = reader.ReadInt64();
                    var fileName = ReadName(reader, nameBuffer);
                    tree.File(fileName, bytes);
                    files[i] = names.Store(fileName, bytes);
                }
                Check(stream.Position <= end);
                receive(new(name, id, children, files, counts, (flags & 1) != 0, ids));
            }
            token.ThrowIfCancellationRequested();
            return stream.Position == end;
        }
        catch (Exception ex) when (FileError(ex)) { return false; }
    }

    private static void WriteHeader(BinaryWriter writer, IndexHeader header)
    {
        writer.Write(Magic);
        writer.Write(Version);
        WriteName(writer, header.Path);
        writer.Write(header.Volume);
        writer.Write(header.RootId);
        writer.Write(header.JournalId);
        writer.Write(header.NextUsn);
        WriteName(writer, header.User);
        writer.Write(header.Elevated);
    }

    private static IndexHeader ReadHeader(BinaryReader reader)
    {
        Check(reader.ReadUInt32() == Magic && reader.ReadInt32() == Version);
        string path = ReadHeaderText(reader, PathLimit);
        ulong volume = reader.ReadUInt64(), root = reader.ReadUInt64(), journal = reader.ReadUInt64();
        long usn = reader.ReadInt64();
        string user = ReadHeaderText(reader, UserLimit);
        byte elevated = reader.ReadByte();
        Check(elevated <= 1);
        var header = new IndexHeader(path, volume, root, journal, usn, user, elevated != 0);
        CheckHeader(header);
        return header;
    }

    private static void CheckHeader(IndexHeader header)
    {
        Check(header.Path.Length is >= 3 and <= PathLimit && LocalPath(header.Path) &&
            header.Path == Path.TrimEndingDirectorySeparator(Path.GetFullPath(header.Path)) &&
            header.RootId != 0 && header.JournalId != 0 && header.NextUsn >= 0 &&
            header.User.Length is > 0 and <= UserLimit && !header.User.Contains('\0'));
    }

    private static void WriteName(BinaryWriter writer, ReadOnlySpan<char> name)
    {
        writer.Write((ushort)name.Length);
        writer.Write(MemoryMarshal.AsBytes(name));
    }

    private static string ReadHeaderText(BinaryReader reader, int limit)
    {
        int length = reader.ReadUInt16();
        Check(length <= limit);
        return string.Create(length, reader.BaseStream, (chars, stream) => stream.ReadExactly(MemoryMarshal.AsBytes(chars)));
    }

    private static ReadOnlySpan<char> ReadName(BinaryReader reader, Span<char> buffer)
    {
        int length = reader.ReadUInt16();
        Check(length <= buffer.Length);
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(buffer[..length]));
        return buffer[..length];
    }

    private static bool ValidComponent(ReadOnlySpan<char> name) => name.Length is > 0 and <= NameLimit &&
        name[^1] is not ('.' or ' ') && name.IndexOfAny(InvalidNameChars) < 0;

    private static byte[] Digest(FileStream stream, long length, CancellationToken token)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (length > 0)
            {
                token.ThrowIfCancellationRequested();
                int take = (int)Math.Min(length, BufferSize);
                stream.ReadExactly(buffer.AsSpan(0, take));
                hash.AppendData(buffer.AsSpan(0, take));
                length -= take;
            }
            return hash.GetHashAndReset();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool LocalPath(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static string StoragePath(string file)
    {
        string full = Path.GetFullPath(file);
        Check(LocalPath(full) && ValidComponent(Path.GetFileName(full)) && new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Fixed);
        return full;
    }

    private static void CheckDestination(string file)
    {
        try { Check((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0); }
        catch (FileNotFoundException) { }
    }

    private static void Replace(string temporary, string file, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                CheckDestination(file);
                File.Move(temporary, file, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 3 && (ex is IOException or UnauthorizedAccessException) &&
                (ex.HResult & 0xFFFF) is 5 or 32 or 33 or 80 or 183)
            {
                token.WaitHandle.WaitOne(10);
            }
        }
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidDataException();
    }

    private static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or
        NotSupportedException or InvalidDataException or OverflowException;

    private sealed class Tree(IndexHeader header)
    {
        private readonly Stack<(int Remaining, int Length)> _parents = new();
        private bool _first = true;
        private long _bytes;
        private int _skipped;
        private int _length;
        internal long Pending { get; private set; } = 1;

        internal void Add(string name, ulong id, int children, int count)
        {
            Check(children >= 0 && count >= 0 && (long)children + count <= DirectEntryLimit);
            int length;
            if (_first)
            {
                Check(name.Length == 0 && id == header.RootId);
                length = Path.EndsInDirectorySeparator(header.Path) ? header.Path.Length - 1 : header.Path.Length;
                _first = false;
            }
            else
            {
                Check(ValidComponent(name) && _parents.Count > 0);
                // Das Elternelement bleibt für seine weiteren Kinder auf dem Stack.
                var parent = _parents.Pop();
                if (parent.Remaining > 1) _parents.Push((parent.Remaining - 1, parent.Length));
                length = parent.Length + 1 + name.Length;
                Check(length <= PathLimit);
            }
            if (children > 0) _parents.Push((children, length));
            _length = length;
            Pending += children - 1;
        }

        internal void Skip(int count)
        {
            Check(count >= 0);
            _skipped = checked(_skipped + count);
        }

        internal void File(ReadOnlySpan<char> name, long bytes)
        {
            Check(ValidComponent(name) && _length + 1 + name.Length <= PathLimit && bytes >= 0);
            _bytes = checked(_bytes + bytes);
        }
    }

    // Eltern von oben nach unten ohne Linkauflösung öffnen und bis zum Ende gegen Umbenennen halten.
    internal sealed class DirectoryChain : IDisposable
    {
        private readonly List<SafeFileHandle> _parents = [];

        internal DirectoryChain(string directory, bool create)
        {
            var paths = new Stack<string>();
            for (string? path = directory; path != null; path = Path.GetDirectoryName(path)) paths.Push(path);
            try
            {
                foreach (string path in paths)
                {
                    if (create && !Path.Exists(path)) Directory.CreateDirectory(path);
                    var handle = Open(path, 0x80, FileShare.Read);
                    _parents.Add(handle);
                    Check((File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            for (int i = _parents.Count - 1; i >= 0; i--) _parents[i].Dispose();
        }
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share)
    {
        const uint noFollow = 0x02200000; // BACKUP_SEMANTICS | OPEN_REPARSE_POINT
        var handle = CreateFileW(@"\\?\" + path, access, share, 0, FileMode.Open, noFollow, 0);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        throw new IOException();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);
}
