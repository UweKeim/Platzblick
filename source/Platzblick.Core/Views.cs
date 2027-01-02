using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Platzblick.Core;

public enum Order { Size, Name, Files, Share, Skipped }
public enum SearchKind { All, Files, Folders }

public sealed record Row(string Name, string FullPath, bool IsFolder, long Bytes, long FileCount,
    int Skipped, int Depth, double Fraction, bool Expanded, bool HasChildren, PageInfo? Page = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupParent = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AllocatedTo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsAllocated { get; init; }
    [JsonIgnore] public bool UnknownAllocation => IsAllocated && IsFolder && FileCount == 0 && Skipped > 0;

    [JsonIgnore] public bool IsGroup => GroupParent is not null;
    [JsonIgnore] public string Key => IsGroup ? GroupKey(GroupParent!) : FullPath;

    internal static string GroupKey(string parent) => "\0" + parent;
}

public sealed record PageInfo(string Parent, int Offset, int Total, long OtherBytes, bool FilesOnly)
{
    public const int Limit = 100;
    public int End => Offset + Math.Min(Limit, Total - Offset);
    public bool HasPrevious => Offset > 0;
    public bool HasNext => End < Total;
}

public sealed record View(Row[] Rows, long Matches);

public sealed record FileFilter(string Scope, string Extension = "", long MinimumBytes = 0,
    string? ExactExtension = null);

public static class Views
{
    private const int SearchLimit = 1000;

    public static View Build(Folder root, HashSet<string> expanded, string search, Order order,
        bool descending, CancellationToken token, IReadOnlyDictionary<string, int>? pages = null,
        FileFilter? filter = null, SearchKind kind = SearchKind.All, long groupBelow = 0, string groupName = "")
    {
        token.ThrowIfCancellationRequested();
        return search.Length == 0 && filter == null
            ? BuildTree(root, expanded, order, descending, token, pages, groupBelow, groupName)
            : BuildSearch(root, search, order, descending, token, filter, kind);
    }

    // Nur große, unveränderliche Ordner. Ein neuer Scanstand hat eine eigene Identität.
    // Zeilen, Pfade und Aufklappzustand werden unabhängig davon jedes Mal neu aufgebaut.
    private static readonly ConditionalWeakTable<Folder, LastPages> Recent = new();
    private sealed class LastPages
    {
        public volatile SortedPage? Outer;
        public volatile SortedPage? Inner;
    }

    private sealed record SortedPage(Order Order, bool Descending, long Below, string GroupName,
        int Offset, Entry? Group, Entry[] Children, int PreviousOffset, Entry[]? PreviousChildren);

