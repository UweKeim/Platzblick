using System.Text;

namespace Platzblick.Core;

public sealed record FolderCsv(int Depth, bool Relative)
{
    // One row per directory. Totals include descendants, even below the requested depth.
    public HistorySaveResult Save(Snapshot? state, string scope, string destination, CancellationToken token)
    {
        string? temporary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (state is not { Scanning: false, Watching: true, Error: null } ||
                Views.FindScope(state.Root, scope, token) is not { } root)
                return new(HistorySaveStatus.Unavailable);
            if (Depth is not (1 or 3 or int.MaxValue) || !Path.IsPathFullyQualified(scope) ||
                !Path.IsPathFullyQualified(destination) || Path.GetFileName(destination).Contains(':') ||
                !Path.GetExtension(destination).Equals(".csv", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(destination))
                return new(HistorySaveStatus.Failed);

            string candidate = Path.Join(Path.GetDirectoryName(destination), $".platzblick-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = candidate;
                using var writer = new StreamWriter(stream, new UTF8Encoding(true, true), 65536);
                writer.WriteLine("Path;Depth;Bytes;Files;Skipped");
                // The relative prefix also prevents a name starting with =, +, - or @ becoming a formula.
                string path = Relative ? "." : scope;
                Write(root, path, 0);
                var parents = new Stack<(Folder Parent, string Path, int Next)>();
                parents.Push((root, path, 0));
                while (parents.TryPop(out var frame))
                {
                    token.ThrowIfCancellationRequested();
                    if (frame.Next >= frame.Parent.Folders.Length) continue;
                    var child = frame.Parent.Folders[frame.Next];
                    parents.Push((frame.Parent, frame.Path, frame.Next + 1));
                    string childPath = Path.Join(frame.Path, child.Name);
                    Write(child, childPath, parents.Count);
                    if (parents.Count < Depth && child.Folders.Length != 0)
                        parents.Push((child, childPath, 0));
                }

                void Write(Folder folder, string name, int depth)
                {
                    writer.Write('"');
                    writer.Write(name.Replace("\"", "\"\""));
                    writer.WriteLine(FormattableString.Invariant($"\";{depth};{folder.Bytes};{folder.FileCount};{folder.Skipped}"));
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(candidate, destination);
            temporary = null;
            return new(HistorySaveStatus.Saved);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(HistorySaveStatus.Canceled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(HistorySaveStatus.Failed);
        }
        finally
        {
            if (temporary != null)
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
