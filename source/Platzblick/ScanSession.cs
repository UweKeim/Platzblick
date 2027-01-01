using System.Diagnostics;
using System.Reflection;
using System.Collections.Concurrent;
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
    long GroupBelow = 0, string GroupName = "", TypeRequest? Types = null, TreeTarget[]? Bookmarks = null, string? MapScope = null,
    string? HistoryDirectory = null, bool HistoryOnly = false, string? IndexProfile = null, bool Allocated = false,
    bool FolderOverview = false, string? OverviewRoot = null, string? ExclusionRevision = null);
internal record Frame(long Revision, Snapshot State, View Table, long PeakBytes, ComparePage? Comparison = null,
    SkippedReport? Skipped = null, Dictionary<string, int>? Location = null, TypePage? Types = null, BookmarkReport? Bookmarks = null, SpaceMap? Map = null);

internal sealed record EntryTimes(DateTime? CreatedUtc, DateTime? ModifiedUtc, DateTime? AccessedUtc)
{
    internal static EntryTimes? Read(string path)
    {
        static DateTime? Known(DateTime time) => time > DateTime.FromFileTimeUtc(0) ? time : null;
        try
        {
            // Refresh liefert die Attribute auch für Ordner, ohne Dateiinhalte zu öffnen.
            var info = new FileInfo(path);
            info.Refresh();
            if (info.Attributes == (FileAttributes)(-1)) return null;
            return new(Known(info.CreationTimeUtc), Known(info.LastWriteTimeUtc), Known(info.LastAccessTimeUtc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

// Der vollständige Baum bleibt im Scanprozess. Nur der geöffnete Tooltip
// fordert zusätzlich zu den angezeigten Zeilen die Zeiten eines Eintrags an.
internal sealed class ScanSession : IDisposable
{
    sealed record TimeQuery(long Id, string Path);
    sealed record TimeReply(long Id, EntryTimes? Times);
    sealed record Pending(TimeQuery Query, TaskCompletionSource<EntryTimes?> Result);
    sealed record HistoryQuery(long Id, string Destination, string Scope, FolderCsv? Csv, bool Cancel = false);
    sealed record HistoryReply(long Id, HistorySaveResult Result);
    sealed record PendingHistory(HistoryQuery Query, TaskCompletionSource<HistorySaveResult> Result);

    static Channel<T> Latest<T>() => Channel.CreateBounded<T>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    readonly Channel<bool> wake = Latest<bool>();
    readonly ConcurrentQueue<HistoryQuery> historyCommands = new();
    Request? view;
    Pending? tooltip;
    PendingHistory? history;
    long nextTimeId, nextHistoryId;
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

    // Änderungen der Ansicht können einen Speicherauftrag weder verdrängen noch wiederholen.
    internal void Send(Request request)
    {
        Interlocked.Exchange(ref view, request);
        wake.Writer.TryWrite(true);
    }

    internal async Task<EntryTimes?> ReadTimesAsync(string path)
    {
        if (disposed || !Path.IsPathFullyQualified(path) || path.Contains('\0')) return null;
        var current = new Pending(new(Interlocked.Increment(ref nextTimeId), path),
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        Interlocked.Exchange(ref tooltip, current)?.Result.TrySetResult(null);
        try
        {
            if (!wake.Writer.TryWrite(true)) return null;
            return await current.Result.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException) { return null; }
        finally { Interlocked.CompareExchange(ref tooltip, null, current); }
    }

    internal async Task<HistorySaveResult> SaveHistoryAsync(string destination, string scope, CancellationToken token, FolderCsv? csv = null)
    {
        if (disposed) return new(HistorySaveStatus.Unavailable);
        var current = new PendingHistory(new(Interlocked.Increment(ref nextHistoryId), destination, scope, csv),
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref history, current, null) != null) return new(HistorySaveStatus.Unavailable);
        try
        {
            if (token.IsCancellationRequested) return new(HistorySaveStatus.Canceled);
            historyCommands.Enqueue(current.Query);
            if (!wake.Writer.TryWrite(true)) return new(HistorySaveStatus.Unavailable);
            using var cancel = token.Register(() =>
            {
                historyCommands.Enqueue(current.Query with { Cancel = true });
                wake.Writer.TryWrite(true);
            });
            return await current.Result.Task.ConfigureAwait(false);
        }
        finally { Interlocked.CompareExchange(ref history, null, current); }
    }

    void CompleteRequests()
    {
        wake.Writer.TryComplete();
        Interlocked.Exchange(ref tooltip, null)?.Result.TrySetResult(null);
        Interlocked.Exchange(ref history, null)?.Result.TrySetResult(new(HistorySaveStatus.Unavailable));
    }

    public void Dispose()
    {
        disposed = true;
        CompleteRequests();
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

    internal static string WorkerExe => Assembly.GetEntryAssembly() == typeof(Bootstrap).Assembly &&
            !string.Equals(Path.GetFileName(Environment.ProcessPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
                ? Environment.ProcessPath! : Path.Join(AppContext.BaseDirectory, "Platzblick.exe");
    internal bool Fast { get; init; }
    internal bool Allocated { get; init; }
    internal string? Profile { get; init; }
    internal bool FolderOverview { get; init; }
    internal string? OverviewRoot { get; init; }
    internal string? ExclusionRevision { get; init; }

    internal async Task Run(Action<Frame> receive, Action<string> failed, Func<Process, bool> memoryLimit)
    {
        var error = "Interrupted";
        try
        {
            if (disposed) return;
            using var worker = Process.Start(new ProcessStartInfo(WorkerExe, Fast ? "--worker-fast" : "--worker")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            })!;
            ProcessId = worker.Id;
            var write = Task.Run(async () =>
            {
                using var input = worker.StandardInput;
                long sent = 0;
                await foreach (var _ in wake.Reader.ReadAllAsync())
                {
                    if (disposed) break;
                    if (Interlocked.Exchange(ref view, null) is { } request)
                        input.WriteLine(JsonSerializer.Serialize(request with {
                            IndexProfile = Profile, Allocated = Allocated, FolderOverview = FolderOverview,
                            OverviewRoot = OverviewRoot, ExclusionRevision = ExclusionRevision
                        }));
                    if (Volatile.Read(ref tooltip) is { } current && current.Query.Id != sent)
                    {
                        sent = current.Query.Id;
                        input.WriteLine("?" + JsonSerializer.Serialize(current.Query));
                    }
                    while (historyCommands.TryDequeue(out var query))
                        input.WriteLine("!" + JsonSerializer.Serialize(query));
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
                    if (line.StartsWith('?'))
                    {
                        var reply = JsonSerializer.Deserialize<TimeReply>(line.AsSpan(1))!;
                        if (Volatile.Read(ref tooltip) is { } current && current.Query.Id == reply.Id)
                            current.Result.TrySetResult(reply.Times);
                    }
                    else if (line.StartsWith('!'))
                    {
                        var reply = JsonSerializer.Deserialize<HistoryReply>(line.AsSpan(1))!;
                        if (Volatile.Read(ref history) is { } current && current.Query.Id == reply.Id)
                            current.Result.TrySetResult(reply.Result);
                    }
                    else receive(JsonSerializer.Deserialize<Frame>(line)!);
                    read = worker.StandardOutput.ReadLineAsync();
                }
            }
            finally
            {
                CompleteRequests();
                await write;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        if (!disposed)
        {
            CompleteRequests();
            failed(error);
        }
    }

    // EOF beendet den Prozess auch dann, wenn das Hauptfenster unerwartet verschwindet.
    internal static int Work(bool fast = false)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        var output = TextWriter.Synchronized(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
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

        ConcurrentDictionary<string, string>? links = null;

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
                    if (command.HistoryOnly || command.ShowSkipped || command.Locate != null || command.Bookmarks != null || command.MapScope != null)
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
                        comparison ??= new(command.HistoryDirectory is { } directory ? new ScanHistory(directory) : null);
                        page = comparison.Build(command.Stop ? snapshot with { Watching = false } : snapshot, compare, token);
                        table = new([], 0);
                    }
                    else
                    {
                        comparison = null;
                        table = Views.Build(snapshot.Root, new(command.Expanded, StringComparer.OrdinalIgnoreCase),
                            command.Search, command.Sort, command.Descending, token, command.Pages, command.Filter,
                            command.FolderOverview ? SearchKind.Folders : command.Kind,
                            command.GroupBelow, command.GroupName);
                    }
                    if (links != null)
                    {
                        for (int i = 0; i < table.Rows.Length; i++)
                        {
                            var row = table.Rows[i];
                            links.TryGetValue(row.FullPath, out var owner);
                            table.Rows[i] = row with { IsAllocated = true, AllocatedTo = owner };
                        }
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

        // Eine langsame Freigabe darf weder Render noch Eingabe anhalten. Nur eine
        // Abfrage läuft, höchstens die neueste wartet. EOF wartet auf keine von beiden.
        async Task ReadTimes(ChannelReader<TimeQuery> reader)
        {
            await foreach (var query in reader.ReadAllAsync())
            {
                var reply = new TimeReply(query.Id, EntryTimes.Read(query.Path));
                try { output.WriteLine("?" + JsonSerializer.Serialize(reply)); }
                catch (IOException) { return; }
            }
        }

        Channel<TimeQuery>? times = null;
        CancellationTokenSource? activeSave = null;
        Task<HistorySaveResult>? saving = null;
        long activeSaveId = 0;
        void ReplyHistory(long id, HistorySaveResult result)
        {
            try { output.WriteLine("!" + JsonSerializer.Serialize(new HistoryReply(id, result))); }
            catch (IOException) { }
        }

        new Thread(Render) { IsBackground = true, Name = "Ansicht" }.Start();
        while (input.ReadLine() is { } line)
        {
            if (line.StartsWith('!'))
            {
                var query = JsonSerializer.Deserialize<HistoryQuery>(line.AsSpan(1))!;
                if (query.Cancel)
                {
                    if (query.Id == activeSaveId) activeSave?.Cancel();
                    continue;
                }
                if (saving is { IsCompleted: false })
                {
                    ReplyHistory(query.Id, new(HistorySaveStatus.Unavailable));
                    continue;
                }
                Snapshot? snapshot;
                lock (gate)
                    snapshot = request is { Stop: false } && (request.Refresh == null || request.Refresh.Id == latest?.Refresh?.Id)
                        ? latest : null;
                activeSave?.Dispose();
                activeSave = CancellationTokenSource.CreateLinkedTokenSource(scan.Token);
                activeSaveId = query.Id;
                var token = activeSave.Token;
                saving = Task.Run(() => query.Csv is { } csv
                    ? csv.Save(snapshot, query.Scope, query.Destination, token)
                    : new ScanHistory(query.Destination).Save(snapshot, query.Scope, token));
                _ = saving.ContinueWith(done => ReplyHistory(query.Id, done.IsCompletedSuccessfully ? done.Result : new(HistorySaveStatus.Failed)),
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                continue;
            }
            if (line.StartsWith('?'))
            {
                if (times == null)
                {
                    times = Latest<TimeQuery>();
                    _ = Task.Run(() => ReadTimes(times.Reader));
                }
                times.Writer.TryWrite(JsonSerializer.Deserialize<TimeQuery>(line.AsSpan(1))!);
                continue;
            }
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
                    try
                    {
                        if (next.FolderOverview)
                            await Scanner.RunFolderOverviewAsync(path, Publish, scan.Token, next.IndexProfile);
                        else if (next.OverviewRoot != null)
                            await Scanner.RunFolderDetailsAsync(path, Publish, scan.Token, next.IndexProfile, next.OverviewRoot, next.ExclusionRevision);
                        else if (next.Allocated)
                        {
                            links = new(StringComparer.Ordinal);
                            Scanner.RunAllocated(path, Publish, scan.Token, (name, owner) => links[name] = owner, next.IndexProfile);
                        }
                        else await Scanner.RunAsync(path, Publish, scan.Token, TakeRefresh, fast, next.IndexProfile);
                    }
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
        if (saving != null) Task.WaitAny([saving], 1000);
        return 0;
    }
}
