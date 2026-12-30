using System.Windows;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    internal TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);
    internal static string SignalName(Guid id) => $@"Local\Platzblick-Ready-{id:N}";
    TaskCompletionSource<bool>? updateReady;
    Task cleanup = Task.CompletedTask;
    bool adminChild;
    Action? confirmExisting;

    void UpdateTitle() => Title = (Elevated ? T("AdminTitle", CurrentVersion) : $"Platzblick {CurrentVersion}") +
        (preferences.ReadOnly ? " · " + T("ReadMode") : "");

    async void AlwaysAdminClick(object sender, RoutedEventArgs e)
    {
        bool enabled = AlwaysAdmin.IsChecked == true;
        AlwaysAdmin.IsEnabled = false;
        if (!await EditUpdates(s => s with { AlwaysAdmin = enabled })) AlwaysAdmin.IsChecked = !enabled;
        AlwaysAdmin.IsEnabled = true;
    }

    bool NeedsElevation(UpdateSettings settings, bool resume) =>
        !Benchmark && !Elevated && !adminChild && (settings.AlwaysAdmin || resume);

    // Während des ersten Layouts nur bei eindeutigen Rechten und freiem Scanziel
    // beginnen. Dialoge und die Übernahme eines Fensters benötigen ein geladenes Fenster.
    bool TryStartBeforeLayout(string start, UpdateSettings settings)
    {
        if (updateReady != null || NeedsElevation(settings, false)) return false;
        if (Instances != null && Instances.Claim(new System.Windows.Interop.WindowInteropHelper(this).Handle,
            start, LastWindow, ForceWindow, out _) != StartChoice.Start) return false;
        Browser.IsEnabled = true;
        LoadDiagnostics(settings.Diagnostics);
        Start(start);
        return true;
    }

    async Task<bool> BeginSession(string start, Task<UpdateSettings> startup)
    {
        if (updateReady != null) Body.IsEnabled = false;
        var settings = await startup;
        var resume = updateReady != null && await updateReady.Task;
        if (closed) return false;
        LoadDiagnostics(settings.Diagnostics);
        bool ask = NeedsElevation(settings, resume);
        if (ask)
        {
            Body.IsEnabled = false;
            await Task.WhenAny(cleanup, Task.Delay(5000));
            if (closed) return false;
            await Elevate(start);
            if (closed) return false;
        }
        Body.IsEnabled = true;
        if (!await ClaimWindow(start)) return false;
        // Erst das bleibende Fenster startet den Scan und quittiert die Versionshinweise.
        var message = ask ? notice : "";
        Start(start);
        if (message.Length > 0) Notify(message);
        return true;
    }

    internal void ConfirmStartup(Guid id, bool update = false, bool resumeAdmin = false)
    {
        adminChild = !update;
        if (Elevated == update) return;
        if (update) updateReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!update) confirmExisting = () => Signal(this, EventArgs.Empty);
        ContentRendered += Signal;

        void Signal(object? sender, EventArgs args)
        {
            ContentRendered -= Signal;
            confirmExisting = null;
            bool confirmed = false;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(SignalName(id), out var ready)) return;
                using (ready) confirmed = ready.Set();
                if (confirmed && update) cleanup = UpdateClient.CleanupAsync(id);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                // Bei einem anderen Windows-Konto bleibt das erste Fenster sicherheitshalber offen.
            }
            finally { updateReady?.TrySetResult(confirmed && resumeAdmin); }
        }
    }

    UpdateSettings ReadStartupSettings()
    {
        try { return UpdateSettings.Read(settingsFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(Automatic: false); }
    }
}
