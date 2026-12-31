using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    long nextComparison;
    CompareRequest? comparison;
    ComparePage? comparePage;

    void CompareClick(object sender, RoutedEventArgs e)
    {
        if (Current != null) ShowComparison(Current.Root.Name);
    }

    internal void ShowComparison(string scope)
    {
        if (!LiveReady || !Browser.IsVisible || fileFilter != null || installing || moving ||
            draft != null || resizing != null || RecyclePanel.IsVisible) return;
        previousList ??= new(Search.Text, Rows.SelectedItem as Row, scroll?.VerticalOffset ?? 0);
        selection = null;
        ClearResults();
        OpenComparison(new(++nextComparison, scope));
    }

    void OpenComparison(CompareRequest request)
    {
        comparison = request;
        ComparePath.Text = Display.FileLabel(request.Scope);
        Browser.Visibility = Visibility.Hidden;
        Comparison.Visibility = CompareTable.Visibility = Visibility.Visible;
        ScanHistoryPane.Visibility = Visibility.Collapsed;
        RenderComparison(null);
        CompareBack.Focus();
        RequestView();
    }

    void ResetComparison()
    {
        comparison = null;
        comparePage = null;
        CompareRows.ItemsSource = null;
        ComparePath.Text = "";
    }

    void ClearComparison()
    {
        if (comparison == null && !showingHistory) return;
        ResetComparison();
        ClearHistory();
        Comparison.Visibility = Visibility.Collapsed;
        if (!Details.IsVisible) Browser.Visibility = Visibility.Visible;
    }

    void CompareBackClick(object sender, RoutedEventArgs e)
    {
        if (comparison == null) return;
        if (showingHistory)
        {
            ResetComparison();
            ShowHistoryList();
            RequestView();
            ReloadHistory();
            return;
        }
        ClearComparison();
        if (!Compare.Focus()) Restart.Focus();
        RequestView();
    }

    void SortChanges(object sender, RoutedEventArgs e)
    {
        if (comparison == null) return;
        comparison = comparison with { Descending = !comparison.Descending, Offset = 0 };
        RequestView();
    }

    void ChangeComparePage(object sender, RoutedEventArgs e)
    {
        if (comparison == null || comparePage == null) return;
        int offset = comparePage.Offset + (sender == CompareNext ? PageInfo.Limit : -PageInfo.Limit);
        if (offset < 0 || offset >= comparePage.Total) return;
        comparison = comparison with { Offset = offset };
        RequestView();
    }

    void RenderComparison(ComparePage? page)
    {
        if (comparison == null) return;
        HistoryForScope.Visibility = comparison.SavedId.HasValue ? Visibility.Collapsed : Visibility.Visible;
        CompareSince.Text = page == null || page.Started == default ? T("CompareTitle") :
            T(comparison.SavedId.HasValue ? "HistorySince" : "CompareSince", page.Started.LocalDateTime);
        CompareTotal.Text = ChangeText.Signed(page?.Change);
        ByChange.Content = T("CompareChange") + (comparison.Descending ? "  ↓" : "  ↑");
        ByChange.IsEnabled = page is { Issue: CompareIssue.None, Total: > 1 };
        string? message = page switch
        {
            null => "Busy",
            { Issue: CompareIssue.HistoryInvalid } => "HistoryInvalid",
            { Issue: CompareIssue.HistoryRules } => "HistoryIncompatible",
            { Issue: CompareIssue.HistoryTarget } => "HistoryTarget",
            { Issue: not CompareIssue.None } => "Compare" + page.Issue,
            { Incomplete: true } => "CompareIncomplete",
            { Total: 0 } => "Empty",
            _ => null
        };
        CompareMessage.Text = message == null ? "" : T(message);
        CompareMessage.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        CompareMessage.SetResourceReference(TextBlock.ForegroundProperty, message is "Busy" or "Empty" or "CompareScanning" ? "Muted" : "Caution");
        ComparePaging.Visibility = page is { Total: > PageInfo.Limit } ? Visibility.Visible : Visibility.Collapsed;
        ComparePrevious.IsEnabled = page?.Offset > 0;
        CompareNext.IsEnabled = page != null && page.Offset + page.Rows.Length < page.Total;
        CompareRange.Text = page is { Total: > 0 } ? T("EntryRange", page.Offset + 1, page.Offset + page.Rows.Length, page.Total) : "";

        bool samePage = comparePage != null && page?.Offset == comparePage.Offset;
        comparePage = page;
        if (samePage && CompareRows.ItemsSource is ChangeRow[] old && old.SequenceEqual(page!.Rows)) return;
        var scroll = FindScroll(CompareRows);
        double offset = samePage ? scroll?.VerticalOffset ?? 0 : 0;
        var selected = CompareRows.SelectedItem as ChangeRow;
        CompareRows.ItemsSource = page?.Rows;
        if (samePage && selected != null)
            CompareRows.SelectedItem = page!.Rows.FirstOrDefault(row => row.Name == selected.Name);
        scroll?.ScrollToVerticalOffset(offset);
    }
}

public sealed class ChangeText : IValueConverter
{
    static string Size(long? bytes) => bytes is long value ? Display.Size(value) : "—";

    internal static string Signed(long? bytes) => bytes switch
    {
        > 0 => "+" + Display.Size(bytes.Value),
        < 0 => "−" + Display.Size(-bytes.Value),
        _ => Size(bytes)
    };

    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not ChangeRow row) return DependencyProperty.UnsetValue;
        string name = row.IsFiles ? T("CompareFiles") : Display.FileLabel(row.Name);
        return parameter switch
        {
            "name" => name,
            "before" => Size(row.Before),
            "now" => Size(row.Now),
            "change" => Signed(row.Change),
            _ => name + (row.IsNew ? " · " + T("CompareNew") : row.IsRemoved ? " · " + T("CompareRemoved") : "") +
                $"\n{T("CompareBefore")} {Size(row.Before)} · {T("CompareNow")} {Size(row.Now)} · {T("CompareChange")} {Signed(row.Change)}"
        };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
