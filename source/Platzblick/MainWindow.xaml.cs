using System.Collections.ObjectModel;
using System.Diagnostics;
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
    ScrollViewer? scroll;
    bool resetScroll, refreshing;

    public static readonly DependencyProperty ShareWidthProperty =
        DependencyProperty.Register(nameof(ShareWidth), typeof(GridLength), typeof(MainWindow));
    public static readonly DependencyProperty FileWidthProperty =
        DependencyProperty.Register(nameof(FileWidth), typeof(GridLength), typeof(MainWindow));
    public GridLength ShareWidth { get => (GridLength)GetValue(ShareWidthProperty); set => SetValue(ShareWidthProperty, value); }
    public GridLength FileWidth { get => (GridLength)GetValue(FileWidthProperty); set => SetValue(FileWidthProperty, value); }

    internal MainWindow(string start, IUpdateClient? client, string? settings = null)
    {
        updateClient = client;
        settingsFile = settings ?? Preferences.DefaultFile(client != null);
        var loading = Task.Run(() => Preferences.Read(settingsFile));
        var startup = Task.Run(ReadStartupSettings);
        InitializeComponent();
        if (client == null) AutomaticUpdates.Visibility = Visibility.Collapsed;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .94);
        SourceInitialized += async (_, _) =>
        {
            if (Instances != null) Browser.IsEnabled = false;
            Apply(loading.IsCompletedSuccessfully ? loading.Result : preferences);
            SystemEvents.UserPreferenceChanged += OnSystemChanged;
            var saved = await loading;
            if (!closed && !preferencesChanged && saved != preferences) Apply(saved);
        };
        pulse.Tick += (_, _) =>
        {
            if (Environment.TickCount64 >= nextDriveCheck) ReadCapacity();
            if (pending && Environment.TickCount64 >= after) SendRequest();
            UpdateStatus();
        };
        Rows.SelectionChanged += (_, _) => { if (!refreshing) CheckSelection(); };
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
                !StartupPanel.IsVisible && !launching && !moving && !installing && target.Length != 0));
        Activated += (_, _) => Instances?.Active();
        Loaded += async (_, _) =>
        {
            scroll = FindScroll(Rows);
            await loading;
            if (!closed) await BeginSession(start, startup);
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

    internal void Start(string path)
    {
        if (installing) return;
        DismissRecycle();
        CancelScan();
        pages.Clear();
        selectingPage = false;
        stopped = false;
        noticeUntil = 0;
        after = 0;
        target = path;
        Instances?.SetTarget(path);
        Current = null;
        pending = false;
        expanded.Clear();
        ClearRows();
        Search.IsEnabled = true;
        Up.Visibility = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 }
            ? Visibility.Visible : Visibility.Collapsed;
        Location.Text = path;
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
        var session = scan = new();
        SendRequest();
        _ = Task.Run(() => session.Run(value => session.Post(value, Dispatcher, frame =>
        {
            if (session != scan || closed || revision != frame.Revision) return;
            PeakBytes = frame.PeakBytes;
            ShowFrame(frame);
        }), error => Dispatcher.BeginInvoke(() =>
        {
            if (session != scan || closed) return;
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
        scan?.Dispose();
        scan = null;
        updating = null;
        pending = false;
    }

    void SetRunning(bool running)
    {
        string label = T(running ? "Stop" : "Refresh");
        RestartIcon.Text = running ? "\uE71A" : "\uE72C";
        Restart.ToolTip = label + (running ? " (Esc)" : " (F5)");
        AutomationProperties.SetName(Restart, label);
    }

    internal void Stop()
    {
        elapsed.Stop();
        DismissRecycle();
        stopped = true;
        SetRunning(false);
        UpdateStatus();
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
            Current?.Error ?? (Current?.Watching == true ? "Live" : "Offline");
        string text = updating != null ? T(updating) : noticeUntil > Environment.TickCount64 ? notice : T(message);
        if (Status.Text != text)
        {
            Status.Text = text;
            Indicator.SetResourceReference(ShapeFill, loading ? "Fill" : stopped || Current?.Watching != true ? "Caution" : "Live");
        }
        var time = elapsed.Elapsed;
        Duration.Text = time.TotalMinutes >= 1 ? time.ToString(@"m\:ss") + " min" :
            time.TotalSeconds.ToString("N1", Display.Culture) + " s";
    }

    static readonly DependencyProperty ShapeFill = System.Windows.Shapes.Shape.FillProperty;

    void Notify(string message)
    {
        noticeUntil = Environment.TickCount64 + 2800;
        notice = message;
        UpdateStatus();
    }

    void RequestView(bool delay = false)
    {
        pending = scan != null;
        revision++;
        after = delay ? Environment.TickCount64 + 160 : 0;
        if (pending && !delay) SendRequest();
    }

    void SendRequest()
    {
        pending = false;
        scan?.Send(new(revision, target, [.. expanded], Search.Text.Trim(), sort, descending, stopped, pages.Count > 0 ? new(pages) : null));
    }

    internal void ShowFrame(Frame frame)
    {
        updating = null;
        if (frame.State.Error != null && frame.State.Error != Current?.Error) RecordError(ErrorArea.Scan);
        var snapshot = Current = frame.State;
        if (!snapshot.Scanning || stopped) elapsed.Stop();
        else if (!elapsed.IsRunning) elapsed.Start();
        bool loading = snapshot.Scanning && !stopped;
        if ((loading ? "\uE71A" : "\uE72C") != RestartIcon.Text) SetRunning(loading);
        Location.Text = snapshot.Root.Name;
        matches = frame.Table.Matches;
        UpdateSummary(snapshot, frame.Table.Rows.Length);
        UpdateStatus();
        var term = Search.Text.Trim();
        var view = frame.Table;
        Rows.Tag = term == "" ? "" : "Search";
        var rows = view.Rows;
        if (term == "" && pages.Count != 0)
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
        bool resetPosition = resetScroll;
        var offset = resetScroll ? 0 : scroll?.VerticalOffset ?? 0;
        var current = Rows.SelectedItem as Row;
        bool selectPage = selection == null ? current?.Page != null : selectingPage;
        var selected = resetScroll ? null : selection ?? current?.Page?.Parent ?? current?.FullPath;
        bool opening = selection != null && !selectPage && expanded.Contains(selection);
        selection = null;
        selectingPage = false;
        resetScroll = false;
        refreshing = true;
        bool replace = UpdateRows(rows) || resetPosition;
        if (selected != null)
        {
            Rows.SelectedIndex = Array.FindIndex(rows, r => string.Equals(
                selectPage ? r.Page?.Parent : r.FullPath, selected, StringComparison.Ordinal));
        }
        refreshing = false;
        MeasureFirstRow();
        CheckSelection();
        if (scroll != null && (replace || Math.Abs(scroll.VerticalOffset - offset) > .01)) scroll.ScrollToVerticalOffset(offset);
        if (opening && Rows.SelectedIndex >= 0 && Rows.Items[Rows.SelectedIndex] is Row { Expanded: true })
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
                rows[split].FullPath == visible[split].FullPath &&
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
        foreach (var b in new[] { ByName, BySize, ByShare, ByFiles })
        {
            string key = (string)b.Tag;
            b.Content = T(key) + (sort.ToString() == key ? descending ? "  ↓" : "  ↑" : "");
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

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (Clear == null) return;
        DismissRecycle();
        bool search = Search.Text.Length > 0;
        Clear.Visibility = search ? Visibility.Visible : Visibility.Hidden;
        Hint.Visibility = search ? Visibility.Hidden : Visibility.Visible;
        resetScroll = true;
        RequestView(search);
    }

    void ClearClick(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    void RestartClick(object sender, RoutedEventArgs e)
    {
        if (!stopped && Current?.Scanning != false) Stop();
        else Start(target);
    }

    internal void Toggle(Row row)
    {
        if (!row.HasChildren || scan == null || Search.Text.Trim() != "") return;
        DismissRecycle();
        selection = row.FullPath;
        selectingPage = false;
        if (expanded.Add(row.FullPath)) updating = "Opening";
        else
        {
            expanded.Remove(row.FullPath);
            pages.Remove(row.FullPath);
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
        if (row.HasChildren) Toggle(row);
        else if (row.IsFolder && Search.Text.Trim() != "") Start(row.FullPath);
        else OpenInExplorer(row);
    }

    void PickRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Rows, source) is ListBoxItem item) item.IsSelected = true;
        else Rows.SelectedIndex = -1;
    }

    void RowMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = !PrepareRowMenu();
    }

    internal bool PrepareRowMenu()
    {
        if (Rows.SelectedItem is not Row { Page: null } row) return false;
        var menu = Rows.ContextMenu!;
        menu.Tag = row;
        menu.Items.Clear();
        menu.FontSize = 15 * Scale.ScaleX;
        if (row.IsFolder) AddItem(menu, T("ScanHere"), () => Start(row.FullPath)).IsEnabled = !installing;
        AddItem(menu, T("Go"), () => OpenInExplorer(row));
        AddItem(menu, T("Copy"), () => CopyPath(row));
        AddItem(menu, T("RecycleMenu"), () => BeginRecycle(row), shortcut: T("DeleteKey")).IsEnabled = !moving && !installing;
        AddItem(menu, T("PermanentMenu"), () => BeginRecycle(row, true), shortcut: T("PermanentKey")).IsEnabled = !moving && !installing;
        return true;
    }

    void CopyPath(Row row)
    {
        try { Clipboard.SetText(row.FullPath); Notify(T("Copied")); }
        catch (System.Runtime.InteropServices.ExternalException) { Notify(T("CopyError")); }
    }

    async void OpenInExplorer(Row row)
    {
        try
        {
            await Task.Run(() =>
            {
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, $"/select,\"{row.FullPath}\"") { UseShellExecute = false })?.Dispose();
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { Notify(T("ShellError")); }
    }

    void RowKey(object sender, KeyEventArgs e)
    {
        if (Rows.SelectedItem is not Row row) return;
        if (row.Page is { } page)
        {
            if (e.OriginalSource is Button) return;
            if (e.Key == Key.Left) ChangePage(page, "1");
            else if (e.Key is Key.Right or Key.Enter or Key.Space) ChangePage(page, "2");
            else return;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && !e.IsRepeat)
            BeginRecycle(row, Keyboard.Modifiers == ModifierKeys.Shift);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) CopyPath(row);
        else if (e.Key is Key.Enter or Key.Space)
        {
            if (row.HasChildren) Toggle(row);
            else if (row.IsFolder && Search.Text.Trim() != "") Start(row.FullPath);
            else OpenInExplorer(row);
        }
        else if (e.Key == Key.Left && row.Expanded || e.Key == Key.Right && !row.Expanded) Toggle(row);
        else if (e.Key == Key.Left && row.Depth > 0)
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
        if (StartupPanel.IsVisible)
        {
            if (e.Key == Key.Escape) { startDecision?.TrySetResult(null); e.Handled = true; }
            return;
        }
        if (!Body.IsEnabled || !Browser.IsEnabled && !installing) return;
        if (installing && e.Key == Key.Escape) CancelDownload();
        else if (installing && (download >= 100 || e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control)) return;
        else if (e.Key == Key.Escape && Details.IsVisible) BackClick(this, e);
        else if (RecyclePanel.IsVisible)
        {
            if (!moving && !e.IsRepeat && e.Key is Key.Enter or Key.Space)
            {
                if (e.OriginalSource == ConfirmRecycle && ConfirmRecycle.IsKeyboardFocused) return;
                CancelRecycleClick(this, e);
            }
            else if (e.Key == Key.Escape && !moving) CancelRecycleClick(this, e);
            else if (e.Key is Key.Tab or Key.Up or Key.Down or Key.PageUp or Key.PageDown) return;
        }
        else if (e.Key == Key.F1) ShowPage(About);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma) ShowPage(Settings);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemPlus or Key.Add) SetZoom(preferences.Zoom + 10);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemMinus or Key.Subtract) SetZoom(preferences.Zoom - 10);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D0 or Key.NumPad0) SetZoom(100);
        else if (Details.IsVisible) return;
        else if (e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt) ParentClick(this, e);
        else if (e.Key == Key.Escape && Search.Text != "") Search.Clear();
        else if (e.Key == Key.Escape && !stopped && Current?.Scanning != false) Stop();
        else if (e.Key == Key.F5) Start(target);
        else if (Keyboard.Modifiers != ModifierKeys.Control) return;
        else if (e.Key == Key.F) { Search.Focus(); Search.SelectAll(); }
        else if (e.Key == Key.O) Browse(this, e);
        else return;
        e.Handled = true;
    }

    void ParentClick(object sender, RoutedEventArgs e)
    {
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Location.Text)) is { Length: > 0 } parent)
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

    async void DriveMenu(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Drives);
        try
        {
            var drives = await Task.Run(Directory.GetLogicalDrives);
            if (closed) return;
            foreach (var d in drives) AddItem(menu, d, () => Start(d), d == target);
            menu.IsOpen = true;
        }
        catch (IOException) { Notify(T("NoDrives")); }
    }

    void OnSystemChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (!closed && preferences.Theme == Scheme.Auto) Palette.Apply(this, Palette.IsDark(Scheme.Auto));
    });

    internal void Apply(Preferences p)
    {
        preferences = p;
        Palette.Apply(this, Palette.IsDark(p.Theme));
        ApplyLanguage(p.Language);
        ShowChoice(p.Theme.ToString(), AutoMode, LightMode, DarkMode);
        ShowChoice(p.Language.ToString(), SystemLanguage, GermanLanguage, EnglishLanguage);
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
        bool icons = compact && width < 670;
        Hint.Text = T(width < 445 && compact ? "SearchShort" : "SearchHint");
        bool split = !compact && width < 670;
        Tag = width < 530 ? "Narrow" : "";
        DriveLabel.Visibility = FolderLabel.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Padding = compact ? new Thickness(8, 4, 8, 4) : new Thickness(14, 11, 14, 11);
        Summary.Margin = compact ? new Thickness(15, 3, 14, 3) : new Thickness(22, 16, 24, 16);
        ActionCard.Padding = compact ? new Thickness(14) : new Thickness(24);
        Location.FontSize = Bytes.FontSize = compact ? 17 : 24;
        PageContent.Margin = compact ? new Thickness(16, 8, 16, 8) : new Thickness(24, 22, 24, 22);
        Divider.Margin = compact ? new Thickness(0, 6, 0, 8) : new Thickness(0, 18, 0, 22);
        Grid.SetColumn(SearchFrame, split ? 0 : 1);
        Grid.SetColumnSpan(SearchFrame, split ? 3 : 1);
        Grid.SetRow(SearchFrame, split ? 1 : 0);
        SearchFrame.Margin = split ? new Thickness(0, 7, 0, 0) : icons ? new Thickness(3, 0, 3, 0) : new Thickness(10, 0, 12, 0);
        ShareWidth = ShareColumn.Width = new GridLength(width < 510 ? 0 : width < 735 ? 84 : Math.Clamp(width * .23, 140, 320));
        FileWidth = FilesColumn.Width = new GridLength(width < 650 ? 0 : 118);
        ByFiles.Visibility = FileWidth.Value == 0 ? Visibility.Collapsed : Visibility.Visible;
        ByShare.Visibility = ShareWidth.Value == 0 ? Visibility.Collapsed : Visibility.Visible;
        Free.Visibility = width < 670 ? Visibility.Collapsed : Visibility.Visible;
        Duration.Visibility = width < 550 ? Visibility.Collapsed : Visibility.Visible;
    }
}
