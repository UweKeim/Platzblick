namespace Platzblick.Core;

// Once published, a snapshot and all arrays it references are immutable.
public readonly record struct DiskFile(string Name, long Bytes);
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
    RefreshResult? Refresh = null);
