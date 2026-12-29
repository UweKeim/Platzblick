using System.Globalization;
using Platzblick.Core;

namespace Platzblick;

internal readonly record struct ColumnSpec(Order Key, bool Visible = true, int Width = 0)
{
    internal static ColumnSpec[] Defaults => [new(Order.Size), new(Order.Share), new(Order.Files), new(Order.Skipped, false)];
    internal const int Maximum = 480;
    internal int Minimum => Key switch { Order.Skipped => 144, Order.Share => 94, _ => 104 };
    internal int Preferred(double available) => Width != 0 ? Width : Key switch
    {
        Order.Share => (int)Math.Clamp(Math.Round(available * .23), 144, 320),
        Order.Skipped => 152,
        Order.Files => 118,
        _ => 117
    };

    // Optional fourth line of the profile. Keep the three independent display preferences on invalid input.
    internal static string? Encode(ColumnSpec[] columns) => columns.SequenceEqual(Defaults) ? null :
        string.Join('|', columns.Select(c => $"{(c.Visible ? "" : "!")}{c.Key}={c.Width.ToString(CultureInfo.InvariantCulture)}"));

    internal static ColumnSpec[] Decode(string? text)
    {
        var result = Defaults;
        if (text is not { Length: > 0 and <= 128 }) return result;
        var entries = text.Split('|');
        if (entries.Length != result.Length) return result;
        for (int i = 0; i < entries.Length; i++)
        {
            bool visible = !entries[i].StartsWith('!');
            var pair = entries[i][(visible ? 0 : 1)..].Split('=');
            if (pair.Length != 2 || !Enum.TryParse<Order>(pair[0], out var key) || key.ToString() != pair[0] ||
                key is not (Order.Size or Order.Share or Order.Files or Order.Skipped) ||
                !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out int width)) return Defaults;
            var column = new ColumnSpec(key, visible, width);
            if (width > Maximum || width != 0 && width < column.Minimum ||
                result.Take(i).Any(c => c.Key == key)) return Defaults;
            result[i] = column;
        }
        return result;
    }

    // Widths in device-independent units. Never write temporary reductions back to the profile.
    internal static int[] Fit(ColumnSpec[] columns, double available)
    {
        int remaining = Math.Max(0, (int)available - Math.Clamp((int)(available * .43), 205, 310));
        remaining = Math.Max(remaining, Math.Clamp((int)available - 176, 0, 144));
        var widths = new int[columns.Length];
        for (int i = 0; i < columns.Length; i++)
        {
            if (!columns[i].Visible) continue;
            if (remaining < columns[i].Minimum) break;
            widths[i] = columns[i].Minimum;
            remaining -= widths[i];
        }
        foreach (var i in Enumerable.Range(0, columns.Length).OrderBy(i => columns[i].Key == Order.Share))
        {
            if (widths[i] == 0) continue;
            int extra = Math.Min(remaining, columns[i].Preferred(available) - widths[i]);
            widths[i] += extra;
            remaining -= extra;
        }
        return widths;
    }
}
