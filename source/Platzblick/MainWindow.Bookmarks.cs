using System.Globalization;
using System.Text;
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
        BookmarkCopy.IsEnabled = false;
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
        bool first = BookmarkRows.ItemsSource == null;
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
        BookmarkCopy.IsEnabled = !installing && bookmarkReport is { Rows.Length: > 0 };
        BookmarkRemove.IsEnabled = !installing && selected != null && bookmarks.Contains(selected.Target);
        BookmarkJump.IsEnabled = BookmarkRemove.IsEnabled && jump == null && selected?.Bytes != null;
    }

    void BookmarkSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBookmarkActions();

    void BookmarkCopyClick(object sender, RoutedEventArgs e)
    {
        if (!BookmarkCopy.IsVisible || !BookmarkCopy.IsEnabled || bookmarkReport == null) return;
        try
        {
            SetClipboardText(BookmarkText.Table(bookmarkReport, stopped || Current?.Scanning == true));
            Notify(T("BookmarkCopied"));
        }
        catch (System.Runtime.InteropServices.ExternalException) { Notify(T("CopyError"), true); }
    }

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
        var state = State(row);
        return parameter is "state" ? state : $"{Display.FileLabel(path)}\n{size} {state}".TrimEnd();
    }

    internal static string Table(BookmarkReport report, bool partial)
    {
        var table = new StringBuilder();
        table.AppendJoin('\t', T("BookmarkPath"), T("BookmarkKind"), T("BookmarkBytes"), T("BookmarkCounted"), T("BookmarkNote"));
        foreach (var row in report.Rows)
        {
            string path = Display.FileLabel(row.Target.Path, out _, isolate: false);
            // Nur absolute Windows-Pfade unverändert übernehmen. Eine Zelle darf keine Formel beginnen.
            if (!Path.IsPathFullyQualified(path)) path = "'" + path;
            path = path.Replace("\t", "<U+0009>").Replace("\r", "<U+000D>").Replace("\n", "<U+000A>").Replace("\0", "<U+0000>");
            string size = row.Bytes?.ToString(CultureInfo.InvariantCulture) ?? "";
            string state = State(row);
            if (partial) state = state.Length == 0 ? T("Partial") : $"{T("Partial")} · {state}";
            table.Append("\r\n").AppendJoin('\t', path, T(row.Target.IsFolder ? "Folder" : "MapFile"),
                size, row.IncludedInParent ? "0" : size, state);
        }
        return table.ToString();
    }

    static string State(BookmarkRow row)
    {
        string state = row.Bytes == null ? T("BookmarkMissing") :
            row.Incomplete ? T("BookmarkIncomplete") : row.IncludedInParent ? T("BookmarkIncluded") : "";
        if (row.Incomplete && row.IncludedInParent) state += " · " + T("BookmarkIncluded");
        return state;
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
