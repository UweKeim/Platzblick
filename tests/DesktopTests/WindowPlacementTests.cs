using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Platzblick;
using PixelBox = Platzblick.WindowPlace.Box;

static partial class Program
{
    static async Task WindowPlacementTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Fensterplatzierung")).FullName;
        var settings = Path.Join(root, "Anzeige.txt");
        var placement = settings + ".window.json";
        var empty = Directory.CreateDirectory(Path.Join(root, "Leer")).FullName;
        PlacementDataTests(root);

        async Task<MainWindow> Start(bool elevated = false, Func<bool>? cancelClose = null)
        {
            var w = new MainWindow(empty, null, settings) { ShowActivated = false, Elevated = elevated };
            if (cancelClose != null) w.Closing += (_, e) => { if (cancelClose()) e.Cancel = true; };
            w.RememberWindow();
            w.Show();
            await Until(() => w.IsVisible && w.ReadMode.IsEnabled && w.AlwaysAdmin.IsEnabled && w.Body.ActualWidth > 0, "Testfenster bereit");
            return w;
        }

        async Task<MainWindow> Restart(PixelBox expected, string scenario, string? shot = null, bool elevated = false)
        {
            var w = await Start(elevated);
            await CheckPlacement(w, expected, WindowState.Normal, scenario);
            if (shot != null) PlacementScreenshot(w, shot);
            return w;
        }

        async Task Close(MainWindow w, PixelBox? expected = null, bool maximized = false)
        {
            w.Close();
            Check(await w.Saving.WaitAsync(Limit), "Fensterplatzierung speichern");
            var saved = WindowPlace.Read(placement);
            Check(saved != null && (expected == null || saved.Normal == expected) && saved.Maximized == maximized,
                $"Speicherstand: erwartet {expected}, maximiert={maximized}, gespeichert {saved}");
        }

        var window = await Start();
        Check(!File.Exists(settings) && !File.Exists(placement), "Erststart ohne Profil");
        CheckUsablePlacement(window, "Erststart");
        var primary = PlacementMonitor(PlacementHandle(window), 2);
        var work = PlacementWork(primary);
        var normal = PlacementFixture(window, work);
        await MovePlacement(window, normal, "Ungerade Ausgangsposition");
        await Close(window, normal);

        var preferences = new Preferences(Scheme.Light, 130, UiLanguage.English, ReadOnly: true);
        Check(preferences.Save(settings), "Vorhandenes Anzeigeprofil mit Lesemodus");
        var profile = File.ReadAllBytes(settings);
        for (int repeat = 1; repeat <= 3; repeat++)
        {
            window = await Restart(normal, $"Ungerades normales Fenster, Neustart {repeat}", repeat == 1 ? "Normal" : null);
            Check(window.ReadMode.IsChecked == true && window.Scale.ScaleX == 1.3 &&
                window.LightMode.Background == window.Resources["Primary"], "Vorhandenes Anzeigeprofil angewendet");
            await Close(window, normal);
        }

        var split = work.Left + work.Width / 2;
        foreach (var (shot, bounds) in new[]
        {
            ("Links", new PixelBox(work.Left, work.Top, split, work.Bottom)),
            ("Rechts", new PixelBox(split, work.Top, work.Right, work.Bottom))
        })
        {
            window = await Start();
            double dpi = GetPlacementDpi(PlacementHandle(window)) / 96d;
            if (bounds.Width < Math.Ceiling(window.MinWidth * dpi) || bounds.Height < Math.Ceiling(window.MinHeight * dpi))
            {
                Console.WriteLine($"{shot}: Arbeitsfläche {bounds.Width} × {bounds.Height} unter der Mindestfenstergröße.");
                await Close(window);
                continue;
            }

            await MovePlacement(window, bounds, $"{shot} an der Arbeitsfläche");
            await Close(window, bounds);
            window = await Restart(bounds, $"{shot} nach Neustart", shot);
            await Close(window, bounds);
        }

