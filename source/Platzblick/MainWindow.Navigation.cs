using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    const string SiteUrl = "https://platzblick.uwe.co";
    internal static string ProjectUrl => SiteUrl + Display.Language.Home;
    internal static readonly Version CurrentVersion = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));
    internal static string SourceUrl => "https://github.com/UweKeim/Platzblick/tree/v" + CurrentVersion;
    internal static string NotesUrl => NotesFor(CurrentVersion);
    static string NotesFor(Version version) => SiteUrl + Display.Language.History + "#v" + version;
    internal bool Elevated { get; init; } = IsAdministrator();
    internal Action<ProcessStartInfo> Launch { get; init; } = info =>
        (Process.Start(info) ?? throw new InvalidOperationException()).Dispose();
    bool launching;
    internal bool Launching => launching;
    IInputElement? previousFocus;

    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    void OpenMenu(object sender, RoutedEventArgs e)
    {
        var menu = Menu(Hamburger);
        menu.Resources[MenuItem.SeparatorStyleKey] = FindResource("MenuSeparator");
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = (popup, button, _) =>
        {
            // Bei RTL liegt der Ursprung am rechten Rand der Schaltfläche.
            double x = FlowDirection == FlowDirection.RightToLeft ? -button.Width : button.Width - popup.Width;
            return [
                new(new Point(x, button.Height + 4), PopupPrimaryAxis.Horizontal),
                new(new Point(x, -popup.Height - 4), PopupPrimaryAxis.Horizontal)
            ];
        };
        AddItem(menu, T("NewWindow"), NewWindow, icon: "\uE78B", shortcut: T("NewWindowKey")).IsEnabled = !launching && !installing;
        AddItem(menu, T(Elevated ? "Elevated" : "OpenAdmin"), OpenElevated, icon: "\uEA18").IsEnabled = !Elevated && !launching && !installing;
        AddItem(menu, T("SavedScans"), () => ShowHistory(), icon: "\uE81C").IsEnabled = !launching && !installing;
        menu.Items.Add(new Separator());
        AddItem(menu, T("Settings"), () => ShowPage(Settings), icon: "\uE713", shortcut: T("SettingsKey"));
        if (updateClient != null)
            AddItem(menu, T("CheckUpdates"), () => CheckUpdates(false), icon: "\uE895").IsEnabled = updateRequest == null;
        menu.Items.Add(new Separator());
        AddItem(menu, T("FeedbackMenu"), () => ShowPage(Feedback), icon: "\uED15");
        AddItem(menu, T("About"), () => ShowPage(About), icon: "\uE946", shortcut: "F1");
        menu.Items.Add(new Separator());
        AddItem(menu, T("Exit"), Close, icon: "\uE711");
        if (ActualHeight / Scale.ScaleX < 400)
            foreach (var item in menu.Items.OfType<MenuItem>()) item.Padding = new Thickness(13, 4, 13, 4);
        menu.IsOpen = true;
    }

    void ShowPage(StackPanel page)
    {
        if (feedbackSend != null) return;
        if (jump != null || reveal != null) RequestView();
        DismissRecycle();
        if (Details.Visibility != Visibility.Visible) previousFocus = Keyboard.FocusedElement;
        PageTitle.Text = T(page.Name);
        Welcome.Visibility = page == Welcome ? Visibility.Visible : Visibility.Collapsed;
        WhatsNew.Visibility = page == WhatsNew ? Visibility.Visible : Visibility.Collapsed;
        if (page == WhatsNew) LoadNotes();
        bool startup = page == Welcome || page == WhatsNew;
        Back.Visibility = startup ? Visibility.Collapsed : Visibility.Visible;
        Continue.Visibility = startup ? Visibility.Visible : Visibility.Collapsed;
        if (page == Settings && LanguageOptions.Children.Count == 1) AddLanguageOptions();
        Settings.Visibility = page == Settings ? Visibility.Visible : Visibility.Collapsed;
        About.Visibility = page == About ? Visibility.Visible : Visibility.Collapsed;
        Feedback.Visibility = page == Feedback ? Visibility.Visible : Visibility.Collapsed;
        if (page == Feedback) PrepareFeedback();
        if (page == About)
        {
            VersionText.Text = T("Version", CurrentVersion);
            SourceLink.ToolTip = SourceUrl;
        }
        Browser.Visibility = Visibility.Hidden;
        MapDetails.Visibility = TypeDetails.Visibility = Comparison.Visibility = SkipDetails.Visibility = BookmarkDetails.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
        PageScroll.ScrollToHome();
        (startup ? Continue : Back).Focus();
    }

    void BackClick(object sender, RoutedEventArgs e)
    {
        if (feedbackSend != null)
        {
            feedbackSend.Cancel();
            return;
        }
        Details.Visibility = Visibility.Collapsed;
        (mapScope != null ? MapDetails : bookmarking ? BookmarkDetails : inspecting ? SkipDetails : TypeOverview ? TypeDetails :
            comparison != null || showingHistory ? Comparison : Browser).Visibility = Visibility.Visible;
        if (previousFocus is not UIElement { IsVisible: true } element || !element.Focus())
            (mapScope != null ? MapBack : bookmarking ? BookmarkBack : inspecting ? SkipBack : TypeOverview ? TypeBack :
                comparison != null ? CompareBack : showingHistory ? HistoryBack : Hamburger).Focus();
        previousFocus = null;
    }

    void ThemeClick(object sender, RoutedEventArgs e)
    {
        var choice = Enum.Parse<Scheme>((string)((Button)sender).Tag);
        Change(p => p with { Theme = choice });
    }

    void LanguageClick(object sender, RoutedEventArgs e)
    {
        var choice = LanguageCatalog.Current.ReadProfile((string)((Button)sender).Tag);
        CloseLanguages();
        Change(p => p with { Language = choice });
    }

    static void ShowChoice(string choice, params IEnumerable<Button> options)
    {
        foreach (var b in options)
        {
            bool selected = (string)b.Tag == choice;
            b.SetResourceReference(BackgroundProperty, selected ? "Primary" : "Bar");
            b.SetResourceReference(ForegroundProperty, selected ? "OnPrimary" : "Ink");
            AutomationProperties.SetName(b, b.Content as string ?? T((string)b.Tag));
            AutomationProperties.SetItemStatus(b, selected ? T("Selected") : "");
        }
    }

    void ProjectClick(object sender, RoutedEventArgs e) => RunShell(new(ProjectUrl) { UseShellExecute = true });
    void HistoryClick(object sender, RoutedEventArgs e) => RunShell(new(NotesUrl) { UseShellExecute = true });
    void SourceClick(object sender, RoutedEventArgs e) => RunShell(new(SourceUrl) { UseShellExecute = true });

    void OpenElevated()
    {
        if (Elevated || launching || installing || moving || RecyclePanel.IsVisible) return;
        _ = Elevate(target);
    }

    Task Elevate(string path)
    {
        var command = new ProcessStartInfo(Environment.ProcessPath!) { Verb = "runas", UseShellExecute = true };
        command.ArgumentList.Add(path);
        return RunShellAsync(command);
    }

    void RunShell(ProcessStartInfo command) => _ = RunShellAsync(command);

    async Task RunShellAsync(ProcessStartInfo command)
    {
        if (launching) return;
        launching = true;
        bool elevating = command.Verb == "runas";
        bool enabled = Body.IsEnabled;
        var focus = elevating ? FocusManager.GetFocusedElement(this) : null;
        RenderUpdate();
        try
        {
            if (elevating || command.ArgumentList.Contains("--new-window")) SaveWindow();
            if (command.ArgumentList.Contains("--new-window"))
            {
                await Saving;
                if (closed) return;
            }
            if (!elevating)
            {
                await Task.Run(() => Launch(command));
                if (!closed && notice == T("ProjectError"))
                {
                    noticeUntil = 0;
                    UpdateStatus();
                }
                return;
            }
            var id = Guid.NewGuid();
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, SignalName(id));
            command.ArgumentList.Add(target.Length == 0 && ForceWindow ? "--ready-new" : target.Length == 0 && LastWindow ? "--ready-last" : "--ready");
            command.ArgumentList.Add(id.ToString("N"));
            AdminProgress.Visibility = Visibility.Visible;
            Body.IsEnabled = false;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            await Saving;
            if (closed) return;
            await Task.Run(() => Launch(command));
            if (await Task.Run(() => ready.WaitOne(StartupTimeout)))
            {
                if (!closed) Close();
            }
            else if (!closed) Notify(T("AdminTimeout"));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Notify(T("Cancelled")); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            if (elevating) RecordError(ErrorArea.Start, ex);
            Notify(T(elevating ? "ElevationError" : "ProjectError"));
        }
        finally
        {
            launching = false;
            if (!closed)
            {
                if (elevating)
                {
                    AdminProgress.Visibility = Visibility.Collapsed;
                    Body.IsEnabled = enabled;
                    if (enabled)
                        FocusManager.SetFocusedElement(this, focus is UIElement { IsVisible: true, IsEnabled: true } ? focus : Hamburger);
                }
                RenderUpdate();
            }
        }
    }

    readonly Dictionary<string, int> pages = new(StringComparer.OrdinalIgnoreCase);
    bool selectingPage;
    string? updating;

    bool InResults => fileFilter != null ? Rows.Tag is "Largest" : !string.IsNullOrWhiteSpace(Search.Text) && Rows.Tag is "Search";
    bool CanJump => InResults && scan != null && Browser.IsVisible && Browser.IsEnabled && !pending &&
        !installing && !moving && draft == null && resizing == null && !RecyclePanel.IsVisible;

    void JumpToResult(Row row)
    {
        if (!CanJump || !Selected(row)) return;
        RequestView(locate: new(row.FullPath, row.IsFolder));
    }

    void RevealEntry(TreeTarget wanted, Frame frame)
    {
        var path = wanted.Path;
        bool current = mapScope != null
            ? MapDetails.IsVisible && !installing && SelectedMapTarget == wanted
            : bookmarking
            ? BookmarkDetails.IsVisible && !installing && BookmarkRows.SelectedItem is BookmarkRow mark && mark.Target == wanted
            : inspecting
                ? SkipDetails.IsVisible && !installing && SkipRows.SelectedItem is SkippedRow skip && skip.Path == path
                : CanJump && Rows.SelectedItem is Row row && row.FullPath == path && row.IsFolder == wanted.IsFolder;
        if (!current || frame.Location == null)
        {
            RequestView();
            if (inspecting) RenderSkipped(frame.Skipped);
            if (current) Notify(T("FolderMissing", Display.FileLabel(Path.GetFileName(path))), true);
            return;
        }
        ClearMap();
        CloseBookmarks();
        ClearSkipped();
        previousList = null;
        ClearTypes();
        // Das Leeren der Filter löst TextChanged aus. Erst mit den Zielseiten neu anfordern.
        resettingFilters = true;
        try
        {
            if (fileFilter != null) SetFileMode(null);
            else Search.Clear();
        }
        finally { resettingFilters = false; }
        foreach (var (parent, offset) in frame.Location)
        {
            if (parent != Current!.Root.Name) expanded.Add(parent);
            if (offset > 0) pages[parent] = offset;
            else pages.Remove(parent);
        }
        if (path == Current!.Root.Name) pages.Remove(path);
        selection = null;
        selectingPage = false;
        resetScroll = false;
        RequestView(show: wanted);
    }

    void PageClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row { Page: { } page }, Tag: string action })
            ChangePage(page, action);
    }

    void ChangePage(PageInfo page, string action)
    {
        int next = action switch
        {
            "0" => 0,
            "1" => page.Offset - PageInfo.Limit,
            "2" => page.End,
            _ => (page.Total - 1) / PageInfo.Limit * PageInfo.Limit
        };
        if (next == page.Offset || next < 0 || next >= page.Total || scan == null) return;
        DismissRecycle();
        pages[page.Parent] = next;
        selectingPage = true;
        selection = page.Parent;
        updating = "Busy";
        UpdateStatus();
        RequestView();
    }
}