    private static View BuildTree(Folder root, HashSet<string> expanded, Order order,
        bool descending, CancellationToken token, IReadOnlyDictionary<string, int>? pages,
        long groupBelow, string groupName)
    {
        if (expanded.Comparer != StringComparer.OrdinalIgnoreCase)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in expanded)
            {
                token.ThrowIfCancellationRequested();
                paths.Add(path);
            }
            expanded = paths;
        }

        var comparer = Comparer<Entry>.Create((left, right) =>
        {
            token.ThrowIfCancellationRequested();
            return Compare(left, right, order, descending);
        });
        var rows = new List<Row>();
        var pending = new Stack<TreeLevel>();
        void Open(Folder parent, string path, int depth, Entry? inside = null)
        {
            token.ThrowIfCancellationRequested();
            var recent = parent.Folders.Length + parent.Files.Length >= 8192
                ? Recent.GetValue(parent, static _ => new LastPages()) : null;
            var saved = inside == null ? recent?.Outer : recent?.Inner;
            if (saved != null && (saved.Below != groupBelow || saved.GroupName != groupName)) saved = null;
            var group = saved != null ? saved.Group : inside ?? SmallFiles(parent, groupBelow, groupName, token);
            int hidden = group is { } small ? (int)small.FileCount - 1 : 0;
            int total = inside != null ? (int)inside.Value.FileCount :
                parent.Folders.Length + parent.Files.Length - hidden;
            var key = inside != null ? Row.GroupKey(path) : path;
            int offset = 0;
            if (total > PageInfo.Limit && pages != null && pages.TryGetValue(key, out int requested))
                offset = Math.Clamp(requested, 0, total - 1) / PageInfo.Limit * PageInfo.Limit;
            if (saved != null && (saved.Order != order || saved.Descending != descending)) saved = null;
            Entry[] children;
            if (saved?.Offset == offset)
                children = saved.Children;
            else
            {
                children = saved?.PreviousOffset == offset && saved.PreviousChildren is { } previous
                    ? previous
                    : SelectPage(parent, group, inside != null, groupBelow, comparer, token, offset, total);
                if (recent != null)
                {
                    // Nur das vorige Array übernehmen, damit keine Kette älterer Seiten entsteht.
                    var current = new SortedPage(order, descending, groupBelow, groupName, offset, group, children,
                        saved?.Offset ?? -1, saved?.Children);
                    if (inside == null) recent.Outer = current;
                    else recent.Inner = current;
                }
            }
            if (total > PageInfo.Limit)
            {
                var other = (inside?.Bytes ?? parent.Bytes) - children.Sum(c => c.Bytes);
                var filesOnly = inside != null || (parent.Folders.Length == 0 && group == null);
                var page = new PageInfo(key, offset, total, other, filesOnly);
                // Navigationszeilen haben absichtlich keinen Dateisystempfad.
                rows.Add(new(inside == null ? "" : groupName, "", false, 0, 0, 0, depth, 0, false, false, page));
            }
            pending.Push(new(children, parent, path, depth, 0));
        }

        Open(root, root.Name, 0);
        while (pending.TryPop(out var level))
        {
            for (var index = level.Start; index < level.Children.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = level.Children[index];
                var path = entry.IsGroup ? Row.GroupKey(level.Path) : Path.Join(level.Path, entry.Name);
                var hasChildren = entry.IsGroup || entry.Folder is { } folder &&
                    (folder.Folders.Length != 0 || folder.Files.Length != 0);
                var open = hasChildren && expanded.Contains(path);
                rows.Add(entry.IsGroup
                    ? new(entry.Name, "", false, entry.Bytes, entry.FileCount, 0, level.Depth, entry.Fraction,
                        open, true, GroupParent: level.Path)
                    : entry.CreateRow(path, level.Depth, open, hasChildren));
                if (!open)
                    continue;

                if (index + 1 < level.Children.Length)
                    pending.Push(level with { Start = index + 1 });
                if (entry.IsGroup)
                    Open(level.Parent, level.Path, level.Depth + 1, entry);
                else
                    Open(entry.Folder!, path, level.Depth + 1);
                break;
            }
        }

        token.ThrowIfCancellationRequested();
        return new(rows.ToArray(), rows.Count);
    }

    private static Entry? SmallFiles(Folder folder, long below, string name, CancellationToken token)
    {
        if (below <= 0 || folder.Files.Length < 2) return null;
        long bytes = 0;
        int count = 0;
        foreach (var file in folder.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Bytes >= below) continue;
            bytes += file.Bytes;
            count++;
        }
        return count < 2 ? null : new Entry(new(name, bytes), count, Entry.Share(bytes, folder.Bytes), null);
    }

    private static Entry[] SelectPage(Folder parent, Entry? group, bool inside, long below,
        IComparer<Entry> comparer, CancellationToken token, int offset, int total)
    {
        // Negative Positionen bezeichnen Ordner, int.MinValue die Dateigruppe.
        var bytes = inside ? group!.Value.Bytes : parent.Bytes;
        Entry At(int i) => i == int.MinValue ? group!.Value :
            i < 0 ? new(parent.Folders[~i], bytes) : new(parent.Files[i], bytes);

        IEnumerable<int> Positions()
        {
            if (!inside)
            {
                if (group != null) yield return int.MinValue;
                for (int i = 0; i < parent.Folders.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    yield return ~i;
                }
            }
            for (int i = 0; i < parent.Files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (group == null || (parent.Files[i].Bytes < below) == inside) yield return i;
            }
        }

        int remaining = total - offset;
        int length = Math.Min(remaining, PageInfo.Limit);
        bool fromEnd = remaining < offset + length;
        int keep = fromEnd ? remaining : offset + length;
        try
        {
            if (total <= PageInfo.Limit)
            {
                var entries = new Entry[total];
                int index = 0;
                foreach (var i in Positions()) entries[index++] = At(i);
                Array.Sort(entries, comparer);
                return entries;
            }

            // In der Mitte ist eine Teilsortierung günstiger als eine sehr große Warteschlange.
            if (keep > 4096)
                return Positions().Order(Comparer<int>.Create((a, b) => comparer.Compare(At(a), At(b))))
                    .Skip(offset).Take(length).Select(At).ToArray();

            var selected = new PriorityQueue<int, int>(keep, Comparer<int>.Create((a, b) =>
                fromEnd ? comparer.Compare(At(a), At(b)) : comparer.Compare(At(b), At(a))));
            foreach (var i in Positions())
            {
                if (selected.Count < keep) selected.Enqueue(i, i);
                else selected.EnqueueDequeue(i, i);
            }
            var page = new Entry[length];
            for (int i = 0; i < length; i++)
                page[fromEnd ? i : length - 1 - i] = At(selected.Dequeue());
            return page;
        }
        catch (InvalidOperationException exception) when (exception.InnerException is OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    public static Dictionary<string, int>? LocateFolder(Folder root, string scope, Order order,
        bool descending, CancellationToken token, long groupBelow = 0, string groupName = "") =>
        LocateEntry(root, scope, true, order, descending, token, groupBelow, groupName);

    public static Dictionary<string, int>? LocateEntry(Folder root, string fullPath, bool isFolder,
        Order order, bool descending, CancellationToken token, long groupBelow = 0, string groupName = "")
    {
        token.ThrowIfCancellationRequested();
        var scope = fullPath;
        int nameStart = 0;
        if (!isFolder)
        {
            var last = fullPath.LastIndexOf(Path.DirectorySeparatorChar);
            if (last <= 0 || last == fullPath.Length - 1 || fullPath[last - 1] == Path.DirectorySeparatorChar) return null;
            nameStart = last + 1;
            scope = last == root.Name.Length - 1 && Path.EndsInDirectorySeparator(root.Name)
                ? root.Name : fullPath[..last];
        }

        var pages = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = root.Name;
        var target = FindScope(root, scope, token, (parent, child) =>
        {
            pages.Add(path, PageOffset(parent, new(child, parent.Bytes)));
            path = Path.Join(path, child.Name);
        });
        if (target == null) return null;
        if (isFolder) return pages;

        var name = fullPath.AsSpan(nameStart);
        foreach (var file in target.Files)
        {
            token.ThrowIfCancellationRequested();
            if (!name.SequenceEqual(file.NameSpan)) continue;
            pages.Add(path, PageOffset(target, new(file, target.Bytes)));
            return pages;
        }
        return null;

        int PageOffset(Folder parent, Entry entry)
        {
            bool smallFile = entry.Folder == null && entry.Bytes < groupBelow;
            if (!smallFile && parent.Folders.Length + parent.Files.Length <= PageInfo.Limit) return 0;

            // Die Gruppe und die Datei darin können auf unterschiedlichen Seiten liegen.
            var group = SmallFiles(parent, groupBelow, groupName, token);
            int innerRank = 0;
            var outer = smallFile ? group ?? entry : entry;
            bool inside = outer.IsGroup;
            var inner = inside ? entry with { Fraction = Entry.Share(entry.Bytes, outer.Bytes) } : entry;
            int rank = group is { } small && Compare(small, outer, order, descending) < 0 ? 1 : 0;
            foreach (var folder in parent.Folders)
            {
                token.ThrowIfCancellationRequested();
                if (Compare(new(folder, parent.Bytes), outer, order, descending) < 0) rank++;
            }
            foreach (var file in parent.Files)
            {
                token.ThrowIfCancellationRequested();
                if (group is { } grouped && file.Bytes < groupBelow)
                {
                    if (inside && Compare(new(file, grouped.Bytes), inner, order, descending) < 0) innerRank++;
                }
                else if (Compare(new(file, parent.Bytes), outer, order, descending) < 0) rank++;
            }
            if (inside) pages.Add(Row.GroupKey(path), innerRank / PageInfo.Limit * PageInfo.Limit);
            return rank / PageInfo.Limit * PageInfo.Limit;
        }
    }

    internal static Folder? FindScope(Folder root, string scope, CancellationToken token,
        Action<Folder, Folder>? visit = null)
    {
        if (scope == root.Name) return root;
        var prefix = Path.EndsInDirectorySeparator(root.Name) ? root.Name : root.Name + Path.DirectorySeparatorChar;
        if (!scope.StartsWith(prefix, StringComparison.Ordinal)) return null;

        var relative = scope.AsSpan(prefix.Length);
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            Folder? next = null;
            foreach (var child in root.Folders)
            {
                token.ThrowIfCancellationRequested();
                if (!relative[part].SequenceEqual(child.Name)) continue;
                next = child;
                break;
            }
            if (next == null) return null;
            visit?.Invoke(root, next);
            root = next;
        }
        // Wie beim Scan beginnt die Pfadauflösung mit einem absoluten Namen.
        return root with { Name = scope };
    }

    private static View BuildSearch(Folder root, string search, Order order, bool descending,
        CancellationToken token, FileFilter? filter, SearchKind kind)
    {
        var extension = "";
        if (filter != null)
        {
            if (filter.MinimumBytes < 0 || FindScope(root, filter.Scope, token) is not { } branch)
                return new([], 0);
            root = branch;
            kind = SearchKind.Files;
            extension = filter.Extension.Trim();
            if (extension.Length != 0 && !extension.StartsWith('.')) extension = "." + extension;
        }

        // Der schlechteste Treffer steht vorn und kann bei einem besseren sofort entfallen.
        var comparer = Comparer<SearchMatch>.Create((left, right) =>
        {
            var orderResult = Compare(right.Entry, left.Entry, order, descending);
            return orderResult == 0 ? right.Sequence.CompareTo(left.Sequence) : orderResult;
        });
        var selected = new PriorityQueue<(SearchLevel Level, string? Leaf), SearchMatch>(SearchLimit, comparer);
        long matches = 0;

        void Keep(Entry entry, SearchLevel parent, string? leaf = null)
        {
            var match = new SearchMatch(entry, matches++);
            if (selected.Count < SearchLimit)
                selected.Enqueue((parent, leaf), match);
            else
                selected.EnqueueDequeue((parent, leaf), match);
        }

        void ReadFiles(Folder folder, SearchLevel parent, string? leaf)
        {
            if (kind == SearchKind.Folders) return;
            foreach (var file in folder.Files)
            {
                token.ThrowIfCancellationRequested();
                if (filter != null && (file.Bytes < filter.MinimumBytes ||
                    (filter.ExactExtension is { } exact
                        ? !FileTypes.Extension(file.NameSpan).Equals(exact, StringComparison.OrdinalIgnoreCase)
                        : extension.Length != 0 && !file.NameSpan.EndsWith(extension, StringComparison.OrdinalIgnoreCase))))
                    continue;
                if (search.Length == 0 || file.NameSpan.Contains(search, StringComparison.OrdinalIgnoreCase))
                    Keep(new(file, folder.Bytes), parent, leaf);
            }
        }

        SearchLevel? level = new(root, null);
        while (level is not null)
        {
            token.ThrowIfCancellationRequested();
            var folder = level.Folder;
            if (level.NextFolder == 0) ReadFiles(folder, level, null);

            if (level.NextFolder == folder.Folders.Length)
            {
                level = level.Parent;
                continue;
            }

            var child = folder.Folders[level.NextFolder++];
            if (kind != SearchKind.Files && child.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                Keep(new(child, folder.Bytes), level);
            // Ohne Unterordner genügt der Name im Treffer. Es gibt keine Ebene zum Zurückkehren.
            if (child.Folders.Length == 0) ReadFiles(child, level, child.Name);
            else level = new(child, level);
        }

        var rows = new Row[selected.Count];
        for (var index = rows.Length - 1; selected.TryDequeue(out var parent, out var match); index--)
        {
            token.ThrowIfCancellationRequested();
            var path = ResolvePath(parent.Level, parent.Leaf, match.Entry.Name, token);
            rows[index] = match.Entry.CreateRow(path, 0, false, false);
        }
        token.ThrowIfCancellationRequested();
        return new(rows, matches);
    }

    private static string ResolvePath(SearchLevel parent, string? leaf, string name, CancellationToken token)
    {
        var parts = new string[parent.Depth + (leaf == null ? 2 : 3)];
        if (leaf != null) parts[^2] = leaf;
        parts[^1] = name;
        for (SearchLevel? level = parent; level is not null; level = level.Parent)
        {
            token.ThrowIfCancellationRequested();
            parts[level.Depth] = level.Folder.Name;
        }
        return Path.Join(parts);
    }

    private static int Compare(Entry left, Entry right, Order order, bool descending)
    {
        var result = order switch
        {
            Order.Size => left.Bytes.CompareTo(right.Bytes),
            Order.Files => left.FileCount.CompareTo(right.FileCount),
            Order.Share => left.Fraction.CompareTo(right.Fraction),
            Order.Skipped => left.Skipped.CompareTo(right.Skipped),
            _ => left.Item.NameSpan.CompareTo(right.Item.NameSpan, StringComparison.OrdinalIgnoreCase)
        };
        if (result != 0)
            return descending ? -Math.Sign(result) : result;

        result = left.Item.NameSpan.CompareTo(right.Item.NameSpan, StringComparison.OrdinalIgnoreCase);
        if (result != 0)
            return result;

        result = left.Item.NameSpan.SequenceCompareTo(right.Item.NameSpan);
        if (result == 0) return left.IsGroup.CompareTo(right.IsGroup);
        return order == Order.Name && descending ? -Math.Sign(result) : result;
    }

    private readonly record struct TreeLevel(Entry[] Children, Folder Parent, string Path, int Depth, int Start);

    private sealed class SearchLevel(Folder folder, SearchLevel? parent)
    {
        public Folder Folder { get; } = folder;
        public SearchLevel? Parent { get; } = parent;
        public int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
        public int NextFolder { get; set; }
    }

    private readonly record struct SearchMatch(Entry Entry, long Sequence);

    private readonly record struct Entry(DiskFile Item, long FileCount, double Fraction, Folder? Folder)
    {
        public Entry(Folder folder, long parentBytes)
            : this(new(folder.Name, folder.Bytes), folder.FileCount, Share(folder.Bytes, parentBytes), folder) { }

        public Entry(DiskFile file, long parentBytes)
            : this(file, 1, Share(file.Bytes, parentBytes), null) { }

        public string Name => Item.Name;
        public long Bytes => Item.Bytes;
        public bool IsGroup => Folder == null && FileCount > 1;
        public int Skipped => Folder?.Skipped ?? 0;

        public Row CreateRow(string path, int depth, bool expanded, bool hasChildren) =>
            new(Name, path, Folder is not null, Bytes, FileCount, Skipped,
                depth, Fraction, expanded, hasChildren);

        public static double Share(long bytes, long parentBytes) =>
            parentBytes > 0 ? Math.Clamp((double)bytes / parentBytes, 0, 1) : 0;
    }
}