        window = await Start();
        var free = normal with { Left = normal.Left + 2, Bottom = normal.Bottom - 2 };
        await MovePlacement(window, free, "Freie Aufteilung");
        await Close(window, free);
        window = await Restart(free, "Freie Aufteilung nach Neustart", "Frei");

        window.WindowState = WindowState.Maximized;
        await Until(() => PlacementMaximized(PlacementHandle(window)), "Native Maximierung");
        var maximum = ReadPlacement(window);
        window.WindowState = WindowState.Normal;
        await CheckPlacement(window, free, WindowState.Normal, "Wiederherstellung nach Maximierung");
        window.WindowState = WindowState.Minimized;
        await Until(() => PlacementMinimized(PlacementHandle(window)), "Minimiert aus Normalzustand");
        await Close(window, free);
        window = await Restart(free, "Normal nach Schließen im minimierten Zustand", "NachMinimieren");

        window.WindowState = WindowState.Maximized;
        await CheckPlacement(window, maximum, WindowState.Maximized, "Maximiert vor Schließen");
        await Close(window, free, maximized: true);
        window = await Start();
        await CheckPlacement(window, maximum, WindowState.Maximized, "Maximiert nach Neustart");
        PlacementScreenshot(window, "Maximiert");
        window.WindowState = WindowState.Minimized;
        await Until(() => PlacementMinimized(PlacementHandle(window)), "Minimiert aus Maximierung");
        await Close(window, free, maximized: true);
        window = await Start();
        await CheckPlacement(window, maximum, WindowState.Maximized, "Maximiert nach Schließen im minimierten Zustand");
        window.WindowState = WindowState.Normal;
        await CheckPlacement(window, free, WindowState.Normal, "Freie Aufteilung nach Wiederherstellung aus gespeichertem Maximum");
        await Close(window, free);

        window = await Restart(free, "Position im simulierten Administratorfenster", elevated: true);
        await Close(window, free);
        bool cancelClose = true;
        window = await Start(cancelClose: () => cancelClose);
        await CheckPlacement(window, free, WindowState.Normal, "Rückkehr zur normalen Instanz");
        var parallel = await Restart(free, "Zweites Fenster startet mit gespeicherter Platzierung");
        await MovePlacement(window, normal, "Erstes paralleles Fenster verschieben");
        var beforeCancel = File.ReadAllBytes(placement);
        window.Close();
        Check(await window.Saving.WaitAsync(Limit) && window.IsVisible &&
            File.ReadAllBytes(placement).SequenceEqual(beforeCancel), "Abgebrochenes Schließen erhält Fenster und Datei");
        cancelClose = false;
        await Close(window, normal);
        await CheckPlacement(parallel, free, WindowState.Normal, "Zweites Fenster nach Schließen des ersten");
        await Close(parallel, free);
        window = await Restart(free, "Position des zuletzt geschlossenen Fensters");
        await Close(window, free);

        var monitors = new List<nint>();
        Check(EnumPlacementMonitors(0, 0, (monitor, _, _, _) => { monitors.Add(monitor); return true; }, 0), "Bildschirmauflistung");
        var secondary = monitors.FirstOrDefault(monitor => monitor != primary);
        if (secondary != 0)
        {
            window = await Start();
            var secondaryWork = PlacementWork(secondary);
            SetPlacement(window, secondaryWork);
            await Until(() => PlacementMonitor(PlacementHandle(window), 2) == secondary, "Wechsel auf zweiten Bildschirm");
            var secondPosition = PlacementFixture(window, secondaryWork);
            await MovePlacement(window, secondPosition, "Zweiter Bildschirm in physischen Pixeln");
            await Close(window, secondPosition);
            window = await Restart(secondPosition, "Zweiter Bildschirm nach Neustart", "ZweiterBildschirm");
            Check(PlacementMonitor(PlacementHandle(window), 2) == secondary, "Gespeicherten Bildschirm gewählt");
            await Close(window, secondPosition);
        }
        else Console.WriteLine("Ein physischer Bildschirm verfügbar. Negative Koordinaten und geänderte Arbeitsflächen sind separat simuliert.");

