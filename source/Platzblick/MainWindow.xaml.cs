using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow : Window
{
    readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    ObservableCollection<Row> visible = [];
    readonly Stopwatch elapsed = new();
    readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly string settingsFile;
    ScanSession? scan;
    RefreshRequest? folderRefresh;
    bool noticeWarning;
    bool LiveReady => scan != null && !stopped && folderRefresh == null &&
        Current is { Scanning: false, Watching: true, Error: null };
    long revision;
    internal long PeakBytes { get; private set; }
    Preferences preferences = new();
    bool preferencesChanged;
    internal Task<bool> Saving { get; private set; } = Task.FromResult(true);
    internal Func<Process, bool> MemoryLimit { get; init; } = ScanSession.MemoryLimitReached;
    internal int? WorkerId => scan?.ProcessId;
    internal Snapshot? Current { get; private set; }
    string target = "";
    Order sort = Order.Size;
    bool descending = true, stopped, pending, closed;
    long after, noticeUntil, nextDriveCheck;
    string notice = "";
    string? selection;
    TreeTarget? jump, reveal;
    bool resettingFilters;
    string groupName = "";
    ScrollViewer? scroll;
    bool resetScroll, refreshing;
    sealed record PreviousList(string Search, Row? Selected, double Offset);
    PreviousList? previousList;
    FileFilter? fileFilter;
    SearchKind searchKind;
    string? filterError;

    internal MainWindow(string start, IUpdateClient? client, string? settings = null, Task<Preferences>? profile = null)
    {
        updateClient = client;
        settingsFile = settings ?? Preferences.DefaultFile(client != null);
        var loading = profile ?? Task.Run(() => Preferences.Read(settingsFile));
        var startup = Task.Run(ReadStartupSettings);
        InitializeComponent();
        if (client == null) AutomaticUpdates.Visibility = Visibility.Collapsed;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .94);
        bool started = false;
        SourceInitialized += async (_, _) =>
        {
            if (Instances != null) Browser.IsEnabled = false;
            var profileReady = loading.IsCompletedSuccessfully;
            Apply(profileReady ? loading.Result : preferences);
            SystemEvents.UserPreferenceChanged += OnSystemChanged;
            started = profileReady && startup.IsCompletedSuccessfully &&
                TryStartBeforeLayout(start, startup.Result);
            var saved = await loading;
            if (closed) return;
            if (preferencesChanged) saved = preferences with { ReadOnly = saved.ReadOnly };
            if (saved != preferences) Apply(saved);
            ReadMode.IsEnabled = true;
        };
        pulse.Tick += (_, _) =>
        {
            if (Environment.TickCount64 >= nextDriveCheck) ReadCapacity();
            if (pending && Environment.TickCount64 >= after) SendRequest();
            UpdateStatus();
        };
        var refresh = new RoutedCommand();
        Rows.InputBindings.Add(new KeyBinding(refresh, Key.F5, ModifierKeys.Shift));
        Rows.CommandBindings.Add(new CommandBinding(refresh, (_, _) =>
        {
            if (Rows.SelectedItem is Row row) RefreshFolder(row);
        }, (_, e) => e.CanExecute = CanRefreshFolder && Rows.SelectedItem is Row { IsFolder: true, Page: null }));
        Rows.SelectionChanged += (_, _) =>
        {
            if (refreshing) return;
            CheckSelection();
            if (FolderSnapshot) RenderFolderMode();
        };
        Closing += (_, e) =>
        {
            if (installing)
            {
                e.Cancel = true;
                return;
            }
            if (!moving) return;
            closeAfterMove = true;
            e.Cancel = true;
        };
        CommandBindings.Add(new CommandBinding(ApplicationCommands.New, (_, _) => NewWindow(),
            (_, e) => e.CanExecute = Browser.IsVisible && Browser.IsEnabled && !RecyclePanel.IsVisible &&
                draft == null && !StartupPanel.IsVisible && !launching && !moving && !installing && target.Length != 0));
        Activated += (_, _) => Instances?.Active();
        Loaded += async (_, _) =>
        {
            scroll = FindScroll(Rows);
            await loading;
            if (closed) return;
            if (!started && !await BeginSession(start, startup)) return;
            pulse.Start();
            await StartUpdates();
        };
        Closed += (_, _) =>
        {
            closed = true;
            startDecision?.TrySetResult(null);
            Instances?.Detach();
            LoadDiagnostics(false);
            checkingTarget?.Cancel();
            pulse.Stop();
            daily.Stop();
            feedbackSend?.Cancel();
            updateRequest?.Cancel();
            SystemEvents.UserPreferenceChanged -= OnSystemChanged;
            ClearHistory();
            DisposeOverview();
            CancelScan();
        };
    }

    static ScrollViewer? FindScroll(DependencyObject item)
    {
        if (item is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
            if (FindScroll(VisualTreeHelper.GetChild(item, i)) is { } child) return child;
        return null;
    }

    internal void Start(string path) => Start(path, false);

    void Start(string path, bool fast, bool measureAllocation = false, bool overview = false, OverviewState? fromOverview = null)
    {
        if (installing) return;
        DismissRecycle();
        if (fromOverview == null) DisposeOverview();
        else if (scan == fromOverview.Session) scan = null;
        CancelScan();
        folderOverview = overview;
        overviewReturn = fromOverview;
        restoredOverviewDuration = null;
        pages.Clear();
        selectingPage = false;
        stopped = false;
        noticeUntil = 0;
        after = 0;
        if (target != path) bookmarks.Clear();
        target = path;
        allocated = measureAllocation;
        SizeLabel.SetResourceReference(TextBlock.TextProperty, allocated ? "Text.DiskSpace" : "Text.Total");
        Instances?.SetTarget(fromOverview?.Snapshot.Root.Name ?? path);
        Current = null;
        pending = false;
        expanded.Clear();
        ClearRows();
        Search.IsEnabled = true;
        Up.Visibility = fromOverview == null && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 }
            ? Visibility.Visible : Visibility.Collapsed;
        Location.Text = Display.FileLabel(path);
        Free.Text = "";
        nextDriveCheck = 0;
        Bytes.Text = "…";
        Count.Text = "";
        EmptyMessage.Text = T("Loading");
        EmptyMessage.ToolTip = null;
        Skipped.Text = "";
        SetRunning(true);
        UpdateColumns();
        elapsed.Restart();
        requestFast = fast;
        var session = scan = new()
        {
            Fast = fast, Profile = settingsFile, Allocated = allocated, FolderOverview = overview,
            OverviewRoot = fromOverview?.Snapshot.Root.Name, ExclusionRevision = fromOverview?.Snapshot.ExclusionRevision
        };
        BookmarkButton.IsEnabled = true;
        UpdateStatus();
        Fit();
        SendRequest();
        _ = Task.Run(() => session.Run(value => session.Post(value, Dispatcher, frame =>
        {
            if (session != scan || closed || revision != frame.Revision) return;
            PeakBytes = frame.PeakBytes;
            ShowFrame(frame);
        }), error => Dispatcher.BeginInvoke(() =>
        {
            if (closed) return;
            if (session != scan)
            {
                if (overviewReturn is { } saved && saved.Session == session) saved.Failed = true;
                return;
            }
            CancelScan();
            elapsed.Stop();
            SetRunning(false);
            RecordError(ErrorArea.Scan);
            stopped = false;
            Current = new(new(path, [], [], 0, 0, 0), false, false, error);
            ClearRows();
            Search.IsEnabled = false;
            UpdateSummary(Current, 0);
            noticeUntil = 0;
            CheckSelection();
            UpdateStatus();
        }), MemoryLimit));
    }

    void ClearRows()
    {
        ClearSkipped();
        CloseBookmarks();
        ClearMap();
        RefreshBookmarkButton();
        ClearComparison();
        ClearTypes();
        Compare.IsEnabled = Map.IsEnabled = Types.IsEnabled = Largest.IsEnabled = false;
        searchKind = SearchKind.All;
        previousList = null;
        if (fileFilter != null) SetFileMode(null);
        Search.Clear();
        selection = null;
        Rows.ItemsSource = null;
        visible.Clear();
    }

    async void ReadCapacity()
    {
        nextDriveCheck = long.MaxValue;
        var path = target;
        var active = scan;
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || Path.GetPathRoot(path) != path) return;
            var (free, total) = await Task.Run(() =>
            {
                var drive = new DriveInfo(path);
                return (drive.AvailableFreeSpace, drive.TotalSize);
            });
            if (active == scan && path == target && !closed)
                Free.Text = T("Free", Display.Size(free), Display.Size(total));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        finally
        {
            if (active == scan && Free.Text != "") nextDriveCheck = Environment.TickCount64 + 5000;
        }
    }

    void CancelScan()
    {
        HideUsage();
        HideIndex();
        HideExclusions();
        scan?.Dispose();
        scan = null;
        BookmarkButton.IsEnabled = false;
        jump = reveal = null;
        folderRefresh = null;
        updating = null;
        pending = false;
    }

    void SetRunning(bool running)
    {
        string label = T(running ? "Stop" : "Refresh");
        RestartIcon.Text = running ? "\uE71A" : "\uE72C";
        Restart.ToolTip = label + (!running ? " (F5)" : fileFilter == null ? $" ({T("EscapeKey")})" : "");
        AutomationProperties.SetName(Restart, label);
    }

    internal void Stop()
    {
        elapsed.Stop();
        DismissRecycle();
        stopped = true;
        folderRefresh = null;
        noticeUntil = 0;
        Compare.IsEnabled = false;
        SetRunning(false);
        UpdateStatus();
        if (inspecting) UpdateSkipActions();
        if (Current == null)
        {
            CancelScan();
            EmptyMessage.Text = T("Incomplete");
        }
        else RequestView();
    }

    void UpdateStatus()
    {
        bool loading = !stopped && Current?.Scanning != false;
        string message = stopped ? "Incomplete" : loading ? "Loading" :
            Current?.Error ?? (folderOverview ? "OverviewMode" : overviewReturn != null ? "OverviewReadOnly" :
                allocated ? "AllocationSnapshot" : Current?.Watching == true ? "Live" : "Offline");
        bool showNotice = noticeUntil > Environment.TickCount64;
        string text = jump != null || reveal != null ? T("Locating") :
            updating != null ? T(updating) : showNotice ? notice :
            folderRefresh != null ? T("RefreshingFolder", Display.FileLabel(Path.GetFileName(folderRefresh.Scope))) : T(message);
        if (Current?.IndexState is { } index && !stopped && !showNotice && text == T(message))
            text = $"{text} · {T(index)}";
        if (HasExclusions && !showNotice && !stopped && Current?.Error == null)
            text = T("ExclusionActive", Current!.ExclusionCount) + " · " + text;
        if (IndexPanel.IsVisible) RenderIndex();
        if (Status.Text != text)
        {
            Status.Text = text;
            Indicator.SetResourceReference(ShapeFill, loading || folderRefresh != null ? "Fill" :
                stopped || Current?.Watching != true || showNotice && noticeWarning ? "Caution" : "Live");
        }
        RenderFolderMode();
        var time = restoredOverviewDuration ?? elapsed.Elapsed;
        Duration.Text = time.TotalMinutes >= 1 ? time.ToString(@"m\:ss") + " min" :
            time.TotalSeconds.ToString("N1", Display.Culture) + " s";
    }

    static readonly DependencyProperty ShapeFill = System.Windows.Shapes.Shape.FillProperty;

    void Notify(string message, bool warning = false)
    {
        noticeWarning = warning;
        noticeUntil = Environment.TickCount64 + (warning ? 5500 : 2800);
        notice = message;
        UpdateStatus();
    }

    void RequestView(bool delay = false, TreeTarget? locate = null, TreeTarget? show = null)
    {
        if (resettingFilters) return;
        bool navigating = jump != null || reveal != null || locate != null || show != null;
        jump = locate;
        reveal = show;
        if (navigating) UpdateStatus();
        pending = scan != null;
        revision++;
        if (bookmarking)
        {
            bookmarkReport = null;
            BookmarkCopy.IsEnabled = false;
        }
        after = delay ? Environment.TickCount64 + 160 : 0;
        if (pending && !delay) SendRequest();
    }

    void SendRequest()
    {
        pending = false;
        if (inspecting || jump != null || bookmarking)
            scan?.Send(new(revision, target, [], "", sort, descending, stopped, Refresh: folderRefresh, ShowSkipped: inspecting,
                Locate: jump, GroupBelow: preferences.GroupBelow, GroupName: groupName,
                Bookmarks: bookmarking && jump == null ? [.. bookmarks] : null));
        else if (mapScope != null)
            scan?.Send(new(revision, target, [], "", sort, descending, stopped, Refresh: folderRefresh, MapScope: mapScope));
        else if (TypeOverview)
            scan?.Send(new(revision, target, [], "", sort, descending, stopped, Refresh: folderRefresh, Types: typeRequest));
        else if (comparison != null)
            scan?.Send(new(revision, target, [], "", sort, descending, stopped, Compare: comparison, Refresh: folderRefresh,
                HistoryDirectory: HistoryDirectory));
        else if (showingHistory)
            scan?.Send(new(revision, target, [], "", sort, descending, stopped, Refresh: folderRefresh, HistoryOnly: true));
        else if (fileFilter != null)
            scan?.Send(new(revision, target, [], Search.Text.Trim(), Order.Size, true, stopped, Filter: fileFilter, Refresh: folderRefresh));
        else
            scan?.Send(new(revision, target, [.. expanded], Search.Text.Trim(), sort, descending, stopped,
                pages.Count > 0 ? new(pages) : null, Kind: searchKind, Refresh: folderRefresh,
                GroupBelow: preferences.GroupBelow, GroupName: groupName));
    }

    internal void ShowFrame(Frame frame)
    {
        updating = null;
        if (frame.State.Error != null && frame.State.Error != Current?.Error) RecordError(ErrorArea.Scan);
        var snapshot = Current = frame.State;
        if (requestFast && !snapshot.Scanning)
        {
            requestFast = false;
            if (!snapshot.FastNtfs && snapshot.Error == null) Notify(T("FastFallback"));
        }
        if (!snapshot.Scanning || stopped) elapsed.Stop();
        else if (!elapsed.IsRunning) elapsed.Start();
        bool loading = snapshot.Scanning && !stopped;
        if ((loading ? "\uE71A" : "\uE72C") != RestartIcon.Text) SetRunning(loading);
        Location.Text = Display.FileLabel(snapshot.Root.Name);
        Largest.IsEnabled = !folderOverview && scan != null && snapshot.Error == null;
        Map.IsEnabled = Types.IsEnabled = Largest.IsEnabled && !installing;
        if (folderRefresh is { } active)
        {
            if (!snapshot.Watching || snapshot.Error != null)
                folderRefresh = null;
            else if (snapshot.Refresh is { } result && result.Id == active.Id)
            {
                folderRefresh = null;
                Notify(T("Folder" + result.Status, Display.FileLabel(Path.GetFileName(active.Scope))), result.Status != RefreshStatus.Complete);
            }
        }
        Compare.IsEnabled = LiveReady;
        var destination = reveal;
        reveal = null;
        UpdateStatus();
        if (jump is { } wanted)
        {
            RevealEntry(wanted, frame);
            return;
        }
        if (mapScope != null)
        {
            RenderMap(frame.Map);
            return;
        }
        if (bookmarking)
        {
            RenderBookmarks(frame.Bookmarks);
            return;
        }
        if (inspecting)
        {
            RenderSkipped(frame.Skipped);
            return;
        }
        if (TypeOverview)
        {
            Skipped.Text = "";
            RenderTypes(frame.Types);
            return;
        }
        if (comparison != null)
        {
            Skipped.Text = "";
            if (frame.Comparison is { Issue: CompareIssue.None } page && page.Offset != comparison.Offset)
            {
                comparison = comparison with { Offset = page.Offset };
                RequestView();
            }
            RenderComparison(frame.Comparison);
            return;
        }
        if (showingHistory)
        {
            RenderHistory();
            return;
        }
        matches = frame.Table.Matches;
        UpdateSummary(snapshot, frame.Table.Rows.Length);
        bool tree = fileFilter == null && Search.Text.Trim() == "";
        Rows.Tag = fileFilter != null ? "Largest" : tree ? "" : "Search";
        var rows = frame.Table.Rows;
        if (tree && pages.Count != 0)
        {
            // Nach dem Wegfall der letzten Seite auch den Scanprozess auf der neuen Seite halten.
            var shown = rows.Where(r => r.Page is { Offset: > 0 }).ToDictionary(r => r.Page!.Parent, r => r.Page!.Offset);
            if (pages.Count != shown.Count || shown.Any(p => pages.GetValueOrDefault(p.Key) != p.Value))
            {
                pages.Clear();
                foreach (var (parent, start) in shown) pages[parent] = start;
                RequestView();
            }
        }
        scroll ??= FindScroll(Rows);
        var restore = fileFilter == null ? previousList : null;
        if (fileFilter == null) previousList = null;
        bool resetPosition = resetScroll || restore != null;
        var offset = restore?.Offset ?? (resetScroll ? 0 : scroll?.VerticalOffset ?? 0);
        var current = restore?.Selected ?? (resetScroll ? null : Rows.SelectedItem as Row);
        bool selectPage = destination == null && (selection == null ? current?.Page != null : selectingPage);
        var selected = destination?.Path ?? (resetScroll && restore == null ? null : selection ?? current?.Page?.Parent ?? current?.Key);
        bool? folder = destination?.IsFolder ?? (selection == null ? current?.IsFolder : null);
        bool opening = selection != null && !selectPage && expanded.Contains(selection);
        selection = null;
        selectingPage = false;
        resetScroll = false;
        refreshing = true;
        bool replace = UpdateRows(rows) || resetPosition;
        if (selected != null)
        {
            Rows.SelectedIndex = Array.FindIndex(rows, r => selectPage ? r.Page?.Parent == selected :
                r.Key == selected && (folder == null || r.IsFolder == folder));
        }
        refreshing = false;
        MeasureFirstRow();
        CheckSelection();
        if (FolderSnapshot) RenderFolderMode();
        if (restore?.Selected != null && (Largest.IsKeyboardFocused || Types.IsKeyboardFocused || Map.IsKeyboardFocused || Compare.IsKeyboardFocused)) Rows.Focus();
        // Ein verzögertes Zurückscrollen zur alten Liste würde den Sprung wieder verdecken.
        if (destination == null && scroll != null && (replace || Math.Abs(scroll.VerticalOffset - offset) > .01))
            scroll.ScrollToVerticalOffset(offset);
        if (destination != null)
        {
            var path = destination.Path;
            if (path == Current.Root.Name)
            {
                scroll?.ScrollToHome();
                Restart.Focus();
            }
            else if (Rows.SelectedItem is Row selectedRow && selectedRow.FullPath == path)
            {
                Rows.Focus();
                // Erst nach dem Layout kennt die virtualisierte Liste die neuen Zeilenhöhen.
                var request = revision;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    if (revision == request && Rows.IsVisible && Selected(selectedRow))
                        Rows.ScrollIntoView(Rows.SelectedItem);
                });
            }
            else Notify(T("FolderMissing", Display.FileLabel(Path.GetFileName(path))), true);
        }
        else if (opening && Rows.SelectedIndex >= 0 && Rows.Items[Rows.SelectedIndex] is Row { Expanded: true })
        {
            // Auch am unteren Fensterrand muss das erste Kind sichtbar werden.
            int child = Rows.SelectedIndex + 1;
            if (Rows.Items[child] is Row { Page: not null }) child++;
            Rows.ScrollIntoView(Rows.Items[child]);
        }
    }

    // Ein geändertes Byte im Elternordner ändert die Bruchteile aller Geschwister.
    // Die Tabelle benötigt nur den sichtbaren Anteil und die richtige Balkenfarbe.
    static bool SameDisplay(Row old, Row next) => old == next ||
        old.Fraction != next.Fraction && old with { Fraction = next.Fraction } == next &&
        Display.Band(old.Fraction) == Display.Band(next.Fraction) &&
        Display.Share(old.Fraction) == Display.Share(next.Fraction);

    bool UpdateRows(Row[] rows)
    {
        // Beim Öffnen und Schließen verschiebt sich der gesamte nachfolgende Ast.
        // Die gleich gebliebenen Listenelemente samt Mausziel und Fokus behalten.
        int delta = rows.Length - visible.Count;
        int split = 0;
        if (delta != 0)
            while (split < Math.Min(rows.Length, visible.Count) &&
                rows[split].Key == visible[split].Key &&
                rows[split].Page?.Parent == visible[split].Page?.Parent) split++;

        // Bei einer neuen Suche oder umfassender Umsortierung einmal neu binden,
        // statt Tausende einzelne WPF-Benachrichtigungen auszulösen.
        const int limit = 128;
        var changes = new List<int>();
        for (int i = 0; i < rows.Length && changes.Count + Math.Abs(delta) <= limit; i++)
        {
            if (i >= split && i < split + delta) continue;
            if (!SameDisplay(visible[i < split ? i : i - delta], rows[i])) changes.Add(i);
        }
        if (Rows.ItemsSource == null || changes.Count + Math.Abs(delta) > limit)
        {
            Rows.ItemsSource = visible = new(rows);
            return true;
        }

        for (int i = 0; i < -delta; i++) visible.RemoveAt(split);
        for (int i = 0; i < delta; i++) visible.Insert(split + i, rows[split + i]);
        foreach (int i in changes) visible[i] = rows[i];
        return false;
    }

    void UpdateColumns()
    {
        ShowSort();
        foreach (var b in new[] { ByName, BySize, ByShare, ByFiles, BySkipped })
        {
            string key = (string)b.Tag;
            b.Content = T(allocated && b == BySize ? "Allocated" : key) + (sort.ToString() == key ? descending ? "  ↓" : "  ↑" : "");
        }
    }

    void Sort(object sender, RoutedEventArgs e)
    {
        var key = Enum.Parse<Order>((string)((Button)sender).Tag);
        descending = sort == key ? !descending : key != Order.Name;
        sort = key;
        pages.Clear();
        DismissRecycle();
        UpdateColumns();
        RequestView();
    }

    void LargestClick(object sender, RoutedEventArgs e)
    {
        if (Current != null) ShowLargest(Current.Root.Name);
    }

    void ShowLargest(string scope)
    {
        if (folderOverview || scan == null || comparison != null || fileFilter != null || installing || moving || draft != null || resizing != null) return;
        previousList ??= new(Search.Text, Rows.SelectedItem as Row, scroll?.VerticalOffset ?? 0);
        SetFileMode(new(scope));
        FileExtension.Focus();
    }

    void FileBackClick(object sender, RoutedEventArgs e)
    {
        if (fileFilter == null) return;
        SetFileMode(null);
        if (TypeOverview)
        {
            Browser.Visibility = Visibility.Hidden;
            TypeDetails.Visibility = Visibility.Visible;
            TypeRows.Focus();
        }
        else Largest.Focus();
    }

    void SetFileMode(FileFilter? filter)
    {
        DismissRecycle();
        fileFilter = filter;
        filterError = null;
        bool files = filter != null;
        FileScope.Text = Display.FileLabel(filter?.Scope ?? "");
        FileExtensionLabel.Visibility = FileExtension.Visibility = filter?.ExactExtension == null ? Visibility.Visible : Visibility.Collapsed;
        UpdateFileHeading();
        Summary.Visibility = ColumnHeader.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
        FileSummary.Visibility = FileHeader.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        SetSearchName();
        Rows.SetResourceReference(AutomationProperties.NameProperty, files ? "Text.Largest" : "Text.List");
        if (!files)
        {
            FileExtension.Clear();
            FileMinimum.Clear();
        }
        Search.Text = files ? "" : previousList?.Search ?? "";
        selection = null;
        resetScroll = true;
        SetRunning(!stopped && Current?.Scanning != false);
        Fit();
        ClearResults();
        RequestView();
    }

    void ClearResults()
    {
        Rows.ItemsSource = null;
        visible.Clear();
        Count.Text = "";
        EmptyMessage.Text = T(filterError ?? "Searching");
        EmptyMessage.ToolTip = null;
    }

    void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (fileFilter == null) return;
        string extension = FileExtension.Text.Trim();
        if (extension.StartsWith("*.", StringComparison.Ordinal)) extension = extension[1..];
        string size = FileMinimum.Text.Trim().Replace(',', '.');
        const decimal mb = 1024 * 1024;
        decimal value = 0;
        filterError = extension.EndsWith('.') || extension.StartsWith("..", StringComparison.Ordinal) ||
            extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "InvalidExtension" :
            size.Length > 0 && (!decimal.TryParse(size, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
                || value > long.MaxValue / mb) ? "InvalidSize" : null;
        fileFilter = fileFilter with { Extension = extension, MinimumBytes = filterError == null ? (long)decimal.Ceiling(value * mb) : -1 };
        SearchChanged(sender, e);
    }

    bool ShowKinds => !folderOverview && fileFilter == null && !string.IsNullOrWhiteSpace(Search.Text);

    void OpenKinds(object sender, RoutedEventArgs e)
    {
        if (!ShowKinds) return;
        var menu = Menu(Kinds);
        foreach (var kind in Enum.GetValues<SearchKind>())
            AddItem(menu, T(kind.ToString()), () => SelectKind(kind), kind == searchKind);
        menu.Closed += (_, _) =>
        {
            if (Kinds.ContextMenu == menu) Kinds.ContextMenu = null;
        };
        menu.IsOpen = true;
    }

    void SelectKind(SearchKind kind)
    {
        if (!ShowKinds) return;
        Search.Focus();
        if (kind == searchKind) return;
        DismissRecycle();
        searchKind = kind;
        previousList = null;
        resetScroll = true;
        ClearResults();
        Fit();
        RequestView();
    }

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (Clear == null) return;
        DismissRecycle();
        bool search = Search.Text.Length > 0;
        Clear.Visibility = search ? Visibility.Visible : Visibility.Hidden;
        Hint.Visibility = search ? Visibility.Hidden : Visibility.Visible;
        resetScroll = true;
        if (fileFilter != null) ClearResults();
        else
        {
            if (Search.Text != previousList?.Search) previousList = null;
            if (!ShowKinds) searchKind = SearchKind.All;
            if (ShowKinds != (Kinds.Visibility == Visibility.Visible)) Fit();
        }
        RequestView(search || fileFilter != null);
    }

    void ClearClick(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    void RestartClick(object sender, RoutedEventArgs e)
    {
        if (!stopped && Current?.Scanning != false) Stop();
        else RestartCurrent();
    }

    void RestartCurrent()
    {
        if (overviewReturn != null && Current?.Error == "OverviewRulesChanged")
            Start(overviewReturn.Snapshot.Root.Name, false, overview: true);
        else
            Start(target, false, allocated, folderOverview, overviewReturn);
    }

    internal void Toggle(Row row)
    {
        if (!row.HasChildren || scan == null || Search.Text.Trim() != "") return;
        DismissRecycle();
        selection = row.Key;
        selectingPage = false;
        if (expanded.Add(row.Key)) updating = "Opening";
        else
        {
            expanded.Remove(row.Key);
            pages.Remove(row.Key);
            updating = "Busy";
        }
        UpdateStatus();
        RequestView();
    }

    void ToggleClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is Row row) Toggle(row);
    }

    void DoubleClickRow(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Rows, source) is not ListBoxItem { DataContext: Row { Page: null } row }) return;
        for (var item = source; item != null && item is not ListBoxItem; item = VisualTreeHelper.GetParent(item))
            if (item is Button) return;
        OpenRow(row);
    }

    void OpenRow(Row row)
    {
        if (row.HasChildren) Toggle(row);
        else if (folderOverview && row.IsFolder) OpenFolderDetails(row);
        else if (row.IsFolder && Search.Text.Trim() != "")
        {
            if (overviewReturn != null) JumpToResult(row);
            else Start(row.FullPath);
        }
        else OpenInExplorer(row);
    }

    void PickRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Rows, source) is ListBoxItem item) item.IsSelected = true;
        else Rows.SelectedIndex = -1;
    }

    bool CanRefreshFolder => LiveReady && Browser.IsVisible && Browser.IsEnabled && !installing && !moving &&
        fileFilter == null && !RecyclePanel.IsVisible && draft == null && resizing == null;

    void RefreshFolder(Row row)
    {
        if (!CanRefreshFolder || !row.IsFolder || row.Page != null || !Selected(row)) return;
        BeginFolderRefresh(row.FullPath);
    }

    void BeginFolderRefresh(string path)
    {
        folderRefresh = new(revision + 1, path);
        Compare.IsEnabled = false;
        noticeUntil = 0;
        UpdateStatus();
        RequestView();
    }

    void RowMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = !PrepareRowMenu();
    }

    internal bool PrepareRowMenu()
    {
        if (Rows.SelectedItem is not Row { Page: null, IsGroup: false } row) return false;
        var menu = Rows.ContextMenu!;
        menu.Tag = row;
        menu.Resources[MenuItem.SeparatorStyleKey] = FindResource("MenuSeparator");
        menu.Items.Clear();
        menu.FontSize = 15 * Scale.ScaleX;
        if (InResults)
            AddItem(menu, T("SkipJump"), () => JumpToResult(row), shortcut: T("JumpKey")).IsEnabled = CanJump;
        if (row.IsFolder)
        {
            AddItem(menu, T("Largest"), () => ShowLargest(row.FullPath)).IsEnabled = !folderOverview && !installing;
            AddItem(menu, T("Types"), () => ShowTypes(row.FullPath)).IsEnabled = !folderOverview && !installing;
            AddItem(menu, T("Map"), () => ShowMap(row.FullPath)).IsEnabled = !folderOverview && !installing;
            AddItem(menu, T("Compare"), () => ShowComparison(row.FullPath)).IsEnabled = LiveReady && !installing;
            menu.Items.Add(new Separator());
            var refresh = AddItem(menu, T("RefreshFolder"), () => RefreshFolder(row), shortcut: T("RefreshFolderKey"));
            refresh.IsEnabled = CanRefreshFolder;
            refresh.ToolTip = T("RefreshFolderHint");
            ToolTipService.SetShowOnDisabled(refresh, true);
            if (folderOverview)
                AddItem(menu, T("OverviewOpen"), () => OpenFolderDetails(row)).IsEnabled = CanOpenOverview;
            else if (overviewReturn == null)
                AddItem(menu, T("ScanHere"), () => Start(row.FullPath)).IsEnabled = !installing;
            AddItem(menu, T("ExclusionAdd"), () => OpenExclusions(row.FullPath)).IsEnabled = overviewReturn == null && !installing && !moving;
            AddItem(menu, T("PinFolder"), () => PinFolder(row.FullPath, true)).IsEnabled = !installing;
        }
        var measure = AddItem(menu, T("DiskSpace"), () => MeasureSpace(row.FullPath));
        measure.IsEnabled = !FolderSnapshot && !installing && !moving && (!row.IsFolder || CanMeasureTarget);
        AddItem(menu, T("Go"), () => OpenInExplorer(row));
        AddItem(menu, T("Copy"), () => CopyPath(row));
        bool marked = bookmarks.Contains(new(row.FullPath, row.IsFolder));
        AddItem(menu, T(marked ? "BookmarkForget" : "BookmarkAdd"), () => SetBookmark(row, !marked),
            shortcut: T("BookmarkKey")).IsEnabled = CanBookmark;
        menu.Items.Add(new Separator());
        var blocked = RemovalProtection(row) ?? (FolderSnapshot ? T("OverviewReadOnly") :
            allocated ? T("AllocationSnapshot") : preferences.ReadOnly ? T("ReadModeBlocked") : null);
        AddRemoval("RecycleMenu", "DeleteKey", false);
        AddRemoval("PermanentMenu", "PermanentKey", true);

        void AddRemoval(string label, string key, bool permanent)
        {
            var item = AddItem(menu, T(label), () => BeginRecycle(row, permanent), shortcut: T(key));
            item.IsEnabled = !moving && !installing && blocked == null;
            if (blocked == null) return;
            item.ToolTip = blocked;
            ToolTipService.SetShowOnDisabled(item, true);
        }
        return true;
    }

    internal Action<string> SetClipboardText { get; init; } = Clipboard.SetText;

    void CopyPath(Row row)
    {
        if (row.FullPath.Length == 0) return;
        try { SetClipboardText(row.FullPath); Notify(T("Copied")); }
        catch (System.Runtime.InteropServices.ExternalException) { Notify(T("CopyError")); }
    }

    void ShowFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row }) return;
        Rows.SelectedItem = row;
        OpenInExplorer(row);
    }

    async void OpenInExplorer(Row row)
    {
        if (row.FullPath.Length == 0) return;
        try
        {
            await Task.Run(() =>
            {
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Launch(new ProcessStartInfo(explorer, $"/select,\"{row.FullPath}\"") { UseShellExecute = false });
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { Notify(T("ShellError")); }
    }

    void RowKey(object sender, KeyEventArgs e)
    {
        if (Rows.SelectedItem is not Row row) return;
        if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat && row.Page == null && !row.IsGroup)
                SetBookmark(row, !bookmarks.Contains(new(row.FullPath, row.IsFolder)));
            e.Handled = true;
            return;
        }
        // Beim Gedrückthalten darf nach dem Ansichtswechsel kein Explorer-Fenster aufgehen.
        if (e.Key == Key.Enter && (e.IsRepeat || Keyboard.Modifiers == ModifierKeys.Control))
        {
            if (!e.IsRepeat) JumpToResult(row);
            e.Handled = true;
            return;
        }
        var (back, forward) = Rows.FlowDirection == FlowDirection.RightToLeft
            ? (Key.Right, Key.Left) : (Key.Left, Key.Right);
        if (row.Page is { } page)
        {
            if (e.OriginalSource is Button) return;
            if (e.Key == back) ChangePage(page, "1");
            else if (e.Key == forward || e.Key is Key.Enter or Key.Space) ChangePage(page, "2");
            else return;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && !e.IsRepeat)
            BeginRecycle(row, Keyboard.Modifiers == ModifierKeys.Shift);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) CopyPath(row);
        else if (e.Key is Key.Enter or Key.Space) OpenRow(row);
        else if (e.Key == (row.Expanded ? back : forward)) Toggle(row);
        else if (e.Key == back && row.Depth > 0)
        {
            for (int i = Rows.SelectedIndex - 1; i >= 0; i--)
            {
                if (((Row)Rows.Items[i]).Depth >= row.Depth) continue;
                Rows.SelectedIndex = i;
                Rows.ScrollIntoView(Rows.SelectedItem);
                break;
            }
        }
        else return;
        e.Handled = true;
    }

    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (ExclusionPanel.IsVisible)
        {
            if (e.Key == Key.Escape) { CancelExclusions(sender, e); e.Handled = true; }
            return;
        }
        if (IndexPanel.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                CloseIndex(sender, e);
                e.Handled = true;
            }
            return;
        }
        if (UsagePanel.IsVisible)
        {
            if (e.Key == Key.Escape) { HideUsage(); e.Handled = true; }
            return;
        }
        if (draft != null)
        {
            if (e.Key == Key.Escape) { CloseColumns(CancelColumns, e); e.Handled = true; }
            return;
        }
        if (resizing != null && e.Key == Key.Escape && Mouse.Captured is Thumb thumb)
        {
            thumb.CancelDrag();
            e.Handled = true;
            return;
        }
        if (StartupPanel.IsVisible)
        {
            if (e.Key == Key.Escape) { startDecision?.TrySetResult(null); e.Handled = true; }
            return;
        }
        if (!Body.IsEnabled || !Browser.IsEnabled && !installing) return;
        if (installing && e.Key == Key.Escape) CancelDownload();
        else if (installing && (download >= 100 || e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control)) return;
        else if (e.Key == Key.Escape && LanguageList.IsVisible) CloseLanguages();
        else if (e.Key == Key.Escape && Details.IsVisible) BackClick(this, e);
        else if (RecyclePanel.IsVisible)
        {
            if (!moving && !e.IsRepeat && e.Key is Key.Enter or Key.Space)
            {
                if (e.OriginalSource == ConfirmRecycle && ConfirmRecycle.IsKeyboardFocused) return;
                CancelRecycleClick(this, e);
            }
            else if (e.Key == Key.Escape && !moving) CancelRecycleClick(this, e);
            else if (e.Key == Key.Tab) return;
            else if (e.Key == Key.Up) RecycleInfo.LineUp();
            else if (e.Key == Key.Down) RecycleInfo.LineDown();
            else if (e.Key == Key.PageUp) RecycleInfo.PageUp();
            else if (e.Key == Key.PageDown) RecycleInfo.PageDown();
            else if (e.Key == Key.Home) RecycleInfo.ScrollToTop();
            else if (e.Key == Key.End) RecycleInfo.ScrollToBottom();
        }
        else if (e.Key == Key.Escape && (jump != null || reveal != null)) RequestView();
        else if (e.Key == Key.F1) ShowPage(About);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma) ShowPage(Settings);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemPlus or Key.Add) SetZoom(preferences.Zoom + 10);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemMinus or Key.Subtract) SetZoom(preferences.Zoom - 10);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D0 or Key.NumPad0) SetZoom(100);
        else if (Details.IsVisible) return;
        else if (showingHistory && (e.Key == Key.Escape || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt))
        {
            if (comparison != null) CompareBackClick(this, e);
            else if (historyWork != null) HistoryCancelClick(this, e);
            else HistoryBackClick(this, e);
        }
        else if (showingHistory) return;
        else if (bookmarking && e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat) BookmarkCopyClick(this, e);
        }
        else if (bookmarking && (e.Key == Key.Escape || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt))
            BookmarkBackClick(this, e);
        else if (e.Key == Key.M && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!e.IsRepeat) BookmarkClick(this, e);
        }
        else if (inspecting && (e.Key == Key.Escape || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt))
            SkipBackClick(this, e);
        else if (inspecting && e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            if (!e.IsRepeat && SkipRetry.IsEnabled && SkipRows.SelectedItem is SkippedRow row && row.Path != Current?.Root.Name)
                SkipRetryClick(this, e);
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            e.Handled = e.IsRepeat;
            return;
        }
        else if (e.Key == Key.F5) RestartCurrent();
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) Browse(this, e);
        else if (mapScope != null && (e.Key == Key.Escape || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt))
            MapBackClick(this, e);
        else if (mapScope != null && (e.Key == Key.Back || e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt))
            MapUpClick(this, e);
        else if (inspecting || bookmarking || mapScope != null) return;
        else if (TypeOverview && (e.Key == Key.Escape || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt))
            TypeBackClick(this, e);
        else if (TypeOverview) return;
        else if (comparison != null && (e.Key == Key.Escape || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt))
            CompareBackClick(this, e);
        else if (comparison != null) return;
        else if (fileFilter != null && (e.Key == Key.Escape || e.SystemKey is Key.Left or Key.Up && Keyboard.Modifiers == ModifierKeys.Alt))
            FileBackClick(this, e);
        else if (overviewReturn != null && e.SystemKey is Key.Left or Key.Up && Keyboard.Modifiers == ModifierKeys.Alt)
            BackToOverview(this, e);
        else if (e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt) ParentClick(this, e);
        else if (e.Key == Key.Escape && Search.Text != "") Search.Clear();
        else if (e.Key == Key.Escape && !stopped && Current?.Scanning != false) Stop();
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); }
        else return;
        e.Handled = true;
    }

    void ParentClick(object sender, RoutedEventArgs e)
    {
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Current?.Root.Name ?? target)) is { Length: > 0 } parent)
            Start(parent);
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("Choose"), Multiselect = false };
        if (dialog.ShowDialog(this) == true) Start(dialog.FolderName);
    }

    static MenuItem AddItem(ContextMenu menu, string label, Action click, bool active = false,
        string? icon = null, string shortcut = "")
    {
        var item = new MenuItem { Header = label, IsChecked = active, InputGestureText = shortcut };
        if (icon != null) item.Icon = new TextBlock
        {
            Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Margin = new Thickness(0, 0, 12, 0)
        };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
        return item;
    }

    ContextMenu Menu(Button button)
    {
        return button.ContextMenu = new ContextMenu
        {
            PlacementTarget = button, Placement = PlacementMode.Bottom, FontSize = 15 * Scale.ScaleX
        };
    }

    Palette.Contrast? contrast;

    void OnSystemChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (!closed && (preferences.Theme == Scheme.Auto || contrast != null || SystemParameters.HighContrast))
            ApplyColors(Palette.Contrast.Current);
    }, DispatcherPriority.Background);

    internal void ApplyColors(Palette.Contrast? colors)
    {
        bool changed = contrast != colors;
        contrast = colors;
        Palette.Apply(this, Palette.IsDark(preferences.Theme), colors);
        if (changed)
            foreach (Button tile in MapChart.Children) SetTileColor(tile);
    }

    internal void Apply(Preferences p)
    {
        bool regroup = p.GroupBelow != preferences.GroupBelow;
        bool protect = p.ReadOnly && !preferences.ReadOnly;
        preferences = p;
        if (protect)
        {
            DismissRecycle();
            if (Rows.ContextMenu is { } menu)
            {
                menu.IsOpen = false;
                menu.Items.Clear();
                menu.Tag = null;
            }
        }
        ReadMode.IsChecked = p.ReadOnly;
        columns = ColumnSpec.Decode(p.Columns);
        ApplyColors(Palette.Contrast.Current);
        ApplyLanguage(p.Language);
        UpdateTitle();
        ShowChoice(p.Theme.ToString(), AutoMode, LightMode, DarkMode);
        var option = p.GroupOption;
        ShowChoice(option, GroupOff, Group100K, Group1M, Group10M, Group100M);
        var label = p.GroupBelow > 0 ? T("GroupName", T(option)) : "";
        bool relabel = label != groupName;
        groupName = label;
        if (regroup)
        {
            pages.Clear();
            expanded.RemoveWhere(key => key.StartsWith('\0'));
            selectingPage = false;
            selection = null;
        }
        if (scan != null && (regroup || relabel) && mapScope == null && !bookmarking && !inspecting && !TypeOverview && comparison == null &&
            fileFilter == null && !ShowKinds) RequestView();
        Scale.ScaleX = Scale.ScaleY = p.Zoom / 100.0;
        Zoom.Content = (p.Zoom / 100.0).ToString("P0", Display.Culture);
        Larger.IsEnabled = p.Zoom < 160;
        Smaller.IsEnabled = p.Zoom > 90;
        Fit();
    }

    internal async void Change(Func<Preferences, Preferences> edit)
    {
        preferencesChanged = true;
        Apply(edit(preferences));
        var previous = Saving;
        Saving = Task.Run(async () => { await previous; return Preferences.Edit(settingsFile, edit); });
        if (!await Saving && !closed) Notify(T("SaveError"));
    }

    int readModeRevision;

    async void ReadModeClick(object sender, RoutedEventArgs e)
    {
        if (moving || !ReadMode.IsEnabled)
        {
            ReadMode.IsChecked = preferences.ReadOnly;
            return;
        }
        int revision = ++readModeRevision;
        bool enabled = ReadMode.IsChecked == true;
        Change(p => p with { ReadOnly = enabled });
        bool saved = await Saving;
        if (!closed && revision == readModeRevision)
            ReadModeWarning.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
    }

    void GroupClick(object sender, RoutedEventArgs e)
    {
        long size = Preferences.GroupSizes[(string)((Button)sender).Tag];
        Change(p => p with { GroupBelow = size });
    }

    void SmallerClick(object sender, RoutedEventArgs e) => SetZoom(preferences.Zoom - 10);
    void LargerClick(object sender, RoutedEventArgs e) => SetZoom(preferences.Zoom + 10);
    void ResetZoom(object sender, RoutedEventArgs e) => SetZoom(100);
    void SetZoom(int size) => Change(p => p with { Zoom = Math.Clamp(size, 90, 160) });

    void WindowSizeChanged(object sender, SizeChangedEventArgs e) => Fit();

    void Fit()
    {
        if (Body == null) return;
        double width = ActualWidth / Scale.ScaleX;
        bool compact = ActualHeight / Scale.ScaleY < 430;
        bool narrow = width < 670;
        bool icons = narrow;
        Resources["OverviewWrapping"] = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
        Hint.Text = T(folderOverview ? "OverviewSearch" : width < 445 && compact ? "SearchShort" :
            fileFilter == null ? "SearchHint" : "FileHint");
        SetSearchName();
        Grid.SetRow(AnalysisGroup, narrow ? 1 : 0);
        Grid.SetColumn(SummarySize, narrow ? 2 : 3);
        Resources["DetailBackLabel"] = width < 900 ? Visibility.Collapsed : Visibility.Visible;
        BookmarkCopyLabel.Visibility = width < 670 ? Visibility.Collapsed : Visibility.Visible;
        SizeLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        AnalysisGroup.Margin = narrow ? new Thickness(0, 3, 0, 0) : new Thickness(0, 0, 16, 0);
        Largest.Padding = Types.Padding = Map.Padding = Compare.Padding = narrow ? new Thickness(6, 5, 6, 5) : new Thickness(10, 8, 10, 8);
        FitTypes(width);
        if (mapScope != null) FitMap();
        bool stacked = width < 580;
        Resources["SkipReasonWidth"] = stacked ? 0d : 245d;
        Resources["SkipStacked"] = stacked ? Visibility.Visible : Visibility.Collapsed;
        Resources["CompareNameWidth"] = stacked ? new GridLength(0) : new GridLength(1.7, GridUnitType.Star);
        Resources["CompareNameRow"] = stacked ? 0 : 1;
        Resources["CompareNameSpan"] = stacked ? 4 : 1;
        bool stackFilters = width < 660;
        Grid.SetRow(FileFilters, stackFilters ? 1 : 0);
        Grid.SetColumn(FileFilters, stackFilters ? 0 : 1);
        FileFilters.Margin = stackFilters ? new Thickness(0, 5, 0, 2) : new Thickness(14, 0, 0, 0);
        Kinds.Visibility = ShowKinds ? Visibility.Visible : Visibility.Collapsed;
        KindLabel.Text = T(searchKind.ToString());
        AutomationProperties.SetName(Kinds, KindLabel.Text + " · " + T("KindHint"));
        bool split = !compact && width < 720 || ShowKinds && width < 550;
        bool tight = icons && width < 470;
        SearchIcon.Visibility = tight && !split ? Visibility.Collapsed : Visibility.Visible;
        Drives.Padding = Choose.Padding = Hamburger.Padding = tight ? new Thickness(5, 5, 5, 5) : new Thickness(11, 7, 11, 7);
        Restart.Padding = BookmarkButton.Padding = tight ? new Thickness(4) : new Thickness(10, 7, 10, 7);
        if (updateMessage == "UpdateAvailable") RenderUpdate();
        DriveLabel.Visibility = FolderLabel.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Padding = compact ? new Thickness(8, 4, 8, 4) : new Thickness(14, 11, 14, 11);
        Summary.Margin = compact || narrow ? new Thickness(15, 3, 14, 3) : new Thickness(22, 16, 24, 16);
        ActionCard.Padding = compact ? new Thickness(14) : new Thickness(24);
        Location.FontSize = Bytes.FontSize = compact ? 17 : 24;
        PageContent.Margin = compact ? new Thickness(16, 8, 16, 8) : new Thickness(24, 22, 24, 22);
        Divider.Margin = compact ? new Thickness(0, 6, 0, 8) : new Thickness(0, 18, 0, 22);
        Grid.SetColumn(SearchFrame, split ? 0 : 1);
        Grid.SetColumnSpan(SearchFrame, split ? 3 : 1);
        Grid.SetRow(SearchFrame, split ? 1 : 0);
        SearchFrame.Margin = split ? new Thickness(0, compact ? 3 : 7, 0, 0) : icons ? new Thickness(3, 0, 3, 0) : new Thickness(10, 0, 12, 0);
        ArrangeColumns();
        Free.Visibility = width < 670 ? Visibility.Collapsed : Visibility.Visible;
        Duration.Visibility = width < 550 ? Visibility.Collapsed : Visibility.Visible;
    }
}
