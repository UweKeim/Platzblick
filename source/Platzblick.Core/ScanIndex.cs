using System.Security.Cryptography;
using System.Text;

namespace Platzblick.Core;

public static class ScanIndex
{
    public static string DirectoryFor(string profile, string target)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        return Path.Join(profile + ".index", Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(path))));
    }

    static bool Regular(string path) => Directory.Exists(path) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    public static bool Enabled(string profile, string target)
    {
        try { return Regular(profile + ".index") && Regular(DirectoryFor(profile, target)); }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    public static bool Enable(string profile, string target) => Locked(profile, target, directory =>
    {
        using var chain = new IndexFile.DirectoryChain(directory, create: true);
        return Regular(directory);
    });

    public static bool Disable(string profile, string target) => Locked(profile, target, directory =>
    {
        if (!Directory.Exists(directory)) return !File.Exists(directory);
        if (!Enabled(profile, target)) return false;
        using (var chain = new IndexFile.DirectoryChain(directory, create: false))
        {
            CleanTemporary(directory);
            File.Delete(Path.Join(directory, "tree.bin"));
        }
        Directory.Delete(directory);
        return true;
    });

    internal static void CleanTemporary(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "tree.bin.*.tmp"))
        {
            var name = Path.GetFileName(file);
            if (name.Length == 45 && Guid.TryParseExact(name[9..^4], "N", out _)) File.Delete(file);
        }
    }

    static bool Expected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or WaitHandleCannotBeOpenedException;

    // Serialize opt-out and publication across windows. Never block a running scan on another writer.
    internal static bool Locked(string profile, string target, Func<string, bool> action)
    {
        try
        {
            string directory = DirectoryFor(profile, target);
            using var mutex = new Mutex(false, @"Local\Platzblick.Index." + Path.GetFileName(directory));
            try { if (!mutex.WaitOne(0)) return false; }
            catch (AbandonedMutexException) { }
            try { return action(directory); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }
}
