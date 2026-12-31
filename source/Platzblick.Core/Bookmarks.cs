namespace Platzblick.Core;

public sealed record TreeTarget(string Path, bool IsFolder);

public sealed record BookmarkRow(TreeTarget Target, long? Bytes, bool IncludedInParent, bool Incomplete);

public sealed record BookmarkReport(BookmarkRow[] Rows, long Bytes)
{
    public const int Limit = 200;

    public static BookmarkReport Build(Folder root, TreeTarget[] targets, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<BookmarkRow>(Math.Min(targets.Length, Limit));
        var seen = new HashSet<TreeTarget>();
        var folders = new List<string>();
        var filesByFolder = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        char separator = Path.DirectorySeparatorChar;
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(target)) continue;

            int index = rows.Count;
            var row = new BookmarkRow(target, null, false, false);
            var path = target.Path;
            if (target.IsFolder)
            {
                if (Views.FindScope(root, path, token) is { } folder)
                {
                    row = row with { Bytes = folder.Bytes, Incomplete = folder.Skipped > 0 };
                    folders.Add(path);
                }
            }
            else
            {
                int last = path.LastIndexOf(separator);
                if (last > 0 && last < path.Length - 1 && path[last - 1] != separator)
                {
                    var parent = last == root.Name.Length - 1 && Path.EndsInDirectorySeparator(root.Name)
                        ? path[..(last + 1)] : path[..last];
                    if (!filesByFolder.TryGetValue(parent, out var names))
                        filesByFolder.Add(parent, names = new(StringComparer.Ordinal));
                    names.Add(path[(last + 1)..], index);
                }
            }

            rows.Add(row);
            if (rows.Count == Limit) break;
        }

        foreach (var (parent, names) in filesByFolder)
        {
            token.ThrowIfCancellationRequested();
            if (Views.FindScope(root, parent, token) is not { } folder) continue;

            var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();
            foreach (var file in folder.Files)
            {
                token.ThrowIfCancellationRequested();
                if (!lookup.Remove(file.NameSpan, out _, out int index)) continue;
                rows[index] = rows[index] with { Bytes = file.Bytes };
                if (names.Count == 0) break;
            }
        }

        long bytes = 0;
        for (int index = 0; index < rows.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[index];
            if (row.Bytes is not { } size) continue;
            var path = row.Target.Path;
            bool included = false;
            foreach (var folder in folders)
            {
                if (path.Length <= folder.Length ||
                    (path[folder.Length] != separator && !Path.EndsInDirectorySeparator(folder)) ||
                    !path.StartsWith(folder, StringComparison.Ordinal)) continue;
                included = true;
                break;
            }

            if (included)
                rows[index] = row with { IncludedInParent = true };
            else
                bytes += size;
        }

        token.ThrowIfCancellationRequested();
        return new(rows.ToArray(), bytes);
    }
}
