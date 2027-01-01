using System.IO.Enumeration;

namespace Platzblick.Core;

public static partial class Scanner
{
    // Windows FILE_ATTRIBUTE_RECALL_ON_OPEN und FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS.
    private const FileAttributes Offline = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
    private const FileAttributes Skip = FileAttributes.ReparsePoint | Offline;

    public static Task RunAsync(string path, Action<Snapshot> publish, CancellationToken token,
        Func<RefreshRequest?>? nextRefresh) => RunAsync(path, publish, token, nextRefresh, false);

    public static Task RunAsync(string path, Action<Snapshot> publish, CancellationToken token,
        Func<RefreshRequest?>? nextRefresh = null, bool fastNtfs = false)
        => RunAsync(path, publish, token, nextRefresh, fastNtfs, null);

    public static Task RunAsync(string path, Action<Snapshot> publish, CancellationToken token,
        Func<RefreshRequest?>? nextRefresh, bool fastNtfs, string? profile)
        => RunIndexed(path, publish, token, nextRefresh, fastNtfs, profile, NtfsJournal.Open);

    public static Task RunFolderOverviewAsync(string path, Action<Snapshot> publish, CancellationToken token, string? profile)
        => RunIndexed(path, publish, token, null, false, profile, NtfsJournal.Open, folderOverview: true);

    public static Task RunFolderDetailsAsync(string path, Action<Snapshot> publish, CancellationToken token,
        string? profile, string overviewRoot, string? exclusionRevision)
        => RunIndexed(path, publish, token, null, false, profile, NtfsJournal.Open,
            overviewRoot: overviewRoot, exclusionRevision: exclusionRevision);

    // Eine Messung pro Ziel, ohne Live-Abgleich oder logischen Index. Die erste Zuordnung
    // eines Hardlinks gilt für den ganzen Baum, unabhängig von Sortierung und Suchfiltern.
    public static void RunAllocated(string path, Action<Snapshot> publish, CancellationToken token,
        Action<string, string> rememberLink, string? profile = null)
    {
        token.ThrowIfCancellationRequested();
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (ScanExclusions.Load(profile, path) is not { } exclusions)
        {
            publish(new(new(path, [], [], 0, 0, 0), false, false, "ExclusionReadError"));
            return;
        }
        var root = new Node(path, null);
        var names = new string?[4096];
        var buffer = new NameBuffer();
        var owners = new Dictionary<DiskUsage.Identity, string>();
        var dirty = new HashSet<Node>();
        var batch = new Batch { Full = true };
        var jobs = new List<Job> { new(path, root) };
        var nextUpdate = Environment.TickCount64 + 250;
        string? error = null;

        void Report(bool scanning)
        {
            token.ThrowIfCancellationRequested();
            foreach (var node in dirty.OrderByDescending(n => n.Depth)) node.Sum();
            dirty.Clear();
            publish(new(root.View, scanning, false, error) { ExclusionCount = exclusions.Count, ExclusionRevision = exclusions.Revision });
            nextUpdate = Environment.TickCount64 + 250;
        }

        Report(true);
        while (jobs.Count > 0)
        {
            var next = new List<Job>();
            foreach (var job in jobs)
            {
                token.ThrowIfCancellationRequested();
                var jobPath = job.ResolvePath();
                var listing = Read(jobPath, path.Length, names, buffer, false, false, null, exclusions, token);
                if (job.Target == root) error = listing.Error;
                listing.Folders.Sort(StringComparer.Ordinal);
                listing.Files.Sort((a, b) => a.NameSpan.SequenceCompareTo(b.NameSpan));
                listing.Bytes = 0;
                int count = 0;
                for (int i = 0; i < listing.Files.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var file = listing.Files[i];
                    var full = Path.Join(jobPath, file.NameSpan);
                    if (DiskUsage.ReadFile(full) is not { } entry)
                    {
                        listing.Omit(SkipReason.Other);
                        continue;
                    }
                    var bytes = entry.Space;
                    if (entry.Link is { } id)
                    {
                        if (!owners.TryAdd(id, full)) bytes = 0;
                        rememberLink(full, owners[id]);
                    }
                    listing.Files[count++] = file.WithBytes(bytes);
                    listing.Bytes += bytes;
                }
                listing.Files.RemoveRange(count, listing.Files.Count - count);
                job.Target.Apply(jobPath, listing, batch, next, dirty);
                if (Environment.TickCount64 >= nextUpdate) Report(true);
            }
            jobs = next;
        }
        Report(false);
    }

