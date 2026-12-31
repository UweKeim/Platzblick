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
        if (args is ["--worker-fast"]) return ScanSession.Work(true);
        if (args is ["--usage"]) return MainWindow.UsageWorker();
        if (args is ["--install-update", ..])
        {
            if (args is not [_, var key] || !Guid.TryParseExact(key, "N", out var job) ||
                CreateUpdateClient(returnToAdmin: true) is not { } installer) return 1;
            return UpdateHandoff.RunAsync(job, installer).GetAwaiter().GetResult();
        }
        string? profile = null;
        bool benchmark = args is ["--benchmark", ..];
        bool separate = args is ["--new-window", _];
        string start;
        try
        {
            if (benchmark)
            {
                if (args is not [_, var key, var fixture] || !Guid.TryParseExact(key, "N", out var run) ||
                    !Path.IsPathFullyQualified(fixture)) return 1;
                start = WindowInstances.Normalize(fixture);
                if (start == Path.GetPathRoot(start)) return 1;
                profile = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Platzblick.Benchmarks", run.ToString("N"), "Anzeige.txt");
            }
            else start = WindowInstances.Normalize(separate ? args[1] : args.FirstOrDefault() ?? Path.GetPathRoot(Environment.SystemDirectory)!);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return 1; }

        var client = benchmark ? null : CreateUpdateClient();
        profile ??= Preferences.DefaultFile(client != null);
        var instances = new WindowInstances(profile, MainWindow.IsAdministrator());
        if ((args.Length <= 1 || benchmark) && instances.TryReuse(start, args.Length == 0, profile)) return 0;
        var placement = Task.Run(() => WindowPlace.Read(profile + ".window.json"));
        var app = new Application();
        var window = new MainWindow(start, client, profile)
        {
            Instances = instances,
            Benchmark = benchmark,
            LastWindow = args.Length == 0 || args is [_, "--ready-last", _],
            ForceWindow = separate || args is [_, "--ready-new" or "--updated" or "--updated-admin", _]
        };
        if (args is [_, "--ready" or "--ready-last" or "--ready-new" or "--updated" or "--updated-admin", var id]
            && Guid.TryParseExact(id, "N", out var signal))
            window.ConfirmStartup(signal, args[1] is "--updated" or "--updated-admin", args[1] == "--updated-admin");
        window.RememberWindow(placement);
        var code = app.Run(window);
        window.Saving.GetAwaiter().GetResult();
        return code;
    }
}
