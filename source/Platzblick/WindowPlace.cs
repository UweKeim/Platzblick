using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace Platzblick;

// Fenster und Arbeitsfläche bleiben durchgehend in physischen Bildschirmkoordinaten.
// RestoreBounds enthält bei angedockten Fenstern häufig die Position vor dem Andocken.
internal sealed record WindowPlace(string Device, WindowPlace.Box Work, WindowPlace.Box Normal, bool Maximized)
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal bool Valid => Left is >= -1000000 and <= 1000000 && Top is >= -1000000 and <= 1000000 &&
            Right is >= -1000000 and <= 1000000 && Bottom is >= -1000000 and <= 1000000 && Width > 0 && Height > 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size;
        public Box Screen, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Box rect);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    static bool Info(nint monitor, out MonitorInfo info)
    {
        info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) && info.Work.Valid;
    }

    internal static WindowPlace? Capture(nint handle, WindowPlace? last)
    {
        if (handle == 0 || IsIconic(handle) || !Info(MonitorFromWindow(handle, 2), out var monitor)) return last;
        if (IsZoomed(handle))
            return last == null ? null : new(monitor.Device, monitor.Work, last.Fit(monitor.Work), true);
        return GetWindowRect(handle, out var rect) && rect.Valid ? new(monitor.Device, monitor.Work, rect, false) : last;
    }

    internal Box Fit(Box work)
    {
        // Unsichtbare Größenrahmen dürfen über die Kante des Arbeitsbereichs hinausragen.
        // Bei gleichbleibender Auflösung insbesondere keine Rundung oder Verschiebung.
        int left = work.Left + Normal.Left - Work.Left;
        int top = work.Top + Normal.Top - Work.Top;
        int width = Normal.Width, height = Normal.Height;
        if (Work.Width == work.Width && Work.Height == work.Height &&
            left + width >= work.Left + 100 && left <= work.Right - 100 &&
            top >= work.Top - 16 && top <= work.Bottom - 48)
            return new(left, top, left + width, top + height);

        bool atLeft = Math.Abs(Normal.Left - Work.Left) <= 24;
        bool atRight = Math.Abs(Normal.Right - Work.Right) <= 24;
        if ((atLeft || atRight) && Math.Abs(Normal.Top - Work.Top) <= 24 && Math.Abs(Normal.Bottom - Work.Bottom) <= 24)
        {
            width = (int)Math.Round((double)Math.Min(width, Work.Width) / Work.Width * work.Width);
            left = atLeft ? work.Left : work.Right - width;
            top = work.Top;
            height = work.Height;
        }
        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);
        left = Math.Clamp(left, work.Left, work.Right - width);
        top = Math.Clamp(top, work.Top, work.Bottom - height);
        return new(left, top, left + width, top + height);
    }

    internal void Restore(MainWindow window, nint handle)
    {
        if (!Info(MonitorFromWindow(handle, 2), out var current)) return;
        var work = current.Work;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (!Info(monitor, out var info) || info.Device != Device) return true;
            work = info.Work;
            return false;
        }, 0);
        var rect = Fit(work);
        const uint noActivateOrReorder = 0x0010 | 0x0004;
        // Beim Monitorwechsel kann WPF auf WM_DPICHANGED hin nochmals skalieren.
        if (!SetWindowPos(handle, 0, rect.Left, rect.Top, rect.Width, rect.Height, noActivateOrReorder)) return;
        if (GetWindowRect(handle, out var actual) && actual != rect)
            SetWindowPos(handle, 0, rect.Left, rect.Top, rect.Width, rect.Height, noActivateOrReorder);
        if (Maximized) window.WindowState = WindowState.Maximized;
    }

    internal static WindowPlace? Read(string file)
    {
        try
        {
            using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > 4096) return null;
            var saved = JsonSerializer.Deserialize<WindowPlace>(input);
            return saved is { Device.Length: > 0 and <= 32, Work.Valid: true, Normal.Valid: true } &&
                saved.Normal.Width is >= 100 and <= 100000 && saved.Normal.Height is >= 80 and <= 100000 ? saved : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal bool Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
                File.Move(temp, file, overwrite: true);
                return true;
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

public partial class MainWindow
{
    WindowPlace? lastPlace;
    string WindowFile => settingsFile + ".window.json";

    internal void RememberWindow(Task<WindowPlace?>? loading = null)
    {
        loading ??= Task.Run(() => WindowPlace.Read(WindowFile));
        SourceInitialized += async (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var saved = await loading;
            if (closed) return;
            saved?.Restore(this, handle);
            lastPlace = WindowPlace.Capture(handle, saved);
            void Track(object? sender, EventArgs e) => lastPlace = WindowPlace.Capture(handle, lastPlace);
            LocationChanged += Track;
            SizeChanged += Track;
            StateChanged += Track;
            Closing += (_, e) =>
            {
                if (!e.Cancel) SaveWindow();
            };
        };
    }

    void SaveWindow()
    {
        if (lastPlace == null) return;
        lastPlace = WindowPlace.Capture(new WindowInteropHelper(this).Handle, lastPlace);
        if (lastPlace is not { } place) return;
        var previous = Saving;
        Saving = Task.Run(async () => { await previous; return place.Save(WindowFile); });
    }
}
