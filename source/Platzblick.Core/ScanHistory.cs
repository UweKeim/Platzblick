using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Platzblick.Core;

public enum HistoryIssue { None, Invalid, Incompatible }
public enum HistorySaveStatus { Saved, Canceled, Unavailable, TooLarge, Failed }

public sealed record HistoryInfo(int Format, DateTimeOffset Captured, string Target, string Scope, string Rules,
    string Measure, long? Total, bool DirectComplete, int Count);
public sealed record HistoryItem(Guid Id, HistoryInfo? Info, long StorageBytes, HistoryIssue Issue);
public sealed record SavedLevel(HistoryInfo Info, IReadOnlyDictionary<string, long?> Sizes);
public sealed record HistorySaveResult(HistorySaveStatus Status, Guid Id = default);

public sealed class ScanHistory(string directory)
{
    const int Format = 1;
    const string Rules = "skip-links-and-offline/1";
    const string Measure = "logical-bytes";
    const int FileLimit = 32 * 1024 * 1024;
    static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    static readonly UTF8Encoding Encoding = new(false, true);
    static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
    sealed record SavedSize(string Name, long? Bytes);

    string FileName(Guid id) => Path.Join(directory, id.ToString("N") + ".scan");

    public HistorySaveResult Save(Snapshot? state, string scope, CancellationToken token)
    {
        string? temporary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (state is not { Scanning: false, Watching: true, Error: null } ||
                Views.FindScope(state.Root, scope, token) is not { } folder)
                return new(HistorySaveStatus.Unavailable);
            if (folder.Folders.Length > FolderComparison.FolderLimit) return new(HistorySaveStatus.TooLarge);

            var captured = DateTimeOffset.UtcNow;
            var level = FolderComparison.Level.Read(folder, token);
            var header = new HistoryInfo(Format, captured, state.Root.Name, scope, Rules, Measure,
                level.Total, level.DirectComplete, level.Sizes.Count);
            if (!ValidHeader(header)) return new(HistorySaveStatus.Unavailable);
            var id = Guid.NewGuid();
            string destination = FileName(id);
            Directory.CreateDirectory(directory);
            CheckDirectory();
            using (var stream = new FileStream(destination + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = stream.Name;
                using var output = new StreamWriter(stream, Encoding, leaveOpen: true) { NewLine = "\n" };
                output.WriteLine(JsonSerializer.Serialize(header, Json));
                foreach (var (name, bytes) in level.Sizes)
                {
                    token.ThrowIfCancellationRequested();
                    if (!ValidName(name)) return new(HistorySaveStatus.Unavailable);
                    output.WriteLine(JsonSerializer.Serialize(new SavedSize(name, bytes), Json));
                    if (stream.Position > FileLimit) return new(HistorySaveStatus.TooLarge);
                }
                output.Flush();
                if (stream.Length > FileLimit) return new(HistorySaveStatus.TooLarge);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            temporary = null;
            return new(HistorySaveStatus.Saved, id);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(HistorySaveStatus.Canceled); }
        catch (Exception ex) when (FileError(ex)) { return new(HistorySaveStatus.Failed); }
        finally
        {
            if (temporary != null)
                try { File.Delete(temporary); }
                catch (Exception ex) when (FileError(ex)) { }
        }
    }

    public HistoryItem[] List(CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            CheckDirectory();
            var items = new List<HistoryItem>();
            foreach (var path in Directory.EnumerateFiles(directory, "*.scan"))
            {
                token.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
                long storage = 0;
                try
                {
                    using var stream = ReadFile(FileName(id));
                    storage = stream.Length;
                    using var reader = new StreamReader(stream, Encoding, detectEncodingFromByteOrderMarks: false);
                    var info = ReadHeader(reader, storage, out var issue);
                    items.Add(new(id, info, storage, issue));
                }
                catch (Exception ex) when (FileError(ex)) { items.Add(new(id, null, storage, HistoryIssue.Invalid)); }
            }
            return items.OrderByDescending(item => item.Info?.Captured).ThenBy(item => item.Id).ToArray();
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { return []; }
    }

    public (HistoryIssue Issue, SavedLevel? Level) Open(Guid id, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            CheckDirectory();
            using var stream = ReadFile(FileName(id));
            using var reader = new StreamReader(stream, Encoding, detectEncodingFromByteOrderMarks: false);
            var info = ReadHeader(reader, stream.Length, out var issue);
            if (issue != HistoryIssue.None) return (issue, null);
            var sizes = new Dictionary<string, long?>(info!.Count, StringComparer.Ordinal);
            long sum = 0;
            bool complete = info.DirectComplete;
            for (int i = 0; i < info.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (reader.ReadLine() is not { } line || JsonSerializer.Deserialize<SavedSize>(line, Json) is not { } row ||
                    !ValidName(row.Name) || row.Bytes < 0 || !sizes.TryAdd(row.Name, row.Bytes) ||
                    row.Name.Length == 0 && row.Bytes.HasValue != info.DirectComplete)
                    return (HistoryIssue.Invalid, null);
                complete &= row.Bytes.HasValue;
                sum = checked(sum + row.Bytes.GetValueOrDefault());
            }
            if (reader.Peek() >= 0 || complete != info.Total.HasValue || complete && sum != info.Total ||
                sizes.Count > FolderComparison.FolderLimit && !sizes.ContainsKey(""))
                return (HistoryIssue.Invalid, null);
            return (HistoryIssue.None, new(info, sizes));
        }
        catch (Exception ex) when (FileError(ex) || ex is OverflowException) { return (HistoryIssue.Invalid, null); }
    }

    public void Remove(Guid id)
    {
        try
        {
            CheckDirectory();
            File.Delete(FileName(id));
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { }
    }

    void CheckDirectory()
    {
        if ((File.GetAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException();
    }

    static FileStream ReadFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException();
        return new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    }

    static HistoryInfo? ReadHeader(StreamReader reader, long length, out HistoryIssue issue)
    {
        issue = HistoryIssue.Invalid;
        if (length is <= 0 or > FileLimit || reader.ReadLine() is not { } line ||
            JsonSerializer.Deserialize<HistoryInfo>(line, Json) is not { } info || !ValidHeader(info)) return null;
        issue = info is { Format: Format, Rules: Rules, Measure: Measure } ? HistoryIssue.None : HistoryIssue.Incompatible;
        return info;
    }

    static bool ValidHeader(HistoryInfo info) => info.Format > 0 && info.Captured != default && info.Total is not < 0 &&
        (info.Total == null || info.DirectComplete) && info.Count is >= 0 and <= FolderComparison.FolderLimit + 1 &&
        !string.IsNullOrEmpty(info.Rules) && !string.IsNullOrEmpty(info.Measure) &&
        Canonical(info.Target) && Canonical(info.Scope) && (info.Target == info.Scope ||
            info.Scope.StartsWith(Path.EndsInDirectorySeparator(info.Target) ? info.Target : info.Target + Path.DirectorySeparatorChar,
                StringComparison.Ordinal));

    static bool Canonical(string? path) => path is { Length: > 0 and <= 32767 } && Path.IsPathFullyQualified(path) &&
        path == Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    static bool ValidName(string? name) => name is { Length: <= 255 } && name != "." && name != ".." &&
        name.IndexOfAny(InvalidNameChars) < 0;

    static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or
        NotSupportedException or JsonException or InvalidDataException;
}
