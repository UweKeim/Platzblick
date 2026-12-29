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

    void UpdateTitle() => Title = Elevated ? T("AdminTitle", CurrentVersion) : $"Platzblick {CurrentVersion}";

    async void AlwaysAdminClick(object sender, RoutedEventArgs e)
    {
        bool enabled = AlwaysAdmin.IsChecked == true;
        AlwaysAdmin.IsEnabled = false;
        if (!await EditUpdates(s => s with { AlwaysAdmin = enabled })) AlwaysAdmin.IsChecked = !enabled;
        AlwaysAdmin.IsEnabled = true;
    }

    async Task BeginSession(string start, Task<UpdateSettings> startup)
    {
        if (updateReady != null) Body.IsEnabled = false;
        var settings = await startup;
        var resume = updateReady != null && await updateReady.Task;
        if (closed) return;
        LoadDiagnostics(settings.Diagnostics);
        bool ask = !Benchmark && !Elevated && !adminChild && (settings.AlwaysAdmin || resume);
        if (ask)
        {
            Body.IsEnabled = false;
            await Task.WhenAny(cleanup, Task.Delay(5000));
            if (closed) return;
            await Elevate(start);
            if (closed) return;
        }
        Body.IsEnabled = true;
        if (!await ClaimWindow(start)) return;
        // Erst das bleibende Fenster startet den Scan und quittiert die Versionshinweise.
        var message = ask ? notice : "";
        Start(start);
        if (message.Length > 0) Notify(message);
        pulse.Start();
        await StartUpdates();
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
