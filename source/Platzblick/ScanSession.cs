using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Platzblick.Core;

namespace Platzblick;

internal record Request(long Revision, string Path, string[] Expanded, string Search, Order Sort, bool Descending, bool Stop,
    Dictionary<string, int>? Pages = null);
internal record Frame(long Revision, Snapshot State, View Table, long PeakBytes);

// Der vollständige Baum bleibt im Scanprozess. Über die
// lokalen Standardstreams gehen nur Ansichtsanforderungen und die angezeigten Zeilen.
internal sealed class ScanSession : IDisposable
{
    readonly Channel<Request> requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    volatile bool disposed;
    internal int ProcessId { get; private set; }

    internal void Send(Request request) => requests.Writer.TryWrite(request);

    public void Dispose()
    {
        disposed = true;
        requests.Writer.TryComplete();
    }

    internal async Task Run(Action<Frame> receive, Action failed)
    {
        string exe = Assembly.GetEntryAssembly() == typeof(Bootstrap).Assembly &&
            !string.Equals(Path.GetFileName(Environment.ProcessPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
                ? Environment.ProcessPath! : Path.Join(AppContext.BaseDirectory, "Platzblick.exe");
        try
        {
            if (disposed) return;
            using var worker = Process.Start(new ProcessStartInfo(exe, "--worker")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            })!;
            ProcessId = worker.Id;
            var write = Task.Run(async () =>
            {
                using var input = worker.StandardInput;
                await foreach (var request in requests.Reader.ReadAllAsync())
                {
                    if (disposed) break;
                    input.WriteLine(JsonSerializer.Serialize(request));
                    input.Flush();
                }
            });
            try
            {
                while (!disposed && worker.StandardOutput.ReadLine() is { } line)
                    receive(JsonSerializer.Deserialize<Frame>(line)!);
            }
            finally
            {
                requests.Writer.TryComplete();
                await write;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        if (!disposed) failed();
    }

    // EOF beendet den Prozess auch dann, wenn das Hauptfenster unerwartet verschwindet.
    internal static int Work()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var process = Process.GetCurrentProcess();
        var scan = new CancellationTokenSource();
        var changed = new AutoResetEvent(false);
        var gate = new object();
        Snapshot? latest = null;
        Request? request = null;
        CancellationTokenSource? active = null;
        string? path = null;

        void Publish(Snapshot state)
        {
            lock (gate) latest = state;
            changed.Set();
        }

        void Render()
        {
            while (true)
            {
                changed.WaitOne();
                Request command;
                Snapshot snapshot;
                CancellationToken token;
                lock (gate)
                {
                    if (latest == null || request == null) continue;
                    command = request;
                    snapshot = latest;
                    active?.Dispose();
                    active = new();
                    token = active.Token;
                }
                try
                {
                    var table = Views.Build(snapshot.Root, new(command.Expanded, StringComparer.OrdinalIgnoreCase),
                        command.Search, command.Sort, command.Descending, token, command.Pages);
                    var state = snapshot with { Root = snapshot.Root with { Files = [], Folders = [] } };
                    process.Refresh();
                    var line = JsonSerializer.Serialize(new Frame(command.Revision, state, table, process.PeakWorkingSet64));
                    if (!token.IsCancellationRequested) output.WriteLine(line);
                    // Häufige Änderungen dürfen keine ununterbrochene Volltextsuche auslösen.
                    if (command.Search.Length > 0) token.WaitHandle.WaitOne(450);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (IOException) { return; }
            }
        }

        new Thread(Render) { IsBackground = true, Name = "Ansicht" }.Start();
        while (input.ReadLine() is { } line)
        {
            var next = JsonSerializer.Deserialize<Request>(line)!;
            lock (gate)
            {
                request = next;
                active?.Cancel();
            }
            if (next.Stop) scan.Cancel();
            if (path == null)
            {
                path = next.Path;
                _ = Task.Run(async () =>
                {
                    try { await Scanner.RunAsync(path, Publish, scan.Token); }
                    catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
                    {
                        Publish(new(new(path, [], [], 0, 0, 1), false, false, "Failed"));
                    }
                });
            }
            changed.Set();
        }
        lock (gate) active?.Cancel();
        scan.Cancel();
        return 0;
    }
}
