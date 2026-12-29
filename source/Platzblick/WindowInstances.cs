using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Platzblick;

internal enum StartChoice { Start, Activate, Overlap, Busy, Updating, NoReply }

// Only compare local window properties. No path, command or privileged request is sent to another process.
internal sealed class WindowInstances
{
    readonly string group;
    readonly nint level;
    readonly List<string> markers = [];
    nint window;
    string? root;

    internal WindowInstances(string profile, bool elevated)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        group = "Platzblick." + Key($"{identity.User}|{process.SessionId}|{Environment.ProcessPath}|{profile}");
        level = elevated ? 2 : 1;
    }

    static string Key(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToUpperInvariant())));
    internal static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    string RootKey(string path) => group + ".root." + Key(path);
    string ParentKey(string path) => group + ".parent." + Key(path);
    static IEnumerable<string> Parents(string path)
    {
        while (Path.GetDirectoryName(path) is { Length: > 0 } parent)
        {
            yield return parent;
            path = parent;
        }
    }

    nint[] Candidates(IEnumerable<nint> peers) => peers.Where(h => GetProp(h, group) == level)
        .OrderByDescending(h => GetProp(h, group + ".active")).ToArray();

    nint Find(nint[] candidates, string path, bool last)
    {
        var key = RootKey(path);
        return candidates.FirstOrDefault(h => last || GetProp(h, key) != 0);
    }

    // Fast path before creating a WPF window. Simultaneous launches are still arbitrated in Claim.
    internal bool TryReuse(string path, bool last, string profile)
    {
        var peer = Find(Candidates(Peers()), path, last);
        if (peer == 0) return false;
        try
        {
            if (level == 1 && UpdateSettings.Read(profile).AlwaysAdmin) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return Activate(peer);
    }

    internal void SetTarget(string path)
    {
        if (window == 0 || root == path) return;
        foreach (var marker in markers) RemoveProp(window, marker);
        markers.Clear();
        root = Normalize(path);
        markers.Add(RootKey(root));
        markers.AddRange(Parents(root).Select(ParentKey));
        foreach (var marker in markers) SetProp(window, marker, 1);
    }

    internal void Active()
    {
        if (window != 0) SetProp(window, group + ".active", (nint)Stopwatch.GetTimestamp());
    }

    internal void Detach()
    {
        if (window == 0) return;
        RemoveProp(window, group);
        RemoveProp(window, group + ".active");
        EndUpdate();
        foreach (var marker in markers) RemoveProp(window, marker);
        markers.Clear();
        root = null;
        window = 0;
    }

    List<nint> Peers()
    {
        var peers = new List<nint>();
        EnumWindows((handle, _) =>
        {
            if (handle != window && GetProp(handle, group) != 0) peers.Add(handle);
            return true;
        }, 0);
        return peers;
    }

    // Serialize only the check and claim. Never wait for window messages or I/O while holding the mutex.
    StartChoice Locked(Func<StartChoice> action)
    {
        try
        {
            using var gate = new Mutex(false, @"Local\" + group);
            try { if (!gate.WaitOne(0)) return StartChoice.Busy; }
            catch (AbandonedMutexException) { }
            try { return action(); }
            finally { gate.ReleaseMutex(); }
        }
        catch (UnauthorizedAccessException) { return StartChoice.Busy; }
    }

    internal StartChoice Claim(nint handle, string path, bool last, bool separate, out nint peer)
    {
        nint match = 0;
        var result = Locked(() =>
        {
            var peers = Peers();
            if (peers.Any(h => GetProp(h, group + ".updating") != 0)) return StartChoice.Updating;
            if (!separate)
            {
                var ordered = Candidates(peers);
                var target = Normalize(path);
                match = Find(ordered, target, last);
                if (match != 0) return StartChoice.Activate;
                var parent = ParentKey(target);
                var ancestors = Parents(target).Select(RootKey).ToArray();
                match = ordered.FirstOrDefault(h => GetProp(h, parent) != 0 || ancestors.Any(k => GetProp(h, k) != 0));
                if (match != 0) return StartChoice.Overlap;
            }
            window = handle;
            SetTarget(path);
            Active();
            if (SetProp(window, group, level)) return StartChoice.Start;
            Detach();
            return StartChoice.Busy;
        });
        peer = match;
        return result;
    }

    internal bool Activate(nint peer)
    {
        if (GetProp(peer, group) != level ||
            SendMessageTimeout(peer, 0, 0, 0, 0x23, 600, out _) == 0 ||
            GetProp(peer, group) != level) return false;
        if (IsIconic(peer)) ShowWindowAsync(peer, 9);
        SetForegroundWindow(peer);
        return true;
    }

    internal bool TryBeginUpdate() => Locked(() => window != 0 && Peers().Count == 0 &&
        SetProp(window, group + ".updating", 1) ? StartChoice.Start : StartChoice.Busy) == StartChoice.Start;

    internal void EndUpdate()
    {
        if (window != 0) RemoveProp(window, group + ".updating");
    }

    delegate bool Callback(nint handle, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool SetProp(nint handle, string key, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint GetProp(nint handle, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint RemoveProp(nint handle, string key);
    [DllImport("user32.dll")] static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint handle, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")] static extern nint SendMessageTimeout(nint handle, uint message, nint w, nint l, uint flags, uint timeout, out nint result);
}
