using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace Platzblick.Core;

// Regeln gehören zum gewählten Scan-Stamm. Ein explizit neu geöffnetes Ziel hat eigene Regeln.
public sealed class ScanExclusions
{
    const int Limit = 8192;
    readonly Dictionary<string, HashSet<string>> folders = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> patterns = [];
    readonly int rootLength;
    public int Count { get; private set; }
    public string? Revision { get; private set; }

    private ScanExclusions(string root) => rootLength = Path.EndsInDirectorySeparator(root) ? root.Length : root.Length + 1;

    public static ScanExclusions? Parse(string target, string? text)
    {
        if (text == null || text.Length > Limit) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        var result = new ScanExclusions(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var rule = line.Replace('/', '\\');
            if (!seen.Add(rule)) continue;
            if (++result.Count > 64 || rule.Any(c => char.IsControl(c) || c is ':' or '"' or '<' or '>' or '|')) return null;
            if (rule.Contains('\\'))
            {
                if (rule[0] == '\\') rule = rule[1..];
                if (rule.Contains('*') || rule.Contains('?') ||
                    rule.Split('\\').Any(s => s.Length is 0 or > 255 || s[^1] is ' ' or '.')) return null;
                string path = Path.Join(root, rule);
                string parent = Path.GetDirectoryName(path)!;
                if (!result.folders.TryGetValue(parent, out var names))
                    result.folders[parent] = names = new(StringComparer.OrdinalIgnoreCase);
                names.Add(Path.GetFileName(path));
            }
            else
            {
                if (rule.Length > 255 || rule.EndsWith('.') || rule.All(c => c == '*')) return null;
                result.patterns.Add(rule);
            }
        }
        if (result.Count > 0) result.Revision = Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text)));
        return result;
    }

    internal bool Matches(ReadOnlySpan<char> parent, ReadOnlySpan<char> name)
    {
        if (folders.Count > 0 && folders.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(parent, out var names) &&
            names.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name)) return true;
        foreach (var pattern in patterns)
            if (FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true)) return true;
        return false;
    }

    // Ereignisse für den Ordner selbst weiterleiten, damit sein Elternordner die Auslassungen neu zählt.
    internal bool UnderExcludedFolder(string path)
    {
        for (int start = rootLength; start < path.Length;)
        {
            int end = path.IndexOf('\\', start);
            if (end < 0) break;
            if (Matches(Path.TrimEndingDirectorySeparator(path.AsSpan(0, start)), path.AsSpan(start, end - start))) return true;
            start = end + 1;
        }
        return false;
    }

    static string FileFor(string profile, string target) =>
        Path.Join(profile + ".exclusions", Path.GetFileName(ScanIndex.DirectoryFor(profile, target.ToUpperInvariant())) + ".txt");

    public static string? Read(string profile, string target)
    {
        try
        {
            var path = FileFor(profile, target);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is 0 or > Limit * 4) return null;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    public static ScanExclusions? Load(string? profile, string target) =>
        Parse(target, profile == null ? "" : Read(profile, target));

    public static bool Save(string profile, string target, string original, string text)
    {
        if (Parse(target, text) is not { } parsed) return false;
        return ScanIndex.Locked(profile, target.ToUpperInvariant(), _ =>
        {
            var path = FileFor(profile, target);
            using var chain = new IndexFile.DirectoryChain(Path.GetDirectoryName(path)!, create: true);
            if (Read(profile, target) != original) return false;
            if (parsed.Count == 0) File.Delete(path);
            else
            {
                var temp = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(new UTF8Encoding(false, true).GetBytes(text));
                    File.Move(temp, path, true);
                }
                finally { File.Delete(temp); }
            }
            return true;
        });
    }
}
