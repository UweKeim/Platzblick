using System.Windows;
using System.Windows.Automation;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    sealed record OverviewState(ScanSession Session, Snapshot Snapshot, PreviousList View, Order Sort, bool Descending, string[] Expanded,
        Dictionary<string, int> Pages, TreeTarget[] Bookmarks, long Peak, TimeSpan Duration)
    {
        public bool Failed { get; set; }
    }

    bool folderOverview;
    OverviewState? overviewReturn;
    TimeSpan? restoredOverviewDuration;

    bool FolderSnapshot => folderOverview || overviewReturn != null;

    bool CanOpenOverview => folderOverview && scan != null && !stopped && !installing && !moving &&
        Browser.IsVisible && Browser.IsEnabled && Current is { Scanning: false, Error: null };

    bool OverviewFolderSelected => Rows.SelectedItem is Row { IsFolder: true, Page: null };
    bool RootFileDetails => overviewReturn?.Snapshot.Root.Name == target;

    void RenderFolderMode()
    {
        OverviewBar.Visibility = FolderSnapshot ? Visibility.Visible : Visibility.Collapsed;
        if (!FolderSnapshot) return;
        OverviewOpen.Visibility = folderOverview ? Visibility.Visible : Visibility.Collapsed;
        OverviewBack.Visibility = overviewReturn != null ? Visibility.Visible : Visibility.Collapsed;
        OverviewOpen.IsEnabled = CanOpenOverview;
        OverviewOpen.Content = T(OverviewFolderSelected ? "OverviewOpen" : "OverviewRootOpen");
        OverviewMessage.Text = T(folderOverview ? "OverviewHint" : RootFileDetails ? "OverviewRootDetails" : "OverviewDetails");
    }

    void OpenOverviewClick(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is Row { IsFolder: true, Page: null } row) OpenFolderDetails(row);
        else OpenFolderDetails(null);
    }

    void OpenFolderDetails(Row? row)
    {
        if (!CanOpenOverview || row != null && !Selected(row) || scan == null || Current == null) return;
        var saved = new OverviewState(scan, Current, new(Search.Text, Rows.SelectedItem as Row, scroll?.VerticalOffset ?? 0), sort, descending,
            [.. expanded], new(pages), [.. bookmarks], PeakBytes, restoredOverviewDuration ?? elapsed.Elapsed);
        Start(row?.FullPath ?? Current.Root.Name, false, fromOverview: saved);
        OverviewBack.Focus();
    }

    void BackToOverview(object sender, RoutedEventArgs e)
    {
        if (overviewReturn is not { } saved || installing || moving) return;
        overviewReturn = null;
        if (saved.Failed)
            Start(saved.Snapshot.Root.Name, false, overview: true);
        else
        {
            CancelScan();
            elapsed.Stop();
            target = saved.Snapshot.Root.Name;
            folderOverview = true;
            Current = saved.Snapshot;
            PeakBytes = saved.Peak;
            restoredOverviewDuration = saved.Duration;
            stopped = false;
            noticeUntil = 0;
            Free.Text = "";
            nextDriveCheck = 0;
            Up.Visibility = Path.GetDirectoryName(target) is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            ClearRows();
            scan = saved.Session;
            BookmarkButton.IsEnabled = true;
            Search.IsEnabled = true;
            SetRunning(false);
        }
        sort = saved.Sort;
        descending = saved.Descending;
        UpdateColumns();
        expanded.Clear();
        expanded.UnionWith(saved.Expanded);
        pages.Clear();
        foreach (var (parent, offset) in saved.Pages) pages[parent] = offset;
        bookmarks.Clear();
        bookmarks.AddRange(saved.Bookmarks);
        RefreshBookmarkButton();
        resettingFilters = true;
        Search.Text = saved.View.Search;
        resettingFilters = false;
        previousList = saved.View;
        UpdateStatus();
        Fit();
        RequestView();
        Rows.Focus();
    }

    void DisposeOverview()
    {
        overviewReturn?.Session.Dispose();
        overviewReturn = null;
    }

    void SetSearchName()
    {
        Search.SetResourceReference(AutomationProperties.NameProperty,
            folderOverview ? "Text.OverviewSearch" : fileFilter != null ? "Text.FileSearch" : "Text.Search");
    }
}