        var savedBytes = File.ReadAllBytes(placement);
        using (File.Open(placement, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            window = await Start();
            CheckUsablePlacement(window, "Gesperrte Fensterdatei");
            window.Close();
            Check(!await window.Saving.WaitAsync(Limit), "Speicherfehler bei exklusiv gesperrter Fensterdatei");
        }
        Check(File.ReadAllBytes(placement).SequenceEqual(savedBytes), "Gesperrte Fensterdatei bleibt unverändert");
        File.WriteAllText(placement, "{ ungültig");
        window = await Start();
        CheckUsablePlacement(window, "Beschädigte Fensterdatei");
        await Close(window);
        Check(File.ReadAllBytes(settings).SequenceEqual(profile) && Preferences.Read(settings) == preferences,
            "Anzeigeprofil und Lesemodus bytegetreu erhalten");
        Console.WriteLine("Fensterplatzierung: parallele Fenster, simulierte Administratorrechte, Dateisperre und Wiederanlauf geprüft.");
    }

    static void PlacementDataTests(string root)
    {
        var negative = new PixelBox(-1920, 0, 0, 1040);
        var rectangle = new PixelBox(-1817, 45, -721, 748);
        var saved = new WindowPlace(@"\.DISPLAY2", negative, rectangle, false);
        var movedWork = new PixelBox(140, 50, 2060, 1090);
        Check(saved.Fit(negative) == rectangle &&
            saved.Fit(movedWork) == new PixelBox(243, 95, 1339, 798),
            "Negative Koordinaten und Übernahme relativ zur Arbeitsfläche bei fehlendem Bildschirm");

        var offscreen = saved with { Normal = new(-5100, -1800, -4100, -1100) };
        Check(offscreen.Fit(negative) == new PixelBox(-1920, 0, -920, 700), "Fenster außerhalb aller Arbeitsflächen zurückholen");
        var reduced = new PixelBox(0, 40, 1000, 680);
        Check(saved.Fit(reduced) == reduced, "Überdimensionierte Geometrie in kleinere Arbeitsfläche einpassen");
        var left = saved with { Normal = new(-1920, 0, -960, 1040) };
        var right = saved with { Normal = new(-960, 0, 0, 1040) };
        Check(left.Fit(reduced) == new PixelBox(0, 40, 500, 680) &&
            right.Fit(reduced) == new PixelBox(500, 40, 1000, 680), "Linke und rechte Hälfte bei neuem Arbeitsbereich");

        var file = Path.Join(root, "SimulierteFensterlage.window.json");
        Check(WindowPlace.Read(file) == null, "Fehlende Fensterdatei");
        Check(saved.Save(file) && WindowPlace.Read(file) == saved, "Gültige Fensterdatei mit negativen Koordinaten");
        foreach (var invalid in new[]
        {
            "{", "{}", JsonSerializer.Serialize(saved with { Device = "" }),
            JsonSerializer.Serialize(saved with { Normal = new(-100, 50, -200, 200) }),
            JsonSerializer.Serialize(saved with { Work = default }),
            JsonSerializer.Serialize(saved with { Normal = new(-100, 50, 2_000_000, 200) }),
            new string(' ', 4097)
        })
        {
            File.WriteAllText(file, invalid);
            Check(WindowPlace.Read(file) == null, $"Ungültige Fensterdatei abweisen, Länge {invalid.Length}");
        }
        Console.WriteLine("Fensterplatzierung: negative Koordinaten, Monitorersatz, geänderte Arbeitsfläche und ungültige Daten simuliert.");
    }

    static async Task MovePlacement(MainWindow w, PixelBox box, string scenario)
    {
        SetPlacement(w, box);
        await CheckPlacement(w, box, WindowState.Normal, scenario);
    }

