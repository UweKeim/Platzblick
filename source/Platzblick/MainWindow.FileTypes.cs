using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    TypeRequest? typeRequest;
    TypePage? typePage;
    bool TypeOverview => typeRequest != null && fileFilter == null;

    void TypesClick(object sender, RoutedEventArgs e)
    {
        if (Current != null) ShowTypes(Current.Root.Name);
    }

    void ShowTypes(string scope)
    {
        if (folderOverview || scan == null || Current == null || !Browser.IsVisible || fileFilter != null || installing || moving ||
            draft != null || resizing != null || RecyclePanel.IsVisible) return;
        previousList ??= new(Search.Text, Rows.SelectedItem as Row, scroll?.VerticalOffset ?? 0);
        typeRequest = new(scope);
        TypePath.Text = Display.FileLabel(scope);
        Browser.Visibility = Visibility.Hidden;
        TypeDetails.Visibility = Visibility.Visible;
        selection = null;
        ClearResults();
        Skipped.Text = "";
        FitTypes(ActualWidth / Scale.ScaleX);
        RenderTypes(null);
        TypeBack.Focus();
        RequestView();
    }

    void ClearTypes()
    {
        if (typeRequest == null) return;
        typeRequest = null;
        typePage = null;
        TypeRows.ItemsSource = null;
        TypePath.Text = "";
        TypeDetails.Visibility = Visibility.Collapsed;
        if (!Details.IsVisible) Browser.Visibility = Visibility.Visible;
    }

    void TypeBackClick(object sender, RoutedEventArgs e)
    {
        if (!TypeOverview) return;
        ClearTypes();
        if (!Types.Focus()) Restart.Focus();
        RequestView();
    }

    void TypeSortClick(object sender, RoutedEventArgs e)
    {
        if (typeRequest == null || installing) return;
        var order = sender == TypeByName ? Order.Name : sender == TypeByFiles ? Order.Files :
            sender == TypeByShare ? Order.Share : Order.Size;
        typeRequest = new(typeRequest.Scope, order, typeRequest.Sort == order ? !typeRequest.Descending : order != Order.Name);
        TypeHeadings(ActualWidth / Scale.ScaleX);
        RequestView();
    }

    void TypePageClick(object sender, RoutedEventArgs e)
    {
        if (typeRequest == null || typePage == null || installing) return;
        int offset = typePage.Offset + (sender == TypeNext ? PageInfo.Limit : -PageInfo.Limit);
        if (offset < 0 || offset >= typePage.Total) return;
        typeRequest = typeRequest with { Offset = offset };
        RequestView();
    }

    void RenderTypes(TypePage? page)
    {
        if (typeRequest == null) return;
        if (page != null && page.Offset != typeRequest.Offset)
        {
            typeRequest = typeRequest with { Offset = page.Offset };
            RequestView();
        }
        TypeTotal.Text = page is { Missing: false } ? Display.Size(page.Bytes) : "—";
        TypeCount.Text = page is not { Missing: false } ? "" : Display.Files(page.FileCount);
        var hints = new List<string>();
        if (page == null) hints.Add(T("Busy"));
        else if (page.Missing) hints.Add(T("TypeMissing"));
        else
        {
            if (stopped) hints.Add(T("Incomplete"));
            else if (Current?.Scanning == true) hints.Add(T("TypeScanning"));
            else if (Current?.Watching == false) hints.Add(T("Offline"));
            if (page.Skipped > 0) hints.Add(T("TypeSkipped", page.Skipped));
            if (page.OtherFiles > 0) hints.Add(T("TypeOther", page.OtherFiles, Display.Size(page.OtherBytes)));
            if (page.FileCount == 0) hints.Add(T("NoFiles"));
        }
        TypeMessage.Text = string.Join(" · ", hints);
        TypeMessage.Visibility = hints.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TypeMessage.SetResourceReference(TextBlock.ForegroundProperty,
            stopped || page is { Missing: true } or { Skipped: > 0 } or { OtherFiles: > 0 } ? "Caution" : "Muted");
        TypePaging.Visibility = page is { Total: > PageInfo.Limit } ? Visibility.Visible : Visibility.Collapsed;
        FitTypeAction(ActualWidth / Scale.ScaleX);
        TypeRange.Text = page is { Total: > 0 } ? T("TypeRange", page.Offset + 1, page.Offset + page.Rows.Length, page.Total) : "";

        bool samePage = typePage != null && page?.Offset == typePage.Offset;
        typePage = page;
        if (!samePage || TypeRows.ItemsSource is not TypeRow[] old || !old.SequenceEqual(page!.Rows))
        {
            var viewer = FindScroll(TypeRows);
            double offset = samePage ? viewer?.VerticalOffset ?? 0 : 0;
            var selected = TypeRows.SelectedItem as TypeRow;
            TypeRows.ItemsSource = page?.Rows;
            if (samePage && selected != null)
                TypeRows.SelectedItem = page!.Rows.FirstOrDefault(row => string.Equals(row.Extension, selected.Extension, StringComparison.OrdinalIgnoreCase));
            else if (page is { Rows.Length: > 0 }) TypeRows.SelectedIndex = 0;
            viewer?.ScrollToVerticalOffset(offset);
        }
        UpdateTypeActions();
    }

    void TypeSelected(object sender, SelectionChangedEventArgs e) => UpdateTypeActions();

    void UpdateTypeActions()
    {
        if (!TypeOverview) return;
        TypeByName.IsEnabled = TypeBySize.IsEnabled = TypeByShare.IsEnabled = TypeByFiles.IsEnabled =
            !installing && typePage is { Total: > 1 };
        TypeOpen.IsEnabled = !installing && TypeRows.SelectedItem is TypeRow;
        TypePrevious.IsEnabled = !installing && typePage?.Offset > 0;
        TypeNext.IsEnabled = !installing && typePage != null && typePage.Offset + typePage.Rows.Length < typePage.Total;
    }

    void TypeKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        e.Handled = true;
        if (!e.IsRepeat) TypeOpenClick(sender, e);
    }

    void TypeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(TypeRows, source) is ListBoxItem { DataContext: TypeRow row })
        {
            TypeRows.SelectedItem = row;
            TypeOpenClick(sender, e);
        }
    }

    void TypeOpenClick(object sender, RoutedEventArgs e)
    {
        if (!TypeOverview || installing || TypeRows.SelectedItem is not TypeRow row) return;
        TypeDetails.Visibility = Visibility.Collapsed;
        Browser.Visibility = Visibility.Visible;
        SetFileMode(new(typeRequest!.Scope, ExactExtension: row.Extension));
        Search.Focus();
    }

    void UpdateFileHeading() => FileHeading.Text = fileFilter?.ExactExtension is string ext ?
        T("TypeFiles", FileTypeText.Name(ext)) : T("Largest");

    void TypeHeadings(double width)
    {
        if (typeRequest == null) return;
        void Set(Button button, string key, Order order, bool compact)
        {
            string arrow = typeRequest.Sort != order ? "" : typeRequest.Descending ? " ↓" : " ↑";
            string full = T(key) + arrow;
            button.Content = compact ? T(key + "Compact") + arrow : full;
            button.ToolTip = full;
            ToolTipService.SetShowOnDisabled(button, true);
            AutomationProperties.SetName(button, full);
        }
        Set(TypeByName, "Extension", Order.Name, width < 520);
        Set(TypeBySize, "Size", Order.Size, width < 520);
        Set(TypeByShare, "Share", Order.Share, width < 600);
        Set(TypeByFiles, "Files", Order.Files, width < 520);
    }

    void FitTypes(double width)
    {
        if (typeRequest == null) return;
        TypeHeadings(width);
        Resources["TypeSizeWidth"] = new GridLength(width < 520 ? 88 : 132);
        Resources["TypeShareWidth"] = new GridLength(width < 600 ? 76 : Math.Clamp(width * .32, 150, 350));
        Resources["TypeFilesWidth"] = new GridLength(width < 520 ? 76 : 115);
        Resources["TypeIcons"] = width < 500 ? Visibility.Collapsed : Visibility.Visible;
        Resources["TypeGraph"] = width < 600 ? Visibility.Collapsed : Visibility.Visible;
        FitTypeAction(width);
    }

    void FitTypeAction(double width) => TypeOpenLabel.Visibility =
        width < 470 && TypePaging.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class FileTypeText : IValueConverter
{
    internal static string Name(string extension) => extension == "" ? T("TypeNone") : Display.FileLabel(extension);

    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not TypeRow row) return DependencyProperty.UnsetValue;
        return parameter switch
        {
            "name" => Name(row.Extension),
            "size" => Display.Size(row.Bytes),
            "count" => row.FileCount.ToString("N0", Display.Culture),
            "share" => Display.Share(row.Fraction),
            "band" => Display.Band(row.Fraction),
            _ => $"{Name(row.Extension)} · {Display.Size(row.Bytes)} · {Display.Share(row.Fraction)} · {Display.Files(row.FileCount)}"
        };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
