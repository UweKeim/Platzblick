namespace Platzblick.Core;

public sealed record CompareRequest(long Id, string Scope, int Offset = 0, bool Descending = true);

public enum CompareIssue { None, Scanning, Offline, Missing, TooLarge }

public sealed record ChangeRow(string Name, long? Before, long? Now, bool IsFiles, bool IsNew, bool IsRemoved)
{
    public long? Change => Now - Before;
}

public sealed record ComparePage(DateTimeOffset Started, long? Change, int Offset, int Total,
    ChangeRow[] Rows, CompareIssue Issue, bool Incomplete);

public sealed class FolderComparison
{
    private const int FolderLimit = 100_000;
    private Baseline? _start;

    private sealed record Baseline(long Id, string Scope, DateTimeOffset Started, Level Values);

    // Nur Namen und Größen behalten. Selbst ein einzelner Ordnerverweis könnte einen alten Teilbaum festhalten.
    private sealed record Level(Dictionary<string, long?> Sizes, long? Total, bool DirectComplete)
    {
        public long? Absent => DirectComplete ? 0 : null;

        public static Level Read(Folder parent, CancellationToken token)
        {
            var sizes = new Dictionary<string, long?>(parent.Folders.Length + 1, StringComparer.Ordinal);
            long directBytes = parent.Bytes;
            long directSkipped = parent.Skipped;
            bool complete = parent.Skipped == 0 && parent.Bytes >= 0;
            foreach (var child in parent.Folders)
            {
                token.ThrowIfCancellationRequested();
                bool known = child.Skipped == 0 && child.Bytes >= 0;
                sizes.Add(child.Name, known ? child.Bytes : null);
                complete &= known;
                directBytes -= child.Bytes;
                directSkipped -= child.Skipped;
            }

            // Die Scansummen enthalten alle Unterordner. Die Dateiliste selbst kann Millionen Einträge haben.
            bool directComplete = directSkipped == 0 && directBytes >= 0;
            if (parent.Files.Length != 0)
                sizes.Add("", directComplete ? directBytes : null);
            return new(sizes, complete && directComplete ? parent.Bytes : null, directComplete);
        }
    }

    public ComparePage Build(Snapshot state, CompareRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_start?.Id != request.Id || _start.Scope != request.Scope)
            _start = null;

        ComparePage Unavailable(CompareIssue issue) =>
            new(_start?.Started ?? default, null, 0, 0, [], issue, true);

        if (state.Error == "PathMissing") return Unavailable(CompareIssue.Missing);
        if (!state.Watching || state.Error != null) return Unavailable(CompareIssue.Offline);
        if (state.Scanning) return Unavailable(CompareIssue.Scanning);
        if (Views.FindScope(state.Root, request.Scope, token) is not { } folder)
            return Unavailable(CompareIssue.Missing);
        if (folder.Folders.Length > FolderLimit) return Unavailable(CompareIssue.TooLarge);

        // Ein neuer Sortierwunsch darf den ersten gültigen Stand nicht verschieben.
        var now = Level.Read(folder, _start == null ? CancellationToken.None : token);
        _start ??= new(request.Id, request.Scope, DateTimeOffset.Now, now);
        var before = _start.Values;
        var rows = new List<ChangeRow>(Math.Max(before.Sizes.Count, now.Sizes.Count));
        foreach (var (name, bytes) in now.Sizes)
        {
            token.ThrowIfCancellationRequested();
            bool found = before.Sizes.TryGetValue(name, out var old);
            rows.Add(new(name, found ? old : before.Absent, bytes, name.Length == 0,
                !found && before.DirectComplete, false));
        }
        foreach (var (name, bytes) in before.Sizes)
        {
            token.ThrowIfCancellationRequested();
            if (!now.Sizes.ContainsKey(name))
                rows.Add(new(name, bytes, now.Absent, name.Length == 0, false, now.DirectComplete));
        }

        int offset = Math.Clamp(request.Offset, 0, Math.Max(0, rows.Count - 1)) / PageInfo.Limit * PageInfo.Limit;
        var comparer = Comparer<ChangeRow>.Create((left, right) =>
        {
            token.ThrowIfCancellationRequested();
            if (left.Change.HasValue != right.Change.HasValue)
                return left.Change.HasValue ? -1 : 1;
            int order = Nullable.Compare(left.Change, right.Change);
            if (order != 0) return request.Descending ? -order : order;
            order = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
            return order != 0 ? order : StringComparer.Ordinal.Compare(left.Name, right.Name);
        });
        try
        {
            var page = rows.Order(comparer).Skip(offset).Take(PageInfo.Limit).ToArray();
            token.ThrowIfCancellationRequested();
            long? change = now.Total - before.Total;
            return new(_start.Started, change, offset, rows.Count, page, CompareIssue.None, change == null);
        }
        catch (InvalidOperationException exception) when (exception.InnerException is OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
    }
}
