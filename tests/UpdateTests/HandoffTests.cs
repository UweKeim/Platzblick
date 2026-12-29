using Platzblick;

internal sealed class HandoffTests : IUpdateClient
{
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), "Platzblick Ä 07");
    static readonly Version Version = new(99, 0, 0);
    internal int Calls;
    internal bool Wait, Fail;

    public Task<Version?> CheckAsync(CancellationToken token) => throw new InvalidOperationException();

    public async Task InstallAsync(Version version, string path, IProgress<int> progress, CancellationToken token)
    {
        if (MainWindow.IsAdministrator() || version != Version || path != Folder) throw new InvalidOperationException();
        Calls++;
        progress.Report(42);
        if (Wait) await Task.Delay(-1, token);
        if (Fail) throw new IOException();
        progress.Report(100);
    }

    internal static async Task Test(bool explorer)
    {
        using var cancel = new CancellationTokenSource();
        var values = new List<int>();
        bool abort = false;
        var report = new Track(n => { values.Add(n); if (n == 42 && abort) cancel.Cancel(); });
        if (explorer)
        {
            await UpdateHandoff.InstallAsync(Version, Folder, report, default);
            if (!values.SequenceEqual([42, 100])) throw new Exception("Explorer");
            Console.WriteLine("Explorer OK");
            return;
        }

        Task<int>? helper = null;
        var test = new HandoffTests();
        var timeout = TimeSpan.FromSeconds(10);
        void Start(Guid id) => helper = Task.Run(() => UpdateHandoff.RunAsync(id, test));
        async Task Failed(Action<Guid> launch, TimeSpan wait, CancellationToken token = default)
        {
            try { await UpdateHandoff.InstallAsync(Version, Folder, report, token, launch, wait); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException) { return; }
            throw new Exception("Fehler erwartet");
        }
        await Failed(Start, timeout, new(true));
        await Failed(_ => throw new IOException(), timeout);
        await Failed(_ => { }, TimeSpan.FromMilliseconds(150));
        if (helper != null) throw new Exception("Vorzeitiger Start");
        foreach (var scenario in new[] { "abbruch", "fehler", "erfolg" })
        {
            values.Clear();
            abort = test.Wait = scenario == "abbruch";
            test.Fail = scenario == "fehler";
            if (abort || test.Fail) await Failed(Start, timeout, abort ? cancel.Token : default);
            else await UpdateHandoff.InstallAsync(Version, Folder, report, default, Start, timeout);
            if (await helper!.WaitAsync(timeout) != (abort || test.Fail ? 1 : 0) ||
                !values.SequenceEqual(abort || test.Fail ? [42] : [42, 100])) throw new Exception(scenario);
        }
        if (test.Calls != 3) throw new Exception("Mehrfacher Start");
        Console.WriteLine("Update-Prozess, Abbruch, Fehler, Neuversuch und Fortschritt geprüft.");
    }
}
