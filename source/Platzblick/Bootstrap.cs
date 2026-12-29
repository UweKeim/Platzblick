using System.Windows;

namespace Platzblick;

internal static class Bootstrap
{
    internal static IUpdateClient? CreateUpdateClient() =>
#if PLATZBLICK_OFFICIAL
        new UpdateClient();
#else
        null;
#endif

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--worker"]) return ScanSession.Work();
        var app = new Application();
        var window = new MainWindow(args.FirstOrDefault() ?? Path.GetPathRoot(Environment.SystemDirectory)!, CreateUpdateClient());
        if (args is [_, "--ready" or "--updated", var id] && Guid.TryParseExact(id, "N", out var signal))
            window.ConfirmStartup(signal, args[1] == "--updated");
        var code = app.Run(window);
        window.Saving.GetAwaiter().GetResult();
        return code;
    }
}