    internal static async Task RunIndexed(string path, Action<Snapshot> publish, CancellationToken token,
        Func<RefreshRequest?>? nextRefresh, bool fastNtfs, string? profile, Func<string, IIndexJournal?> open,
        bool folderOverview = false, string? overviewRoot = null, string? exclusionRevision = null)
    {
        token.ThrowIfCancellationRequested();
        bool readOnlySnapshot = folderOverview || overviewRoot != null;
        bool rootFilesOnly = false;
        int detailRootLength = 0;
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (overviewRoot == null)
                CheckDirectory(path);
            else
            {
                overviewRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(overviewRoot));
                var prefix = Path.EndsInDirectorySeparator(overviewRoot) ? overviewRoot : overviewRoot + Path.DirectorySeparatorChar;
                rootFilesOnly = path.Equals(overviewRoot, StringComparison.OrdinalIgnoreCase);
                if (!rootFilesOnly &&
                    (path.Length <= prefix.Length || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    throw new ScanException("ScanChoose");
                detailRootLength = overviewRoot.Length;
            }
        }
        catch (Exception ex) when (FileError(ex))
        {
            publish(new(Unreadable(path, ex), false, false, ErrorKey(ex)));
            return;
        }

        if (ScanExclusions.Load(profile, overviewRoot ?? path) is not { } exclusions)
        {
            publish(new(new(path, [], [], 0, 0, 0), false, false, "ExclusionReadError"));
            return;
        }
        if (overviewRoot != null && (exclusions.Revision != exclusionRevision ||
            exclusions.UnderExcludedFolder(Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar)))
        {
            publish(new(new(path, [], [], 0, 0, 0), false, false, "OverviewRulesChanged"));
            return;
        }
        fastNtfs = fastNtfs && IsLocalNtfs(path);
        var changes = new Changes(exclusions);
        using var watcher = readOnlySnapshot ? null : changes.Start(path);
        // Pro Scan höchstens 4.096 Namen mit jeweils bis zu 96 UTF-16-Codeeinheiten behalten.
        var names = new string?[4096];
        using var buffers = new ThreadLocal<NameBuffer>(() => new());
        var root = new Node(path, null);
        var dirty = new HashSet<Node>();
        var nextUpdate = 0L;
        string? rootError = null;
        RefreshResult? refresh = null;
        var enabled = !readOnlySnapshot && profile != null && ScanIndex.Enabled(profile, path);
        using var journal = enabled && exclusions.Count == 0 && watcher != null && IsLocalNtfs(path) ? open(path) : null;
        var indexing = journal != null;
        HashSet<ulong>? changedIds = null;
        string? indexState = enabled && exclusions.Count > 0 ? "IndexPaused" : indexing ? "IndexBuilding" : enabled ? "IndexUnavailable" : null;

        void Report(bool scanning, RefreshRequest? request = null, RefreshStatus? issue = null)
        {
            token.ThrowIfCancellationRequested();
            foreach (var node in dirty.OrderByDescending(n => n.Depth))
                node.Sum();
            dirty.Clear();
            var error = rootError ?? changes.Error;
            if (request != null)
            {
                var status = error != null || changes.Overflow ? RefreshStatus.Failed
                    : issue ?? root.Find(request.Scope, token) switch
                    {
                        null => RefreshStatus.Missing,
                        { ReadError: true } => RefreshStatus.Unavailable,
                        { View.Skipped: > 0 } => RefreshStatus.Partial,
                        _ => RefreshStatus.Complete
                    };
                refresh = new(request.Id, status);
            }
            token.ThrowIfCancellationRequested();
            publish(new(root.View, scanning, !readOnlySnapshot && error == null, error, refresh) { FastNtfs = fastNtfs, IndexState = indexState, ExclusionCount = exclusions.Count, ExclusionRevision = exclusions.Revision });
            nextUpdate = Environment.TickCount64 + 250;
        }

        var options = new ParallelOptions { CancellationToken = token };

        async Task Scan(List<Job> jobs, Batch batch, bool partials = false)
        {
            long reconcileAt = Environment.TickCount64 + 750;
            while (jobs.Count > 0)
            {
                options.MaxDegreeOfParallelism = fastNtfs
                    ? Math.Clamp(Environment.ProcessorCount / 2, 2, 10)
                    : Math.Clamp(Environment.ProcessorCount / 3, 2, 6);
                var next = new List<Job>();
                await Parallel.ForEachAsync(jobs, options, (job, ct) =>
                {
                    var jobPath = job.ResolvePath();
                    var listing = Read(jobPath, detailRootLength > 0 ? detailRootLength :
                        folderOverview || !partials ? path.Length : jobPath.Length, names, buffers.Value!,
                        Volatile.Read(ref fastNtfs), indexing, changedIds, exclusions, ct, folderOverview, rootFilesOnly);
                    lock (dirty)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (listing.Fallback) Volatile.Write(ref fastNtfs, false);
                        if (job.Target == root)
                            rootError = listing.Error;
                        job.Target.Apply(jobPath, listing, batch, next, dirty);
                        if (partials && Environment.TickCount64 >= nextUpdate && rootError == null)
                            Report(true);
                    }
                    return ValueTask.CompletedTask;
                });
                // Zwischen Ebenen schreibt kein Leser mehr. Noch offene Ordner liest der
                // Hauptdurchgang ohnehin, abgetrennte Zweige dürfen nicht nachlaufen.
                if (partials && Environment.TickCount64 >= reconcileAt)
                {
                    if (changes.Take(out _, partial: true) is { } update)
                    {
                        await Scan(update.Jobs(path, root), update);
                        next.RemoveAll(job => job.Target.Detached);
                    }
                    reconcileAt = Environment.TickCount64 + 750;
                }
                jobs = next;
            }
        }

