using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    readonly IUpdateClient? updateClient;
    internal Func<Version, string, IProgress<int>, CancellationToken, Task> InstallAsUser { get; init; } = UpdateHandoff.InstallAsync;
    readonly DispatcherTimer daily = new() { Interval = TimeSpan.FromHours(1) };
    CancellationTokenSource? updateRequest;
    Version? available;
    string? updateMessage;
    bool installing, automaticCheck;
    int download;

    void LoadNotes()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("Platzblick.releases.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var release = catalog.RootElement.EnumerateArray().FirstOrDefault(r => r.GetProperty("version").GetString() == CurrentVersion.ToString());
        static string Text(JsonElement item) => LanguageCatalog.Current.ReleaseText(item, Display.Language);
        if (release.ValueKind == JsonValueKind.Object)
        {
            NewsTitle.Text = Text(release.GetProperty("title"));
            NewsChanges.Text = string.Join("\n\n", release.GetProperty("changes").EnumerateArray().Take(3)
                .Select(Text));
        }
        else NewsTitle.Text = T("Version", CurrentVersion);
        NewsLink.ToolTip = NotesUrl;
        PageTitle.Text = T("WhatsNew", CurrentVersion);
    }

    async Task<bool> EditUpdates(Func<UpdateSettings, UpdateSettings> edit)
    {
        var previous = Saving;
        Saving = Task.Run(async () => { await previous; return UpdateSettings.Edit(settingsFile, edit); });
        bool saved = await Saving;
        if (!saved && !closed) Notify(T("SaveError"));
        return saved;
    }

    async Task StartUpdates()
    {
        UpdateSettings state = new();
        bool legacy = false;
        bool saved = await EditUpdates(current =>
        {
            state = current;
            legacy = current.Seen == null && File.Exists(settingsFile);
            return current.Seen >= CurrentVersion ? current : current with { Seen = CurrentVersion };
        });
        if (closed) return;
        if ((state.Seen == null || state.Seen < CurrentVersion) && !Details.IsVisible && !RecyclePanel.IsVisible)
        {
            if (state.Seen == null && !legacy) ShowPage(Welcome);
            else if (!state.HideNews) ShowPage(WhatsNew);
        }
        SetNewsPreference(state.HideNews);
        AlwaysAdmin.IsChecked = state.AlwaysAdmin;
        AlwaysAdmin.IsEnabled = true;
        LoadDiagnostics(state.Diagnostics);
        if (updateClient == null) return;
        AutomaticUpdates.IsChecked = state.Automatic;
        AutomaticUpdates.IsEnabled = true;
        if (state.Available > CurrentVersion)
        {
            available = state.Available;
            updateMessage = "UpdateAvailable";
            RenderUpdate();
        }
        if (saved)
        {
            daily.Tick += (_, _) => CheckUpdates(true);
            daily.Start();
            CheckUpdates(true);
        }
    }

    void SetNewsPreference(bool hidden)
    {
        HideNews.IsChecked = hidden;
        ShowNews.IsChecked = !hidden;
        HideNews.IsEnabled = ShowNews.IsEnabled = true;
    }

    async void NewsPreferenceClick(object sender, RoutedEventArgs e)
    {
        bool hidden = sender == HideNews ? HideNews.IsChecked == true : ShowNews.IsChecked != true;
        HideNews.IsEnabled = ShowNews.IsEnabled = false;
        bool saved = await EditUpdates(s => s with { HideNews = hidden });
        SetNewsPreference(saved ? hidden : !hidden);
    }

    async void AutomaticUpdatesClick(object sender, RoutedEventArgs e)
    {
        bool enabled = AutomaticUpdates.IsChecked == true;
        if (!enabled && automaticCheck) updateRequest?.Cancel();
        if (!await EditUpdates(s => s with { Automatic = enabled })) AutomaticUpdates.IsChecked = !enabled;
        else if (enabled && !closed) CheckUpdates(true);
    }

    async void CheckUpdates(bool automatic)
    {
        if (updateClient == null || closed || updateRequest != null || automatic && AutomaticUpdates.IsChecked != true) return;
        using var request = updateRequest = new CancellationTokenSource();
        automaticCheck = automatic;
        try
        {
            if (automatic)
            {
                bool due = false;
                bool saved = await EditUpdates(s =>
                {
                    var now = DateTime.UtcNow;
                    due = s.Automatic && (s.Checked > now || now - s.Checked >= TimeSpan.FromDays(1));
                    return due ? s with { Checked = now } : s;
                });
                if (!saved || !due || request.IsCancellationRequested) return;
                RenderUpdate();
            }
            else
            {
                updateMessage = "CheckingUpdates";
                RenderUpdate();
            }
            var found = await updateClient.CheckAsync(request.Token);
            if (request.IsCancellationRequested) return;
            available = found > CurrentVersion ? found : null;
            updateMessage = available != null ? "UpdateAvailable" : automatic ? null : "UpToDate";
            var result = available;
            await EditUpdates(s => s with { Checked = DateTime.UtcNow, Available = result });
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) RecordError(ErrorArea.Update, ex);
            if (!automatic && !request.IsCancellationRequested) updateMessage = "CheckFailed";
        }
        finally
        {
            automaticCheck = false;
            updateRequest = null;
            if (!closed) RenderUpdate();
        }
    }

    void RenderUpdate()
    {
        SkipButton.IsEnabled = !installing;
        BookmarkButton.IsEnabled = !installing && scan != null;
        if (bookmarking) UpdateBookmarkActions();
        if (inspecting) UpdateSkipActions();
        Map.IsEnabled = Types.IsEnabled = !installing && Largest.IsEnabled;
        if (mapScope != null) UpdateMapActions();
        if (TypeOverview) UpdateTypeActions();
        UpdateBar.Visibility = updateMessage != null && !RecyclePanel.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (updateMessage == null) return;
        UpdateText.Text = updateMessage switch
        {
            "UpdateAvailable" when ActualWidth / Scale.ScaleX < 500 && ActualHeight / Scale.ScaleY < 430 =>
                available!.ToString(),
            "UpdateAvailable" => T(updateMessage, available!),
            "Downloading" => T(updateMessage, download),
            _ => T(updateMessage)
        };
        UpdateText.ToolTip = updateMessage == "UpdateAvailable" ? T(updateMessage, available!) : null;
        bool retry = updateMessage is "InstallFailed" or "UserUpdateFailed" or "UpdateCancelled" or "CloseOtherWindows";
        bool offer = available != null && (retry || updateMessage == "UpdateAvailable");
        InstallUpdate.Content = T(retry ? "RetryUpdate" : "InstallUpdate");
        InstallUpdate.ToolTip = Elevated ? T("UpdateAdmin") : InstallUpdate.Content;
        System.Windows.Automation.AutomationProperties.SetHelpText(InstallUpdate, (string)InstallUpdate.ToolTip);
        InstallUpdate.Visibility = offer ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdate.IsEnabled = updateRequest == null && !launching;
        DismissUpdate.IsEnabled = !installing || download < 100 && updateRequest?.IsCancellationRequested == false;
        bool cancel = installing || updateMessage == "CheckingUpdates";
        string label = T(cancel ? "Cancel" : "DismissUpdate");
        DismissUpdate.Content = cancel ? label : DismissIcon;
        DismissUpdate.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(DismissUpdate, label);
    }

    void DismissUpdateClick(object sender, RoutedEventArgs e)
    {
        if (installing) CancelDownload();
        else
        {
            if (updateMessage == "CheckingUpdates") updateRequest?.Cancel();
            updateMessage = null;
            RenderUpdate();
        }
    }

    void CancelDownload()
    {
        if (download >= 100) return;
        updateRequest?.Cancel();
        updateMessage = "Cancelling";
        RenderUpdate();
    }

    async void InstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (updateClient == null || closed || launching || moving || RecyclePanel.IsVisible || updateRequest != null ||
            available == null || !InstallUpdate.IsVisible) return;
        if (Instances?.TryBeginUpdate() == false)
        {
            updateMessage = "CloseOtherWindows";
            RenderUpdate();
            return;
        }
        using var request = updateRequest = new CancellationTokenSource();
        installing = true;
        if (jump != null || reveal != null) RequestView();
        Drives.IsEnabled = Choose.IsEnabled = Up.IsEnabled = Restart.IsEnabled = Hamburger.IsEnabled = Settings.IsEnabled = false;
        updateMessage = "Downloading";
        download = 0;
        RenderUpdate();
        DismissUpdate.Focus();
        var progress = new Progress<int>(value =>
        {
            if (updateRequest != request || request.IsCancellationRequested) return;
            download = value;
            if (value >= 100)
            {
                updateMessage = "Installing";
                Browser.IsEnabled = Details.IsEnabled = false;
            }
            RenderUpdate();
        });
        try
        {
            SaveWindow();
            await Saving;
            request.Token.ThrowIfCancellationRequested();
            if (Elevated) await InstallAsUser(available, target, progress, request.Token);
            else await updateClient.InstallAsync(available, target, progress, request.Token);
            installing = false;
            Close();
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) RecordError(ErrorArea.Update, ex);
            updateMessage = request.IsCancellationRequested ? "UpdateCancelled" : Elevated ? "UserUpdateFailed" : "InstallFailed";
        }
        finally
        {
            installing = false;
            Instances?.EndUpdate();
            updateRequest = null;
            if (!closed)
            {
                Browser.IsEnabled = Details.IsEnabled = true;
                Drives.IsEnabled = Choose.IsEnabled = Up.IsEnabled = Restart.IsEnabled = Hamburger.IsEnabled = Settings.IsEnabled = true;
                RenderUpdate();
            }
        }
    }
}
