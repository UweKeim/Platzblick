namespace Platzblick.Core;

// Once published, a snapshot and all arrays it references are immutable.
public readonly record struct DiskFile(string Name, long Bytes);
public sealed record Folder(string Name, Folder[] Folders, DiskFile[] Files,
    long Bytes, long FileCount, int Skipped);
public sealed record Snapshot(Folder Root, bool Scanning, bool Watching, string? Error = null);