        // Der Beobachter läuft vor dem ersten Lesen. Den Rest der aufgelaufenen Änderungen
        // vor der ersten Abschlussmeldung abgleichen, soweit die Ereignisse vollständig sind.
        bool reused = false, unchanged = false;
        if (journal != null)
        {
            Report(true);
            if (Restore(profile!, path, journal, token) is { } restored)
            {
                root = restored.Root;
                changedIds = restored.Changed;
                await Scan(restored.Jobs, restored.Batch);
                reused = true;
                unchanged = restored.Jobs.Count == 0 && restored.Recent;
            }
        }
        if (!reused) await Scan([new(path, root)], new() { Full = true }, partials: true);
        if (readOnlySnapshot)
        {
            Report(false);
            return;
        }
        var nextCheck = Environment.TickCount64 + 2000;
        var initial = true;
        var fullRescan = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // Vor dem Abholen der Ereignisse lesen. So gehen auch Änderungen während
            // des erneuten Einlesens in den Abschlussstand ein.
            var request = initial ? null : nextRefresh?.Invoke();
            RefreshStatus? issue = null;
            if (request != null && changes.Error == null && !changes.Overflow)
            {
                if (root.Find(request.Scope, token) is not { } target)
                    issue = RefreshStatus.Missing;
                else
                {
                    await Scan([new(request.Scope, target)], new() { Full = true });
                    // Bei Austausch oder Verschwinden auch den Eintrag im Elternordner korrigieren.
                    var current = path;
                    try { CheckPath(request.Scope, path.Length, token, out current); }
                    catch (Exception ex) when (FileError(ex))
                    {
                        issue = ex is FileNotFoundException or DirectoryNotFoundException
                            ? RefreshStatus.Missing : RefreshStatus.Unavailable;
                        if (current != path) changes.Add(current, true);
                    }
                }
            }

