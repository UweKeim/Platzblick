using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    string? mapRoot, mapScope;
    SpaceMap? mapData;
    bool mapList;
    MapText MapLabels => (MapText)MapDetails.Resources["MapText"];

    TreeTarget? SelectedMapTarget => mapScope != null && MapRows.SelectedItem is MapItem { IsOther: false } item
        ? new(Path.Join(mapScope, item.Name), item.IsFolder) : null;

    void MapClick(object sender, RoutedEventArgs e)
    {
        if (Current != null) ShowMap(Current.Root.Name);
    }

    void ShowMap(string scope)
    {
        if (folderOverview || scan == null || Current == null || !Browser.IsVisible || fileFilter != null || installing || moving ||
            draft != null || resizing != null || RecyclePanel.IsVisible) return;
        previousList = new(Search.Text, Rows.SelectedItem as Row, scroll?.VerticalOffset ?? 0);
        mapRoot = scope;
        mapList = false;
        Browser.Visibility = Visibility.Hidden;
        MapDetails.Visibility = Visibility.Visible;
        selection = null;
        ClearResults();
        Skipped.Text = "";
        ChangeMapFolder(scope);
    }

    void ChangeMapFolder(string path)
    {
        mapScope = path;
        MapPath.Text = Display.FileLabel(path);
        MapUp.IsEnabled = path != mapRoot;
        MapUp.Visibility = path == mapRoot ? Visibility.Collapsed : Visibility.Visible;
        RenderMap(null);
        MapBack.Focus();
        RequestView();
    }

    void ClearMap()
    {
        if (mapScope == null) return;
        mapRoot = mapScope = null;
        MapPath.Text = "";
        mapData = MapLabels.Page = null;
        MapRows.ItemsSource = null;
        MapChart.Children.Clear();
        MapDetails.Visibility = Visibility.Collapsed;
        if (!Details.IsVisible) Browser.Visibility = Visibility.Visible;
    }

    void MapBackClick(object sender, RoutedEventArgs e)
    {
        if (mapScope == null || installing) return;
        ClearMap();
        if (!Map.Focus()) Restart.Focus();
        RequestView();
    }

    void MapUpClick(object sender, RoutedEventArgs e)
    {
        if (!installing && mapScope != null && mapScope != mapRoot && Path.GetDirectoryName(mapScope) is { } parent)
            ChangeMapFolder(parent);
    }

    void MapOpenClick(object sender, RoutedEventArgs e)
    {
        if (MapDetails.IsVisible && MapOpen.IsEnabled && SelectedMapTarget is { IsFolder: true } target)
            ChangeMapFolder(target.Path);
    }

    void MapJumpClick(object sender, RoutedEventArgs e)
    {
        if (!MapDetails.IsVisible || !MapJump.IsEnabled || SelectedMapTarget is not { } target) return;
        RequestView(locate: target);
        UpdateMapActions();
    }

    void MapKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (!e.IsRepeat && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control || !MapOpen.IsEnabled) MapJumpClick(sender, e);
            else MapOpenClick(sender, e);
        }
        e.Handled = true;
    }

    void MapDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || MapRows.SelectedItem is not MapItem item) return;
        if (sender is Button tile ? !ReferenceEquals(tile.Tag, item) :
            ItemsControl.ContainerFromElement(MapRows, (DependencyObject)e.OriginalSource) is not ListBoxItem { IsSelected: true }) return;
        if (MapOpen.IsEnabled) MapOpenClick(sender, e);
        else MapJumpClick(sender, e);
        e.Handled = true;
    }

    void MapSwitchClick(object sender, RoutedEventArgs e)
    {
        mapList = !mapList;
        FitMap();
        if (mapList)
        {
            MapRows.UpdateLayout();
            if (MapRows.SelectedItem != null) MapRows.ScrollIntoView(MapRows.SelectedItem);
            MapRows.Focus();
        }
    }

    void FitMap()
    {
        double width = ActualWidth / Scale.ScaleX;
        bool narrow = width < 680;
        MapSwitch.Visibility = narrow && mapData is { Items.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        MapSwitch.Content = T(mapList ? "MapChart" : "MapList");
        MapChart.Visibility = narrow && mapList ? Visibility.Collapsed : Visibility.Visible;
        MapRows.Visibility = narrow && !mapList ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(MapRows, narrow ? 0 : 1);
        MapRows.Width = narrow ? double.NaN : Math.Clamp(width * .32, 270, 420);
        MapRows.Margin = narrow ? new Thickness(0) : new Thickness(12, 0, 0, 0);
        MapOpenLabel.Visibility = MapJumpLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        UpdateMapActions();
    }

    void RenderMap(SpaceMap? page, bool languageChanged = false)
    {
        var notices = new List<string>();
        if (stopped) notices.Add(T("Incomplete"));
        else if (Current?.Scanning == true) notices.Add(T("TypeScanning"));
        else if (Current?.Watching == false) notices.Add(T("Offline"));
        if (page is { Skipped: > 0 }) notices.Add(T("TypeSkipped", page.Skipped));
        MapTotal.Text = page is { Missing: false } ? Display.Size(page.Bytes) : "—";
        MapEmpty.Text = page == null ? T("Busy") : page.Missing ? T("TypeMissing") : page.Items.Length == 0 ? T("MapEmpty") : "";
        MapMessage.Text = string.Join(" · ", notices);
        MapMessage.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var old = mapData;
        mapData = MapLabels.Page = page;
        if (!languageChanged && old != null && page != null && old.Bytes == page.Bytes && old.Items.SequenceEqual(page.Items))
        {
            UpdateMapActions();
            return;
        }

        var selected = MapRows.SelectedItem as MapItem;
        bool focus = MapRows.IsKeyboardFocusWithin || old == null && MapBack.IsKeyboardFocused;
        MapChart.Children.Clear();
        MapRows.ItemsSource = page?.Items;
        if (languageChanged) MapRows.Items.Refresh();
        FitMap();
        if (page is { Items.Length: > 0 })
        {
            foreach (var item in page.Items)
            {
                var tile = new Button
                {
                    Tag = item, Padding = new Thickness(0), Focusable = false, ClipToBounds = true,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = MapLabels.Tip(item)
                };
                SetTileColor(tile);
                AutomationProperties.SetName(tile, (string)tile.ToolTip);
                tile.Click += MapTileClick;
                tile.MouseDoubleClick += MapDoubleClick;
                MapChart.Children.Add(tile);
            }
            MapRows.SelectedIndex = old == null || old.Items.Length == 0 ? 0 :
                Array.FindIndex(page.Items, i => selected != null && i.Name == selected.Name && i.IsFolder == selected.IsFolder);
            if (MapRows.SelectedItem != null) MapRows.ScrollIntoView(MapRows.SelectedItem);
            if (focus && MapRows.IsVisible) MapRows.Focus();
            ArrangeMap();
        }
        UpdateMapActions();
    }

    void SetTileColor(Button tile)
    {
        if (contrast != null)
            tile.SetResourceReference(BackgroundProperty, "Hover");
        else
        {
            var shade = MapLabels.Swatch((MapItem)tile.Tag).Color;
            tile.Background = new SolidColorBrush(Color.FromArgb(78, shade.R, shade.G, shade.B));
        }
    }

    void MapTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MapItem row } || installing || !MapRows.Items.Contains(row)) return;
        MapRows.SelectedItem = row;
        if (!MapRows.IsVisible) return;
        MapRows.ScrollIntoView(row);
        MapRows.Focus();
    }

    void MapSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateMapActions();

    void UpdateMapActions()
    {
        var item = MapRows.SelectedItem as MapItem;
        MapOpen.IsEnabled = !installing && jump == null && item is { IsFolder: true, IsOther: false };
        MapJump.IsEnabled = !installing && jump == null && item is { IsOther: false };
        MapSelection.ToolTip = item == null ? null : MapLabels.Tip(item);
        MapSelection.Text = item == null ? "" : MapJumpLabel.Visibility == Visibility.Collapsed
            ? MapText.NameOf(item) + " · " + Display.Size(item.Bytes)
            : MapLabels.Tip(item).Split('\n')[0];
        foreach (Button tile in MapChart.Children)
            tile.SetResourceReference(BorderBrushProperty, ReferenceEquals(tile.Tag, item) ? "Focus" : "Surface");
    }

    void MapChartSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeMap();

    void ArrangeMap()
    {
        if (mapData == null || MapChart.ActualWidth <= 0 || MapChart.ActualHeight <= 0) return;
        var areas = mapData.Layout(MapChart.ActualWidth, MapChart.ActualHeight);
        for (int i = 0; i < areas.Length; i++)
        {
            var a = areas[i];
            var tile = (Button)MapChart.Children[i];
            Canvas.SetLeft(tile, MapChart.ActualWidth - a.X - a.Width + 2);
            Canvas.SetTop(tile, MapChart.ActualHeight - a.Y - a.Height + 2);
            tile.Width = Math.Max(0, a.Width - 4);
            tile.Height = Math.Max(0, a.Height - 4);
            var item = mapData.Items[i];
            bool large = tile.Width > 155 && tile.Height > 100;
            bool labeled = tile.Width > 61 && tile.Height > 52;
            bool share = tile.Width > 56 && tile.Height > 24;
            if (!share) { tile.Content = null; continue; }
            int lines = large ? 3 : labeled ? 2 : 1;
            if (tile.Content is StackPanel existing && existing.Children.Count == lines) continue;
            var label = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
            void Line(string text, double size, FontWeight weight) => label.Children.Add(new TextBlock
            {
                Text = text, FontSize = size, FontWeight = weight,
                TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (labeled) Line(MapText.NameOf(item), large ? 17 : 14, FontWeights.SemiBold);
            Line(MapLabels.Share(item), large ? 27 : 14, FontWeights.SemiBold);
            if (large) Line(Display.Size(item.Bytes), 14, FontWeights.Normal);
            tile.Content = label;
        }
    }
}

public sealed class MapText : IValueConverter
{
    internal SpaceMap? Page;
    static readonly SolidColorBrush[] Colors =
    [
        new(Color.FromRgb(58, 136, 239)), new(Color.FromRgb(21, 179, 147)), new(Color.FromRgb(239, 154, 49)),
        new(Color.FromRgb(166, 119, 239)), new(Color.FromRgb(230, 99, 123)), new(Color.FromRgb(44, 177, 201)),
        new(Color.FromRgb(119, 133, 230)), new(Color.FromRgb(151, 185, 66)), new(Color.FromRgb(218, 112, 62)),
        new(Color.FromRgb(219, 115, 188)), new(Color.FromRgb(85, 172, 103)), new(Color.FromRgb(198, 180, 95))
    ];

    internal SolidColorBrush Swatch(MapItem item) => item.IsOther ? Brushes.SlateGray :
        Colors[Math.Max(0, Array.IndexOf(Page!.Items, item)) % Colors.Length];
    internal static string NameOf(MapItem item) => item.IsOther ? T("MapOther", item.Count) : Display.FileLabel(item.Name);
    internal string Share(MapItem item) => Display.Share((double)item.Bytes / Page!.Bytes);
    static string Details(MapItem item) => item.IsOther ? Display.Size(item.Bytes) :
        T(item.IsFolder ? "Folder" : "MapFile") + " · " + Display.Size(item.Bytes);
    internal string Tip(MapItem item) => $"{NameOf(item)} · {Details(item)} · {Share(item)}" +
        (item.IsOther ? "\n" + T("MapOtherHint") : "");

    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not MapItem item || Page == null) return DependencyProperty.UnsetValue;
        return parameter switch
        {
            "name" => NameOf(item), "color" => Swatch(item), "share" => Share(item),
            "details" => Details(item), _ => Tip(item)
        };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
