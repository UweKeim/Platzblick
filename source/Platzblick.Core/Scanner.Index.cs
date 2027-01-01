using System.Security.Principal;

namespace Platzblick.Core;

public static partial class Scanner
{
    private sealed partial class Node
    {
        public ulong Id;
        public long[]? FileIds;

        public void RestoreEntry(IndexEntry entry)
        {
            Id = entry.Id;
            FileIds = entry.FileIds;
            Loaded = true;
            ReadError = entry.ReadError;
            Children = new Node[entry.Children];
            foreach (var file in entry.Files) _bytes = checked(_bytes + file.Bytes);
            View = View with { Files = entry.Files, DirectSkipped = entry.DirectSkipped };
        }

        public string FullPath()
        {
            var names = new string[Depth + 1];
            for (Node? node = this; node != null; node = node._parent)
                names[node.Depth] = node.View.Name;
            return Path.Join(names);
        }
    }

    private static IndexHeader Header(string path, IIndexJournal journal)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new(path, journal.Volume, journal.RootId, journal.JournalId, journal.NextUsn,
            identity.User!.Value, new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
    }

    private sealed record Restart(Node Root, List<Job> Jobs, Batch Batch, bool Recent, HashSet<ulong> Changed);

    private static Restart? Restore(string profile, string path, IIndexJournal journal, CancellationToken token)
    {
        var current = Header(path, journal);
        var parents = new HashSet<ulong>();
        var objects = new HashSet<ulong>();
        var replaced = new HashSet<ulong>();
        bool recent = false;
        bool Accept(IndexHeader header)
        {
            recent = journal.NextUsn - header.NextUsn < 8 * 1024 * 1024;
            if (header != (current with { NextUsn = header.NextUsn })) return false;
            return journal.Replay(header.JournalId, header.NextUsn, (parent, id, _, replace) =>
            {
                parents.Add(parent);
                objects.Add(id);
                if (replace) replaced.Add(id);
            }, token);
        }

        var root = new Node(path, null);
        var stack = new Stack<(Node Node, int Next, bool Discard)>();
        var jobs = new List<Job>();
        var batch = new Batch();
        bool first = true;
        void Receive(IndexEntry entry)
        {
            token.ThrowIfCancellationRequested();
            Node node;
            bool discard = false;
            if (first)
            {
                first = false;
                node = root;
                if (entry.Id != current.RootId || replaced.Contains(entry.Id)) throw new InvalidDataException();
            }
            else
            {
                var (parent, index, inherited) = stack.Pop();
                stack.Push((parent, index + 1, inherited));
                node = parent.Children[index] = new Node(entry.Name, parent);
                discard = inherited || replaced.Contains(entry.Id) || entry.Id == 0 || entry.ReadError;
                if (discard && !inherited)
                {
                    batch.Add(node.FullPath(), true);
                    if (batch.Full) throw new InvalidDataException();
                    if (jobs.Count == 0 || jobs[^1].Target != parent)
                        jobs.Add(new(parent.FullPath(), parent));
                }
            }

            node.RestoreEntry(entry);
            // File IDs also catch writes through a hard link outside this subtree.
            if (!discard && (parents.Contains(entry.Id) || objects.Contains(entry.Id) ||
                entry.FileIds.Any(id => objects.Contains((ulong)id))))
                jobs.Add(new(node.FullPath(), node));
            if (node.Depth > 2048 || jobs.Count > 32768) throw new InvalidDataException();
            stack.Push((node, 0, discard));
            while (stack.TryPeek(out var top) && top.Next == top.Node.Children.Length)
            {
                var complete = stack.Pop().Node;
                if (complete.Children.Length > 1)
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var child in complete.Children)
                        if (!names.Add(child.View.Name)) throw new InvalidDataException();
                }
                complete.Sum();
            }
        }

        string file = Path.Join(ScanIndex.DirectoryFor(profile, path), "tree.bin");
        try
        {
            if (!IndexFile.Load(file, Accept, Receive, token) || first || stack.Count != 0) return null;
            return new(root, jobs.Distinct().ToList(), batch, recent, objects);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { return null; }
    }

    private static bool Persist(string profile, string path, IIndexJournal journal, Node root, bool unchanged, CancellationToken token)
    {
        IEnumerable<IndexEntry> Entries()
        {
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.TryPop(out var node))
            {
                token.ThrowIfCancellationRequested();
                yield return new(node == root ? "" : node.View.Name, node.Id, node.Children.Length,
                    node.View.Files, node.View.DirectSkipped, node.ReadError, node.FileIds ?? []);
                for (int i = node.Children.Length - 1; i >= 0; i--) stack.Push(node.Children[i]);
            }
        }

        try
        {
            return root.Id == journal.RootId && NtfsJournal.DirectoryId(path) == root.Id &&
                ScanIndex.Locked(profile, path, dir =>
                {
                    if (!ScanIndex.Enabled(profile, path)) return false;
                    using var chain = new IndexFile.DirectoryChain(dir, create: false);
                    ScanIndex.CleanTemporary(dir);
                    string file = Path.Join(dir, "tree.bin");
                    if (unchanged && File.Exists(file)) return true;
                    var header = Header(path, journal);
                    if (root.View.FileCount >= 1_000_000 && !IndexFile.Fits(header, Entries(), token))
                        return false;
                    return IndexFile.Save(file, header, Entries(), token);
                });
        }
        finally
        {
            // The live tree only needs file names and lengths.
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.TryPop(out var node))
            {
                node.FileIds = null;
                foreach (var child in node.Children) stack.Push(child);
            }
        }
    }
}