            var batch = changes.Take(out var watching);
            if (rootError == null && (request != null || batch != null || Environment.TickCount64 >= nextCheck))
            {
                try { CheckDirectory(path); }
                catch (Exception ex) when (FileError(ex))
                {
                    rootError = ErrorKey(ex);
                    root = new(path, null);
                    root.View = Unreadable(path, ex);
                    dirty.Clear();
                }
                nextCheck = Environment.TickCount64 + 2000;
            }

            if (rootError == null && batch != null)
            {
                // Bei einem Überlauf die bisherige Ansicht bis zum vollständigen Abgleich behalten.
                if (batch.Full)
                {
                    issue = RefreshStatus.Failed;
                    if (fullRescan)
                    {
                        changes.Error = "ScanOverflow";
                        Report(false, request, issue);
                        return;
                    }
                    if (initial)
                        Report(false);
                    Report(true);
                }
                await Scan(batch.Jobs(path, root), batch);
            }
            if (initial && journal != null)
            {
                // Capture before the scan so concurrent changes replay on restart.
                Report(true);
                indexing = false;
                changedIds = null;
                bool saved = rootError == null && watching && !changes.Overflow &&
                    Persist(profile!, path, journal, root, unchanged && batch == null, token);
                indexState = saved ? (reused ? "IndexReused" : "IndexSaved") : "IndexFailed";
            }
            if (initial || request != null || batch != null || rootError != null)
                Report(false, request, issue);
            if (rootError != null || !watching)
                return;
            fullRescan = batch?.Full == true;
            initial = false;
            await Task.Delay(200, token);
        }
    }

    // Bei einem späteren Einstieg in den Baum kann inzwischen auch ein Vorfahr eine Junction sein.
    private static void CheckPath(string path, int rootLength, CancellationToken token, out string current)
    {
        int end = rootLength;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            current = path[..end];
            CheckDirectory(current);
            if (end == path.Length) return;
            end = path.IndexOf(Path.DirectorySeparatorChar, end + 1);
            if (end < 0) end = path.Length;
        }
    }

    private static void CheckDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & Skip) != 0)
            throw new ScanException("ScanLink", Reason(attributes));
        if ((attributes & FileAttributes.Directory) == 0)
            throw new ScanException("ScanChoose");
    }

    // Der Scanprozess kennt die aktuelle Anzeigesprache des Fensters nicht.
    private sealed class ScanException(string key, SkipReason reason = SkipReason.Other) : IOException(key)
    {
        public SkipReason Reason { get; } = reason;
    }

    private static SkipReason Reason(FileAttributes attributes) =>
        (attributes & Offline) != 0 ? SkipReason.Offline : SkipReason.Link;

    private static SkipReason Reason(Exception ex) => ex switch
    {
        ScanException scan => scan.Reason,
        UnauthorizedAccessException => SkipReason.Denied,
        DirectoryNotFoundException or FileNotFoundException => SkipReason.Missing,
        _ => SkipReason.Other
    };

    private static Folder Unreadable(string path, Exception ex)
    {
        var counts = new int[(int)SkipReason.Other + 1];
        counts[(int)Reason(ex)] = 1;
        return new(path, [], [], 0, 0, 1) { DirectSkipped = counts };
    }

    private static string ErrorKey(Exception ex) => ex switch
    {
        ScanException => ex.Message,
        UnauthorizedAccessException => "ScanDenied",
        ArgumentException or NotSupportedException => "Invalid",
        DirectoryNotFoundException or FileNotFoundException => "PathMissing",
        _ => "Failed"
    };

    private static bool FileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private sealed class Listing(string?[] names, NameBuffer buffer, string parent, ScanExclusions exclusions, bool foldersOnly, bool filesOnly)
    {
        public readonly List<string> Folders = [];
        public readonly List<DiskFile> Files = [];
        public long Bytes;
        public long UnlistedFiles;
        public int[]? DirectSkipped;
        public string? Error;
        public bool Fallback;
        public ulong Id;
        public List<long>? FileIds;
        private int _sinceHit;

        public void Add(ReadOnlySpan<char> name, long bytes, FileAttributes attributes, long id = 0)
        {
            if (filesOnly && (attributes & FileAttributes.Directory) != 0) return;
            if (exclusions.Count > 0 && (attributes & FileAttributes.Directory) != 0 && exclusions.Matches(parent, name))
                Omit(SkipReason.Excluded);
            else if ((attributes & Skip) != 0)
                Omit(Reason(attributes));
            else if ((attributes & FileAttributes.Directory) != 0)
                Folders.Add(Remember(names, name, ref _sinceHit) ?? name.ToString());
            else
            {
                if (foldersOnly)
                    UnlistedFiles++;
                else
                {
                    var shared = Remember(names, name, ref _sinceHit);
                    Files.Add(shared == null ? buffer.Store(name, bytes) : new(shared, bytes));
                    FileIds?.Add(id);
                }
                Bytes += bytes;
            }
        }

        public void Omit(SkipReason reason) =>
            (DirectSkipped ??= new int[(int)(exclusions.Count > 0 ? SkipReason.Excluded : SkipReason.Other) + 1])[(int)reason]++;
    }

    private static readonly EnumerationOptions Enumeration = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        BufferSize = 64 * 1024
    };

    // Die Leser teilen nur unveränderliche Namen innerhalb eines Scans. Bei Kollisionen
    // und parallelem Ersetzen entscheidet immer der exakte Vergleich mit dem Original.
    private static string? Remember(string?[] names, ReadOnlySpan<char> name, ref int sinceHit)
    {
        // Nach acht erfolglosen Vergleichen nur jeden 32. Namen im Ordner prüfen, bis einer übereinstimmt.
        if (name.Length > 96) return null;
        sinceHit++;
        if (sinceHit > 8 && sinceHit % 32 != 0) return null;
        ref var slot = ref names[string.GetHashCode(name) & (names.Length - 1)];
        var match = Volatile.Read(ref slot);
        if (match != null && name.SequenceEqual(match))
        {
            sinceHit = 0;
            return match;
        }
        var copy = name.ToString();
        Volatile.Write(ref slot, copy);
        return copy;
    }

    // Je Leser nur an das freie Ende schreiben. Veröffentlichte Zeichen bleiben unverändert.
    internal sealed class NameBuffer
    {
        private char[] _block = [];
        private int _next;

        public DiskFile Store(ReadOnlySpan<char> name, long bytes)
        {
            const int capacity = 4096;
            if ((ulong)bytes > DiskFile.SizeMask || name.Length >= capacity)
                return new(name.ToString(), bytes);
            if (_block.Length - _next <= name.Length)
            {
                _block = GC.AllocateUninitializedArray<char>(capacity);
                _next = 0;
            }
            int start = _next;
            _block[start] = (char)name.Length;
            name.CopyTo(_block.AsSpan(start + 1));
            _next += 1 + name.Length;
            return new(_block, start, bytes);
        }
    }

    private static Listing Read(string path, int rootLength, string?[] names, NameBuffer buffer,
        bool fastNtfs, bool indexing, HashSet<ulong>? changedIds, ScanExclusions exclusions, CancellationToken token,
        bool foldersOnly = false, bool filesOnly = false)
    {
        var result = new Listing(names, buffer, path, exclusions, foldersOnly, filesOnly);
        try
        {
            CheckPath(path, rootLength, token, out _);
            if (indexing)
            {
                result.Id = NtfsJournal.DirectoryId(path);
                result.FileIds = [];
            }
            if (fastNtfs || indexing)
            {
                if (TryReadNtfs(path, result, changedIds, token)) return result;
                // Auch nach einem Fehler mitten im Ordner keine Einträge doppelt zählen.
                result = new(names, buffer, path, exclusions, foldersOnly, filesOnly) { Fallback = true };
                CheckPath(path, rootLength, token, out _);
            }
            var entries = new FileSystemEnumerable<bool>(path, (ref FileSystemEntry entry) =>
            {
                token.ThrowIfCancellationRequested();
                result.Add(entry.FileName, entry.Length, entry.Attributes);
                return true;
            }, Enumeration);
            foreach (var _ in entries) { }
        }
        catch (Exception ex) when (FileError(ex))
        {
            result.Omit(Reason(ex));
            result.Error = ErrorKey(ex);
        }
        return result;
    }

    // Geschwister teilen den Elternpfad, bis ein Leser den Auftrag übernimmt.
    // Direkte Aufträge (Start, Index und Aktualisierung) enthalten bereits den Zielpfad.
    private readonly record struct Job(string Path, Node Target, bool AppendName = false)
    {
        public string ResolvePath() => AppendName ? System.IO.Path.Join(Path, Target.View.Name) : Path;
    }

    // Nur der interne Baum ist veränderlich. Alte Ansichten teilen unveränderte Teilbäume.
    private sealed partial class Node(string name, Node? parent)
    {
        private readonly Node? _parent = parent;
        private long _bytes;
        private long _unlistedFiles;
        public readonly int Depth = (parent?.Depth ?? -1) + 1;
        private bool _removed;
        public bool ReadError { get; private set; }
        public bool Loaded { get; private set; }
        public bool Detached
        {
            get
            {
                for (Node? n = this; n != null; n = n._parent)
                    if (n._removed) return true;
                return false;
            }
        }
        public Node[] Children = [];
        public Folder View = new(name, [], [], 0, 0, 0);

        public Node? Find(string scope, CancellationToken token)
        {
            var prefix = Path.EndsInDirectorySeparator(View.Name) ? View.Name : View.Name + Path.DirectorySeparatorChar;
            if (!scope.StartsWith(prefix, StringComparison.Ordinal)) return null;

            var node = this;
            foreach (var part in scope[prefix.Length..].Split(Path.DirectorySeparatorChar))
            {
                token.ThrowIfCancellationRequested();
                var child = Array.Find(node.Children, c => c.View.Name == part);
                if (child == null) return null;
                node = child;
            }
            return node;
        }

        public void Apply(string path, Listing listing, Batch batch, List<Job> next, HashSet<Node> dirty)
        {
            var previous = !batch.Full && Children.Length > 0
                ? Children.ToDictionary(n => n.View.Name, StringComparer.Ordinal) : null;
            Children = new Node[listing.Folders.Count];
            for (int i = 0; i < Children.Length; i++)
            {
                string child = listing.Folders[i];
                if (previous != null && !batch.Replaced(path, child) && previous.Remove(child, out var old))
                    Children[i] = old;
                else
                {
                    Children[i] = new(child, this);
                    next.Add(new(path, Children[i], AppendName: true));
                }
            }

            if (previous != null)
                foreach (var removed in previous.Values)
                    removed._removed = true;
            Id = listing.Id;
            FileIds = listing.FileIds?.ToArray();
            ReadError = listing.Error != null;
            Loaded = true;
            _bytes = listing.Bytes;
            _unlistedFiles = listing.UnlistedFiles;
            View = new(View.Name, [], listing.Files.ToArray(), _bytes, listing.Files.Count + _unlistedFiles, listing.DirectSkipped?.Sum() ?? 0)
                { DirectSkipped = listing.DirectSkipped };
            var ancestor = Children.Length > 0 ? this : _parent;
            while (ancestor != null && dirty.Add(ancestor))
                ancestor = ancestor._parent;
        }

        public void Sum()
        {
            long bytes = _bytes, count = View.Files.Length + _unlistedFiles;
            int skipped = View.DirectSkipped?.Sum() ?? 0;
            var folders = new Folder[Children.Length];
            for (int i = 0; i < Children.Length; i++)
            {
                var child = folders[i] = Children[i].View;
                bytes += child.Bytes;
                count += child.FileCount;
                skipped += child.Skipped;
            }
            View = View with { Folders = folders, Bytes = bytes, FileCount = count, Skipped = skipped };
        }
    }

    private sealed class Batch
    {
        public bool Full;
        // Bei sehr vielen Ersetzungen pro Verzeichnis nur diesen Teilbaum neu einlesen.
        private readonly Dictionary<string, HashSet<string>?> _parents = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string path, bool replaced)
        {
            if (Full || Path.GetDirectoryName(path) is not { } parent)
                return;
            if (!_parents.TryGetValue(parent, out var names))
                _parents[parent] = names = new(StringComparer.OrdinalIgnoreCase);
            if (replaced && names != null && names.Add(Path.GetFileName(path)) && names.Count > 1024)
                _parents[parent] = null;
            if (_parents.Count > 32768)
            {
                _parents.Clear();
                Full = true;
            }
        }

        public bool Replaced(string parent, string child) =>
            _parents.TryGetValue(parent, out var names) && (names == null || names.Contains(child));

        public List<Job> Jobs(string path, Node root)
        {
            if (Full)
                return [new(path, root)];

            var jobs = new HashSet<Job>();
            foreach (string parent in _parents.Keys)
            {
                var node = root;
                var current = path;
                foreach (string part in Path.GetRelativePath(path, parent).Split(Path.DirectorySeparatorChar))
                {
                    var child = Array.Find(node.Children, c => c.View.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
                    if (child == null || Replaced(current, part))
                        break;
                    current = Path.Join(current, child.View.Name);
                    node = child;
                }
                if (node.Loaded)
                    jobs.Add(new(current, node));
            }
            return [.. jobs];
        }
    }

    private sealed class Changes(ScanExclusions exclusions)
    {
        private Batch? _pending;
        public volatile string? Error;

        public FileSystemWatcher? Start(string path)
        {
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new(path)
                {
                    IncludeSubdirectories = true,
                    // Ein aktives Laufwerk produziert auch ohne Benutzeraktion tausende Meldungen.
                    // Netzwerkfreigaben erlauben höchstens 64 KiB.
                    InternalBufferSize = Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\")
                        && new DriveInfo(path).DriveType == DriveType.Fixed ? 2 * 1024 * 1024 : 64 * 1024,
                    NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.Size
                        | NotifyFilters.Attributes
                };
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Changed += Changed;
                watcher.Renamed += (_, e) =>
                {
                    Add(e.OldFullPath, true);
                    Add(e.FullPath, true);
                };
                watcher.Error += (_, e) =>
                {
                    lock (this)
                    {
                        if (e.GetException() is not InternalBufferOverflowException)
                            Error = "ScanStopped";
                        _pending = new() { Full = true };
                    }
                };
                watcher.EnableRaisingEvents = true;
                return watcher;
            }
            catch (Exception ex) when (FileError(ex) || ex is System.ComponentModel.Win32Exception)
            {
                watcher?.Dispose();
                Error = "ScanUnavailable";
                return null;
            }
        }

        private void Changed(object sender, FileSystemEventArgs e) =>
            Add(e.FullPath, e.ChangeType != WatcherChangeTypes.Changed);

        public bool Overflow
        {
            get { lock (this) return _pending?.Full == true; }
        }

        public void Add(string path, bool replaced)
        {
            if (exclusions.Count > 0 && exclusions.UnderExcludedFolder(path)) return;
            lock (this)
                (_pending ??= new()).Add(path, replaced);
        }

        public Batch? Take(out bool watching, bool partial = false)
        {
            lock (this)
            {
                watching = Error == null;
                if (partial && _pending?.Full == true)
                    return null;
                var result = _pending;
                _pending = null;
                return result;
            }
        }
    }
}
