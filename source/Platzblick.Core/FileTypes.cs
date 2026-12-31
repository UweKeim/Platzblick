namespace Platzblick.Core;

public sealed record TypeRequest(string Scope, Order Sort = Order.Size, bool Descending = true, int Offset = 0);
public sealed record TypeRow(string Extension, long Bytes, long FileCount, double Fraction);
public sealed record TypePage(TypeRow[] Rows, int Offset, int Total, long Bytes, long FileCount,
    int Skipped, bool Missing, long OtherBytes, long OtherFiles);

public static class FileTypes
{
    private const int GroupLimit = 4096;
    private const int CharacterLimit = 128 * 1024;
    private const int ExtensionLimit = 255;

    private sealed class Totals
    {
        public long Bytes;
        public long Files;
    }

    internal static ReadOnlySpan<char> Extension(ReadOnlySpan<char> name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[dot..] : default;
    }

    private static bool CanStore(ReadOnlySpan<char> extension, int remaining)
    {
        if (extension.Length > remaining || extension.Length > ExtensionLimit) return false;
        // JSON ersetzt einzelne Surrogate. Damit würde die Rücksuche eine andere Endung treffen.
        for (int i = 0; i < extension.Length; i++)
        {
            if (!char.IsSurrogate(extension[i])) continue;
            if (i + 1 == extension.Length || !char.IsSurrogatePair(extension[i], extension[i + 1])) return false;
            i++;
        }
        return true;
    }

    public static TypePage Build(Folder root, TypeRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Views.FindScope(root, request.Scope, token) is not { } branch)
            return new([], 0, 0, 0, 0, 0, true, 0, 0);

        var groups = new Dictionary<string, Totals>(StringComparer.OrdinalIgnoreCase);
        var lookup = groups.GetAlternateLookup<ReadOnlySpan<char>>();
        var other = new Totals();
        int remaining = CharacterLimit;
        var stack = new Stack<(Folder Folder, int Next)>();
        stack.Push((branch, 0));
        while (stack.TryPop(out var level))
        {
            token.ThrowIfCancellationRequested();
            var folder = level.Folder;
            if (level.Next < folder.Folders.Length)
            {
                if (level.Next + 1 < folder.Folders.Length)
                    stack.Push((folder, level.Next + 1));
                stack.Push((folder.Folders[level.Next], 0));
            }
            if (level.Next != 0) continue;

            foreach (var file in folder.Files)
            {
                token.ThrowIfCancellationRequested();
                var extension = Extension(file.NameSpan);
                if (!lookup.TryGetValue(extension, out var totals))
                {
                    if (groups.Count == GroupLimit || !CanStore(extension, remaining))
                        totals = other;
                    else
                    {
                        remaining -= extension.Length;
                        totals = new Totals();
                        lookup.TryAdd(extension, totals);
                    }
                }
                totals.Bytes += file.Bytes;
                totals.Files++;
            }
        }

        int offset = Math.Clamp(request.Offset, 0, Math.Max(0, groups.Count - 1)) / PageInfo.Limit * PageInfo.Limit;
        var rows = groups.Select(pair =>
        {
            // Unicode-Kleinschreibung muss dieselbe Gruppe im exakten Filter treffen.
            var lower = pair.Key.ToLowerInvariant();
            var key = lower.Equals(pair.Key, StringComparison.OrdinalIgnoreCase) ? lower : pair.Key;
            var totals = pair.Value;
            return new TypeRow(key, totals.Bytes, totals.Files, branch.Bytes > 0 ? (double)totals.Bytes / branch.Bytes : 0);
        });
        var comparer = Comparer<TypeRow>.Create((left, right) =>
        {
            int value = request.Sort switch
            {
                Order.Name => StringComparer.OrdinalIgnoreCase.Compare(left.Extension, right.Extension),
                Order.Files => left.FileCount.CompareTo(right.FileCount),
                _ => left.Bytes.CompareTo(right.Bytes) // Gleicher Nenner für alle Anteile.
            };
            return value == 0 ? StringComparer.OrdinalIgnoreCase.Compare(left.Extension, right.Extension)
                : request.Descending ? -value : value;
        });
        var page = rows.Order(comparer).Skip(offset).Take(PageInfo.Limit).ToArray();
        token.ThrowIfCancellationRequested();
        return new(page, offset, groups.Count, branch.Bytes, branch.FileCount, branch.Skipped,
            false, other.Bytes, other.Files);
    }
}
