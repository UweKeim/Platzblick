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
    readonly List<TreeTarget> bookmarks = [];
    bool bookmarking;
    BookmarkReport? bookmarkReport;

    bool CanBookmark => scan != null && Browser.IsVisible && Browser.IsEnabled && !installing && !moving &&
        draft == null && resizing == null && !RecyclePanel.IsVisible;

    void SetBookmark(Row row, bool add)
    {
        if (!CanBookmark || !Selected(row)) return;
        var item = new TreeTarget(row.FullPath, row.IsFolder);
        if (bookmarks.Contains(item) == add) return;
        if (add && bookmarks.Count == BookmarkReport.Limit)
        {
            Notify(T("BookmarkFull", BookmarkReport.Limit), true);
            return;
        }
        if (jump != null || reveal != null) RequestView();
        if (add) bookmarks.Add(item);
        else bookmarks.Remove(item);
        RefreshBookmarkButton();
        Notify(T(add ? "BookmarkAdded" : "BookmarkRemoved", Display.FileLabel(row.Name)));
    }

    void RefreshBookmarkButton()
    {
        BookmarkButton.Tag = bookmarks.Count == 0 ? null : bookmarks.ToHashSet();
        BookmarkCount.Text = bookmarks.Count == 0 ? "" : bookmarks.Count.ToString(Display.Culture);
        BookmarkCount.Visibility = bookmarks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(BookmarkButton, T("Bookmarks") + " · " + bookmarks.Count);
    }

    void BookmarkClick(object sender, RoutedEventArgs e)
    {
        if (!CanBookmark) return;
        bookmarking = true;
        Browser.Visibility = Visibility.Hidden;
        BookmarkDetails.Visibility = Visibility.Visible;
        BookmarkBack.Focus();
        RenderBookmarks(null);
        RequestView();
    }

    void CloseBookmarks()
    {
        if (!bookmarking) return;
        bookmarking = false;
        bookmarkReport = null;
        BookmarkRows.ItemsSource = null;
        BookmarkDetails.Visibility = Visibility.Collapsed;
        if (!Details.IsVisible) Browser.Visibility = Visibility.Visible;
    }

    void BookmarkBackClick(object sender, RoutedEventArgs e)
    {
        CloseBookmarks();
        BookmarkButton.Focus();
        RequestView();
    }

    void RenderBookmarks(BookmarkReport? report)
    {
        bool first = bookmarkReport == null;
        bookmarkReport = report;
        BookmarkEmpty.Visibility = bookmarks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BookmarkActions.Visibility = bookmarks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        BookmarkTotal.Text = report == null ? "…" : Display.Size(report.Bytes);
        bool partial = stopped || Current?.Scanning == true ||
            report?.Rows.Any(row => row.Bytes == null || row.Incomplete) == true;
        BookmarkInfo.Text = report == null ? T("Busy") :
            T(partial ? "BookmarkPartial" : "BookmarkSummary", bookmarks.Count, BookmarkReport.Limit);
        if (report != null && (BookmarkRows.ItemsSource is not BookmarkRow[] old || !old.SequenceEqual(report.Rows)))
        {
            var selected = (BookmarkRows.SelectedItem as BookmarkRow)?.Target;
            int index = BookmarkRows.SelectedIndex;
            var viewer = FindScroll(BookmarkRows);
            double offset = first ? 0 : viewer?.VerticalOffset ?? 0;
            bool focus = BookmarkRows.IsKeyboardFocusWithin || first && BookmarkBack.IsKeyboardFocused;
            BookmarkRows.ItemsSource = report.Rows;
            int next = Array.FindIndex(report.Rows, r => r.Target == selected);
            BookmarkRows.SelectedIndex = next >= 0 ? next : Math.Min(Math.Max(0, index), report.Rows.Length - 1);
            viewer?.ScrollToVerticalOffset(offset);
            if (focus && BookmarkDetails.IsVisible && BookmarkRows.SelectedIndex >= 0) BookmarkRows.Focus();
        }
        UpdateBookmarkActions();
    }

    void UpdateBookmarkActions()
    {
        var selected = BookmarkRows.SelectedItem as BookmarkRow;
        BookmarkRemove.IsEnabled = !installing && selected != null && bookmarks.Contains(selected.Target);
        BookmarkJump.IsEnabled = BookmarkRemove.IsEnabled && jump == null && selected?.Bytes != null;
    }

    void BookmarkSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBookmarkActions();

    void BookmarkJumpClick(object sender, RoutedEventArgs e)
    {
        if (!BookmarkDetails.IsVisible || !BookmarkJump.IsEnabled || BookmarkRows.SelectedItem is not BookmarkRow row) return;
        RequestView(locate: row.Target);
        UpdateBookmarkActions();
    }

    void BookmarkRemoveClick(object sender, RoutedEventArgs e)
    {
        if (!BookmarkDetails.IsVisible || !BookmarkRemove.IsEnabled ||
            BookmarkRows.SelectedItem is not BookmarkRow row || !bookmarks.Remove(row.Target)) return;
        RefreshBookmarkButton();
        BookmarkTotal.Text = "…";
        BookmarkInfo.Text = T("Busy");
        UpdateBookmarkActions();
        Notify(T("BookmarkRemoved", Display.FileLabel(Path.GetFileName(row.Target.Path))));
        if (bookmarks.Count == 0) BookmarkBack.Focus();
        else BookmarkRows.Focus();
        RequestView();
    }

    void BookmarkKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.IsRepeat) BookmarkJumpClick(sender, e);
        else if (e.Key == Key.Delete && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None)
            BookmarkRemoveClick(sender, e);
        else return;
        e.Handled = true;
    }
}

public sealed class BookmarkFlag : IMultiValueConverter
{
    public object Convert(object[] values, Type type, object parameter, CultureInfo culture) =>
        values is [Row { IsGroup: false, Page: null } row, HashSet<TreeTarget> targets] &&
        targets.Contains(new(row.FullPath, row.IsFolder)) ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BookmarkText : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not BookmarkRow row) return DependencyProperty.UnsetValue;
        var path = row.Target.Path;
        if (parameter is "name") return Display.FileLabel(Path.GetFileName(path));
        if (parameter is "parent") return Display.FileLabel(Path.GetDirectoryName(path) ?? "");
        var size = row.Bytes is long bytes ? Display.Size(bytes) : "—";
        if (parameter is "size") return size;
        string state = row.Bytes == null ? T("BookmarkMissing") :
            row.Incomplete ? T("BookmarkIncomplete") : row.IncludedInParent ? T("BookmarkIncluded") : "";
        if (row.Incomplete && row.IncludedInParent) state += " · " + T("BookmarkIncluded");
        return parameter is "state" ? state : $"{Display.FileLabel(path)}\n{size} {state}".TrimEnd();
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
