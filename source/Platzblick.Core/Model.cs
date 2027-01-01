namespace Platzblick.Core;

// Alle veröffentlichten Dateieinträge und ihre Namen bleiben unverändert.
public readonly record struct DiskFile(string Name, long Bytes)
{
    // Bei gemeinsamem Zeichenblock stehen die Position oben und die Größe unten.
    // Einzeln gespeicherte Namen behalten alle 64 Bit für die Dateigröße.
    internal const long SizeMask = (1L << 48) - 1;
    private readonly object _name = Name;
    private readonly long _data = Bytes;

    internal DiskFile(char[] block, int start, long bytes) : this("", ((long)start << 48) | bytes)
        => _name = block;

    internal DiskFile WithBytes(long bytes) => _name is char[] block && (ulong)bytes <= SizeMask
        ? new(block, (int)(_data >>> 48), bytes) : new(Name, bytes);

    internal ReadOnlySpan<char> NameSpan
    {
        get
        {
            if (_name is not char[] block) return (string)_name;
            int start = (int)(_data >>> 48);
            return block.AsSpan(start + 1, block[start]);
        }
    }

    public string Name
    {
        get => _name is char[] ? NameSpan.ToString() : (string)_name;
        init { _data = Bytes; _name = value; }
    }

    public long Bytes
    {
        get => _name is char[] ? _data & SizeMask : _data;
        init { _name = Name; _data = value; }
    }

    public bool Equals(DiskFile other) => Bytes == other.Bytes && (_name == null) == (other._name == null)
        && NameSpan.SequenceEqual(other.NameSpan);
    public override int GetHashCode() => HashCode.Combine(string.GetHashCode(NameSpan), Bytes);
}

public sealed record Folder(string Name, Folder[] Folders, DiskFile[] Files,
    long Bytes, long FileCount, int Skipped)
{
    // Nur bei lokalen Auslassungen belegt. Bleibt im Scanprozess.
    internal int[]? DirectSkipped { get; init; }
}

public sealed record RefreshRequest(long Id, string Scope);
public enum RefreshStatus { Complete, Partial, Missing, Unavailable, Failed }
public sealed record RefreshResult(long Id, RefreshStatus Status);

public sealed record Snapshot(Folder Root, bool Scanning, bool Watching, string? Error = null,
    RefreshResult? Refresh = null)
{
    public int ExclusionCount { get; init; }
    public string? ExclusionRevision { get; init; }
    public string? IndexState { get; init; }
    public bool FastNtfs { get; init; }
}
