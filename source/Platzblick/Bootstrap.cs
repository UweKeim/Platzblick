using System.Windows;

namespace Platzblick;

internal static class Bootstrap
{
    internal static IUpdateClient? CreateUpdateClient(bool returnToAdmin = false) =>
#if PLATZBLICK_OFFICIAL
        new UpdateClient { ReturnToAdmin = returnToAdmin };
#else
        null;
#endif

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--worker"]) return ScanSession.Work();
        if (args is ["--install-update", ..])
        {
            if (args is not [_, var key] || !Guid.TryParseExact(key, "N", out var job) ||
                CreateUpdateClient(returnToAdmin: true) is not { } client) return 1;
            return UpdateHandoff.RunAsync(job, client).GetAwaiter().GetResult();
        }
        var app = new Application();
        var window = new MainWindow(args.FirstOrDefault() ?? Path.GetPathRoot(Environment.SystemDirectory)!, CreateUpdateClient());
        if (args is [_, "--ready" or "--updated" or "--updated-admin", var id] && Guid.TryParseExact(id, "N", out var signal))
            window.ConfirmStartup(signal, args[1] != "--ready", args[1] == "--updated-admin");
        var code = app.Run(window);
        window.Saving.GetAwaiter().GetResult();
        return code;
    }
}
