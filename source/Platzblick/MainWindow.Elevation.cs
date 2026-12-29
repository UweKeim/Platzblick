using System.Windows;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    internal TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);
    internal static string SignalName(Guid id) => $@"Local\Platzblick-Ready-{id:N}";

    void UpdateTitle() => Title = Elevated ? T("AdminTitle") : "Platzblick";

    internal void ConfirmStartup(Guid id, bool update = false)
    {
        if (Elevated == update) return;
        ContentRendered += Signal;

        void Signal(object? sender, EventArgs args)
        {
            ContentRendered -= Signal;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(SignalName(id), out var ready)) return;
                using (ready)
                    if (ready.Set() && update) _ = UpdateClient.CleanupAsync(id);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                // Bei einem anderen Windows-Konto bleibt das erste Fenster sicherheitshalber offen.
            }
        }
    }
}
