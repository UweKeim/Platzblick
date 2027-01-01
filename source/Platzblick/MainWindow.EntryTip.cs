using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    // Nur der gerade sichtbare Hinweis benötigt Zeitangaben. Beim Recycling einer
    // Zeile darf die Antwort für den alten Pfad nicht am neuen Eintrag stehen.
    async void EntryTipOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ToolTip { PlacementTarget: FrameworkElement { DataContext: Row row } host } tip) return;
        var session = scan;
        var card = EntryCard(row, out var times);
        tip.Content = card;
        host.DataContextChanged += Recycled;
        host.Unloaded += Unloaded;
        tip.Closed += ClosedTip;

        void Recycled(object s, DependencyPropertyChangedEventArgs args)
        {
            if (args.NewValue is not Row current || current != row) tip.IsOpen = false;
        }
        void Unloaded(object s, RoutedEventArgs args) => tip.IsOpen = false;
        void ClosedTip(object s, RoutedEventArgs args)
        {
            host.DataContextChanged -= Recycled;
            host.Unloaded -= Unloaded;
            tip.Closed -= ClosedTip;
            tip.Content = null;
        }

        if (row.IsGroup || row.Page != null) return;
        var result = session == null ? null : await session.ReadTimesAsync(row.FullPath);
        if (closed || scan != session || !tip.IsOpen || tip.Content != card ||
            host.DataContext is not Row shown || shown != row) return;
        ShowTimes(times, result);
    }

    internal Border EntryCard(Row row, out Grid times)
    {
        Brush BrushFor(string key) => (Brush)Resources[key];
        var stack = new StackPanel();
        var card = new Border
        {
            Child = stack, CornerRadius = new(7), BorderThickness = new(1),
            BorderBrush = BrushFor("Line"), Background = BrushFor("Bar"),
            Padding = new(14, 10, 14, 11), FlowDirection = FlowDirection,
            LayoutTransform = new ScaleTransform(Scale.ScaleX, Scale.ScaleY),
            MaxWidth = Math.Min(500, Math.Max(300, (ActualWidth - 40) / Scale.ScaleX))
        };
        TextBlock Line(string text, string color, double space = 0)
        {
            var line = new TextBlock
            {
                Text = text, Foreground = BrushFor(color), TextWrapping = TextWrapping.Wrap,
                Margin = new(0, space, 0, 0)
            };
            stack.Children.Add(line);
            return line;
        }
        times = new Grid();
        if (row.IsGroup || row.Page != null)
        {
            Line((string)new Display().Convert(row, typeof(string), "range", Display.Culture), "Ink");
            return card;
        }
        var title = Line(Display.FileLabel(row.Name), "Ink");
        title.FontWeight = FontWeights.SemiBold;
        title.FlowDirection = FlowDirection.LeftToRight;
        var path = Line(Display.FileLabel(row.FullPath), "Muted", 2);
        path.FlowDirection = FlowDirection.LeftToRight;
        path.FontSize = 13;
        var size = row.UnknownAllocation ? "—" : Display.Size(row.Bytes);
        if (row.Bytes >= 1024) size += "  (" + T("TipBytes", row.Bytes) + ")";
        if (row.IsFolder) size += "   ·   " + Display.Files(row.FileCount);
        Line(size, "Focus", 7).FlowDirection = FlowDirection.LeftToRight;
        if (row.IsAllocated) Line(T("DiskSpace"), "Muted", 2);
        if (Display.AllocationHint(row) is { } hint) Line(hint, "Muted", 5);
        if (Display.Protection(row) is { } reason) Line(reason, "Caution", 5);
        if (row.Skipped > 0) Line(T("Ignored", row.Skipped), "Caution", 5);

        stack.Children.Add(new Border { Background = BrushFor("Line"), Height = 1, Margin = new(0, 9, 0, 6) });
        times.Children.Add(new TextBlock { Text = T("TipReading"), Foreground = BrushFor("Muted") });
        stack.Children.Add(times);
        return card;
    }

    internal void ShowTimes(Grid times, EntryTimes? result)
    {
        times.Children.Clear();
        if (result == null || result is { ModifiedUtc: null, CreatedUtc: null, AccessedUtc: null })
        {
            times.Children.Add(new TextBlock { Text = T("TipUnavailable"), Foreground = (Brush)Resources["Muted"] });
            return;
        }
        times.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        times.ColumnDefinitions.Add(new());
        void Add(string key, DateTime? utc)
        {
            var line = times.RowDefinitions.Count;
            times.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = new TextBlock { Text = T(key), Foreground = (Brush)Resources["Muted"], Margin = new(0, 2, 20, 2) };
            var value = new TextBlock
            {
                Text = utc?.ToLocalTime().ToString("G", Display.Culture) ?? "—",
                Foreground = (Brush)Resources["Ink"], Margin = new(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetRow(label, line);
            Grid.SetRow(value, line);
            Grid.SetColumn(value, 1);
            times.Children.Add(label);
            times.Children.Add(value);
        }
        Add("TipModified", result.ModifiedUtc);
        Add("TipCreated", result.CreatedUtc);
        Add("TipAccessed", result.AccessedUtc);
    }
}
