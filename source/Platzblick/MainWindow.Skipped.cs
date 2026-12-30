using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    bool inspecting;
    SkippedReport? skippedReport;
    string? jumpPath, revealPath;

    void SkipClick(object sender, RoutedEventArgs e)
    {
        if (inspecting || !Browser.IsVisible || !Browser.IsEnabled || scan == null || Current?.Root.Skipped is not > 0 ||
            installing || moving || draft != null || resizing != null || RecyclePanel.IsVisible) return;
        inspecting = true;
        Browser.Visibility = Visibility.Hidden;
        SkipDetails.Visibility = Visibility.Visible;
        RenderSkipped(null);
        SkipBack.Focus();
        RequestView();
    }

    void ClearSkipped()
    {
        jumpPath = revealPath = null;
        if (!inspecting) return;
        inspecting = false;
        skippedReport = null;
        SkipRows.ItemsSource = null;
        SkipDetails.Visibility = Visibility.Collapsed;
        if (!Details.IsVisible) Browser.Visibility = Visibility.Visible;
    }

    void SkipBackClick(object sender, RoutedEventArgs e)
    {
        ClearSkipped();
        if (!SkipButton.Focus()) Rows.Focus();
        RequestView();
    }

    void RenderSkipped(SkippedReport? report)
    {
        var first = skippedReport == null;
        skippedReport = report;
        SkipTotal.Text = (report?.Total ?? Current?.Root.Skipped ?? 0).ToString("N0", Display.Culture);
        SkipInfo.Text = report switch
        {
            null => T("Busy"),
            { Total: 0 } => T("SkipEmpty"),
            { Rows.Length: 0 } => T("SkipUnknown"),
            { Truncated: true } => T("SkipLimited", report.Rows.Length),
            _ => T("SkipHint")
        };
        if (report != null && (SkipRows.ItemsSource is not SkippedRow[] old || !old.SequenceEqual(report.Rows)))
        {
            var selected = SkipRows.SelectedItem as SkippedRow;
            var viewer = FindScroll(SkipRows);
            double offset = first ? 0 : viewer?.VerticalOffset ?? 0;
            SkipRows.ItemsSource = report.Rows;
            SkipRows.SelectedItem = first ? report.Rows.FirstOrDefault() :
                report.Rows.FirstOrDefault(r => r.Path == selected?.Path && r.Reason == selected.Reason);
            viewer?.ScrollToVerticalOffset(offset);
        }
        UpdateSkipActions();
    }

    void SkipSelectionChanged(object sender, RoutedEventArgs e) => UpdateSkipActions();

    void UpdateSkipActions()
    {
        var row = SkipRows.SelectedItem as SkippedRow;
        bool root = row != null && row.Path == Current?.Root.Name;
        bool ready = inspecting && row != null && jumpPath == null && !installing;
        SkipJump.IsEnabled = ready;
        SkipRetry.IsEnabled = ready && LiveReady && !moving;
        SkipRetry.Content = T(root ? "SkipRestart" : "RefreshFolder");
        SkipRetry.ToolTip = T(root ? "SkipRestartHint" : "RefreshFolderHint");
    }

    void SkipRetryClick(object sender, RoutedEventArgs e)
    {
        if (!SkipDetails.IsVisible || !SkipRetry.IsEnabled || !LiveReady || installing || moving ||
            SkipRows.SelectedItem is not SkippedRow row) return;
        if (row.Path == Current!.Root.Name) Start(target);
        else
        {
            BeginFolderRefresh(row.Path);
            UpdateSkipActions();
        }
    }

    void SkipKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (!e.IsRepeat) SkipJumpClick(sender, e);
    }

    void SkipJumpClick(object sender, RoutedEventArgs e)
    {
        if (!SkipDetails.IsVisible || !SkipJump.IsEnabled || installing || SkipRows.SelectedItem is not SkippedRow row) return;
        jumpPath = row.Path;
        UpdateSkipActions();
        RequestView();
    }

    void RevealFolder(string path, Dictionary<string, int>? location)
    {
        jumpPath = null;
        if (location == null)
        {
            UpdateSkipActions();
            Notify(T("FolderMissing", Path.GetFileName(path)), true);
            return;
        }
        ClearSkipped();
        previousList = null;
        ClearTypes();
        if (fileFilter != null) SetFileMode(null);
        Search.Clear();
        foreach (var (parent, offset) in location)
        {
            if (parent != Current!.Root.Name) expanded.Add(parent);
            if (offset > 0) pages[parent] = offset;
            else pages.Remove(parent);
        }
        if (path == Current!.Root.Name) pages.Remove(path);
        selection = revealPath = path;
        selectingPage = false;
        resetScroll = false;
        RequestView();
    }
}

public sealed class SkippedText : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not SkippedRow row) return DependencyProperty.UnsetValue;
        var reason = T("Skip" + row.Reason);
        var count = row.Count.ToString("N0", Display.Culture);
        return parameter switch
        {
            "folder" => Path.GetFileName(row.Path) is { Length: > 0 } name ? name : row.Path,
            "reason" => reason,
            "count" => count,
            _ => $"{row.Path}\n{reason} · {count}"
        };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
