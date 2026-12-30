using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Threading;
using Platzblick.Core;

namespace Platzblick;

internal record Request(long Revision, string Path, string[] Expanded, string Search, Order Sort, bool Descending, bool Stop,
    Dictionary<string, int>? Pages = null, FileFilter? Filter = null, SearchKind Kind = SearchKind.All,
    CompareRequest? Compare = null, RefreshRequest? Refresh = null, bool ShowSkipped = false, TreeTarget? Locate = null,
    long GroupBelow = 0, string GroupName = "", TypeRequest? Types = null, TreeTarget[]? Bookmarks = null, string? MapScope = null);
internal record Frame(long Revision, Snapshot State, View Table, long PeakBytes, ComparePage? Comparison = null,
    SkippedReport? Skipped = null, Dictionary<string, int>? Location = null, TypePage? Types = null, BookmarkReport? Bookmarks = null, SpaceMap? Map = null);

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

    // Pro Scan darf nur eine Rückmeldung auf den Dispatcher warten.
    Frame? waiting;
    internal void Post(Frame frame, Dispatcher dispatcher, Action<Frame> show)
    {
        if (Interlocked.Exchange(ref waiting, frame) != null) return;
        dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            var latest = Interlocked.Exchange(ref waiting, null)!;
            if (!disposed) show(latest);
        });
    }

    internal void Send(Request request) => requests.Writer.TryWrite(request);

    public void Dispose()
    {
        disposed = true;
        requests.Writer.TryComplete();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Size, Load;
        public ulong Physical, FreePhysical, Commit, FreeCommit, Virtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal static bool LowMemory(long used, ulong physical, ulong free, ulong commit, ulong remaining)
    {
        const ulong mib = 1024 * 1024;
        // Auch beim Neuaufbau nach einem Überlauf Platz für Windows lassen.
        return used >= 256 * (long)mib &&
            ((ulong)used > physical / 2 || free < Math.Min(physical / 20, 1024 * mib) ||
             remaining < Math.Min(commit / 20, 1024 * mib));
    }

    internal static bool MemoryLimitReached(Process worker)
    {
        var status = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status)) return false;
        worker.Refresh();
        return LowMemory(worker.PrivateMemorySize64, status.Physical, status.FreePhysical, status.Commit, status.FreeCommit);
    }

    internal async Task Run(Action<Frame> receive, Action<string> failed, Func<Process, bool> memoryLimit)
    {
        var error = "Interrupted";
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
                var check = Task.Delay(1000);
                var read = worker.StandardOutput.ReadLineAsync();
                while (!disposed)
                {
                    if (check.IsCompleted || await Task.WhenAny(read, check) == check)
                    {
                        if (memoryLimit(worker))
                        {
                            error = "ScanMemory";
                            worker.Kill();
                            break;
                        }
                        check = Task.Delay(1000);
                    }
                    if (!read.IsCompleted) continue;
                    if (await read is not { } line) break;
                    receive(JsonSerializer.Deserialize<Frame>(line)!);
                    read = worker.StandardOutput.ReadLineAsync();
                }
            }
            finally
            {
                requests.Writer.TryComplete();
                await write;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        if (!disposed) failed(error);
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

        // Jede Ansicht enthält den noch offenen Auftrag. Sortieren oder Suchen darf
        // ihn weder aus der begrenzten Warteschlange verdrängen noch doppelt ausführen.
        long handledRefresh = 0;
        RefreshRequest? TakeRefresh()
        {
            lock (gate)
            {
                if (request?.Refresh is not { } next || next.Id <= handledRefresh) return null;
                handledRefresh = next.Id;
                return next;
            }
        }

        void Render()
        {
            FolderComparison? comparison = null;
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
                    View table;
                    ComparePage? page = null;
                    TypePage? types = null;
                    SkippedReport? report = null;
                    Dictionary<string, int>? location = null;
                    BookmarkReport? bookmarks = null;
                    SpaceMap? map = null;
                    if (command.ShowSkipped || command.Locate != null || command.Bookmarks != null || command.MapScope != null)
                    {
                        comparison = null;
                        if (command.ShowSkipped) report = SkippedReport.Build(snapshot.Root, token);
                        if (command.Locate is { } target)
                            location = Views.LocateEntry(snapshot.Root, target.Path, target.IsFolder, command.Sort,
                                command.Descending, token, command.GroupBelow, command.GroupName);
                        else if (command.Bookmarks is { } targets)
                            bookmarks = BookmarkReport.Build(snapshot.Root, targets, token);
                        else if (command.MapScope is { } scope)
                            map = SpaceMap.Build(snapshot.Root, scope, token);
                        table = new([], 0);
                    }
                    else if (command.Types is { } typeRequest)
                    {
                        comparison = null;
                        types = FileTypes.Build(snapshot.Root, typeRequest, token);
                        table = new([], 0);
                    }
                    else if (command.Compare is { } compare)
                    {
                        comparison ??= new();
                        page = comparison.Build(command.Stop ? snapshot with { Watching = false } : snapshot, compare, token);
                        table = new([], 0);
                    }
                    else
                    {
                        comparison = null;
                        table = Views.Build(snapshot.Root, new(command.Expanded, StringComparer.OrdinalIgnoreCase),
                            command.Search, command.Sort, command.Descending, token, command.Pages, command.Filter, command.Kind,
                            command.GroupBelow, command.GroupName);
                    }
                    var state = snapshot with { Root = snapshot.Root with { Files = [], Folders = [] } };
                    process.Refresh();
                    var line = JsonSerializer.Serialize(new Frame(command.Revision, state, table, process.PeakWorkingSet64, page, report, location, types, bookmarks, map));
                    if (!token.IsCancellationRequested) output.WriteLine(line);
                    // Häufige Änderungen dürfen keine ununterbrochene Suche oder Auswertung auslösen.
                    if (command.Search.Length > 0 || command.Filter != null || command.Types != null || command.Bookmarks != null || command.MapScope != null) token.WaitHandle.WaitOne(450);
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
                    try { await Scanner.RunAsync(path, Publish, scan.Token, TakeRefresh); }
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
