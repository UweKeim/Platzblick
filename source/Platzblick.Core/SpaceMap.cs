using System.Text.Json.Serialization;

namespace Platzblick.Core;

public sealed record MapItem(string Name, long Bytes, bool IsFolder, long Count = 1)
{
    [JsonIgnore]
    public bool IsOther => Name.Length == 0;
}

public readonly record struct MapArea(double X, double Y, double Width, double Height);

public sealed record SpaceMap(MapItem[] Items, long Bytes, int Skipped, bool Missing)
{
    private const int ItemLimit = 12;

    public static SpaceMap Build(Folder root, string scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Views.FindScope(root, scope, token) is not { } branch)
            return new([], 0, 0, true);

        var largest = new (DiskFile Entry, bool IsFolder)[ItemLimit];
        long total = 0;
        long count = 0;
        int selected = 0;
        foreach (var folder in branch.Folders)
            Include(new(folder.Name, folder.Bytes), true);
        foreach (var file in branch.Files)
            Include(file, false);

        var items = new MapItem[selected + (count > selected ? 1 : 0)];
        long remaining = total;
        for (int i = 0; i < selected; i++)
        {
            var (entry, isFolder) = largest[i];
            items[i] = new(entry.Name, entry.Bytes, isFolder);
            remaining -= entry.Bytes;
        }
        if (count > selected)
            items[^1] = new("", remaining, false, count - selected);

        token.ThrowIfCancellationRequested();
        return new(items, total, branch.Skipped, false);

        void Include(DiskFile file, bool isFolder)
        {
            token.ThrowIfCancellationRequested();
            if (file.Bytes <= 0) return;

            total += file.Bytes;
            count++;
            var item = (file, isFolder);
            int position = selected;
            if (position == ItemLimit)
            {
                position--;
                if (Compare(item, largest[position]) >= 0) return;
            }
            else
                selected++;

            while (position > 0 && Compare(item, largest[position - 1]) < 0)
            {
                largest[position] = largest[position - 1];
                position--;
            }
            largest[position] = item;
        }
    }

    private static int Compare((DiskFile Entry, bool IsFolder) left,
        (DiskFile Entry, bool IsFolder) right)
    {
        int comparison = right.Entry.Bytes.CompareTo(left.Entry.Bytes);
        if (comparison == 0) comparison = left.Entry.NameSpan.CompareTo(right.Entry.NameSpan, StringComparison.OrdinalIgnoreCase);
        if (comparison == 0) comparison = left.Entry.NameSpan.SequenceCompareTo(right.Entry.NameSpan);
        return comparison == 0 ? right.IsFolder.CompareTo(left.IsFolder) : comparison;
    }

    public MapArea[] Layout(double width, double height)
    {
        var areas = new MapArea[Items.Length];
        if (Items.Length == 0 || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return areas;

        var order = Enumerable.Range(0, Items.Length).OrderByDescending(i => Items[i].Bytes).ToArray();
        Split(0, order.Length, Bytes, 0, 0, width, height);
        return areas;

        void Split(int start, int end, long total, double left, double top, double right, double bottom)
        {
            if (end - start == 1)
            {
                areas[order[start]] = new(left, top, Extent(left, right), Extent(top, bottom));
                return;
            }

            // Teile die Gewichte möglichst gleichmäßig und schneide quer zur längeren Seite.
            int middle = start + 1;
            long first = Items[order[start]].Bytes;
            while (middle < end - 1)
            {
                long next = Items[order[middle]].Bytes;
                if (first > total - first - next) break;
                first += next;
                middle++;
            }

            long second = total - first;
            double fraction = (double)Math.Min(first, second) / total;
            // Kleine Einträge liegen nahe am Ursprung, wo auch sehr kleine Abstände darstellbar sind.
            if (right - left >= bottom - top)
            {
                double cut = Cut(left, right);
                Split(middle, end, second, left, top, cut, bottom);
                Split(start, middle, first, cut, top, right, bottom);
            }
            else
            {
                double cut = Cut(top, bottom);
                Split(middle, end, second, left, top, right, cut);
                Split(start, middle, first, left, cut, right, bottom);
            }

            // Vom Rand der kleineren Teilfläche rechnen, damit die Division nicht auf eins rundet.
            double Cut(double from, double to) => second <= first
                ? from + (to - from) * fraction
                : to - (to - from) * fraction;
        }

        static double Extent(double start, double end)
        {
            double length = end - start;
            // Das rekonstruierte Ende darf durch Rundung nicht in den Nachbarn hineinragen.
            return start + length > end ? Math.BitDecrement(length) : length;
        }
    }
}