    static async Task CheckPlacement(MainWindow w, PixelBox expected, WindowState state, string scenario)
    {
        var handle = PlacementHandle(w);
        bool Matches() => ReadPlacement(w) == expected && w.WindowState == state &&
            PlacementMaximized(handle) == (state == WindowState.Maximized) && !PlacementMinimized(handle);
        try { await Until(Matches, scenario); }
        catch (TimeoutException)
        {
            throw new Exception($"{scenario}: erwartet {expected} ({state}), tatsächlich {ReadPlacement(w)} ({w.WindowState}).");
        }
        Check(Matches(), $"{scenario}: Fensterplatzierung nach dem Layout");
        Console.WriteLine($"{scenario}: {expected.Left}, {expected.Top}, {expected.Width} × {expected.Height} px, {state}.");
    }

    static void CheckUsablePlacement(MainWindow w, string scenario)
    {
        var box = ReadPlacement(w);
        var work = PlacementWork(PlacementMonitor(PlacementHandle(w), 2));
        Check(w.WindowState == WindowState.Normal && box.Right >= work.Left + 100 && box.Left <= work.Right - 100 &&
            box.Top >= work.Top - 16 && box.Top <= work.Bottom - 48 && (w.Hamburger.IsVisible || w.Continue.IsVisible),
            $"{scenario}: erreichbare Titelleiste und sichtbarer Einstieg ({box}, Arbeitsfläche {work})");
        Console.WriteLine($"{scenario}: {box.Left}, {box.Top}, {box.Width} × {box.Height} px, Einstieg sichtbar.");
    }

    static void PlacementScreenshot(MainWindow w, string name) =>
        Snapshot(w.Body, name, VisualTreeHelper.GetDpi(w).DpiScaleX * w.Scale.ScaleX, "artifacts/screenshots/placement");

    static PixelBox PlacementFixture(MainWindow w, PixelBox work)
    {
        double dpi = GetPlacementDpi(PlacementHandle(w)) / 96d;
        int left = (work.Left + 23) | 1, top = (work.Top + 17) | 1;
        int width = Math.Max((int)Math.Ceiling(w.MinWidth * dpi) + 9, work.Width * 2 / 3) | 1;
        int height = Math.Max((int)Math.Ceiling(w.MinHeight * dpi) + 9, work.Height * 2 / 3) | 1;
        return new(left, top, left + width, top + height);
    }

    static nint PlacementHandle(MainWindow w) => new WindowInteropHelper(w).Handle;

    static PixelBox ReadPlacement(MainWindow w)
    {
        Check(GetPlacementRect(PlacementHandle(w), out var box), "Natives Fensterrechteck lesen");
        return box;
    }

    static void SetPlacement(MainWindow w, PixelBox box)
    {
        const uint noActivateOrReorder = 0x0010 | 0x0004;
        Check(SetPlacementRect(PlacementHandle(w), 0, box.Left, box.Top, box.Width, box.Height, noActivateOrReorder),
            "Natives Fensterrechteck setzen");
    }

    static PixelBox PlacementWork(nint monitor)
    {
        var info = new PlacementMonitorInfo { Size = Marshal.SizeOf<PlacementMonitorInfo>() };
        Check(GetPlacementInfo(monitor, ref info), "Arbeitsfläche in physischen Pixeln lesen");
        return info.Work;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PlacementMonitorInfo
    {
        public int Size;
        public PixelBox Screen, Work;
        public uint Flags;
    }

    delegate bool PlacementMonitorCallback(nint monitor, nint dc, nint bounds, nint data);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    static extern bool GetPlacementRect(nint window, out PixelBox box);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    static extern bool SetPlacementRect(nint window, nint after, int left, int top, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    static extern uint GetPlacementDpi(nint window);

    [DllImport("user32.dll", EntryPoint = "IsIconic")]
    static extern bool PlacementMinimized(nint window);

    [DllImport("user32.dll", EntryPoint = "IsZoomed")]
    static extern bool PlacementMaximized(nint window);

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    static extern nint PlacementMonitor(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    static extern bool GetPlacementInfo(nint monitor, ref PlacementMonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayMonitors")]
    static extern bool EnumPlacementMonitors(nint dc, nint clip, PlacementMonitorCallback callback, nint data);
}
