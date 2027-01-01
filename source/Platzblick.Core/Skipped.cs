namespace Platzblick.Core;

public enum SkipReason { Offline, Link, Denied, Missing, Other, Excluded }
public sealed record SkippedRow(string Path, SkipReason Reason, int Count);

public sealed record SkippedReport(SkippedRow[] Rows, int Total, bool Truncated)
{
    public static SkippedReport Build(Folder root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (root.Skipped == 0) return new([], 0, false);

        var rows = new List<SkippedRow>();
        int remaining = 64 * 1024, shown = 0;
        // Nur den aktuellen Zweig halten, vollständige Pfade erst für die Ausgabe bilden.
        var stack = new Stack<(Folder Folder, int Next)>();
        stack.Push((root, 0));
        while (stack.TryPop(out var level))
        {
            token.ThrowIfCancellationRequested();
            var folder = level.Folder;
            if (level.Next == 0 && folder.DirectSkipped is { } counts)
            {
                var path = stack.Count == 0 ? root.Name :
                    Path.Join(stack.Reverse().Select(p => p.Folder.Name).Append(folder.Name).ToArray());
                for (int i = 0; i < counts.Length; i++)
                {
                    if (counts[i] == 0) continue;
                    if (rows.Count == 100 || path.Length > remaining)
                        return new(rows.ToArray(), root.Skipped, true);
                    rows.Add(new(path, (SkipReason)i, counts[i]));
                    remaining -= path.Length;
                    shown += counts[i];
                }
                if (shown == root.Skipped) break;
            }
            for (int i = level.Next; i < folder.Folders.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var child = folder.Folders[i];
                if (child.Skipped == 0) continue;
                stack.Push((folder, i + 1));
                stack.Push((child, 0));
                break;
            }
        }
        return new(rows.ToArray(), root.Skipped, shown < root.Skipped);
    }
}
