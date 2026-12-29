using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Platzblick;

static partial class Program
{
    const uint WmClose = 0x0010;
    const uint WmNull = 0x0000;
    const uint ProbeFlags = 0x23; // SMTO_BLOCK | SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
    static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(30);

    static async Task<int> LaunchMetrics(string temp, string exe, int runs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 1);
        exe = Path.GetFullPath(exe);
        var info = FileVersionInfo.GetVersionInfo(exe);
        var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        Check(info.ProductName == "Platzblick" && version >= new Version(0, 8, 0), "Erwartet wird eine Platzblick-Einzeldatei ab Version 0.8.0.");

        string copy = Path.Join(temp, "Platzblick.exe");
        File.Copy(exe, copy);
        string target = Directory.CreateDirectory(Path.Join(temp, "Messbestand")).FullName;
        File.WriteAllBytes(Path.Join(target, "Datei.dat"), [1]);
        for (int folder = 1; folder <= 3; folder++)
        {
            string child = Directory.CreateDirectory(Path.Join(target, $"Ordner {folder}")).FullName;
            for (int file = 1; file <= 10; file++)
                File.WriteAllBytes(Path.Join(child, $"Datei {file}.dat"), [1]);
        }

        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine($"Platzblick {version} · {runs} Messpaare · eigener Testordner mit 31 Dateien");
        Console.WriteLine("Entpackordner | Paar | Fenster antwortet | Erste sichtbare Zeile | Fenster beendet | Oberfläche beendet | Scanner beendet");
        Console.WriteLine("Startzeiten ab Prozessstart, Beenden ab WM_CLOSE, Angaben in ms.");
        for (int index = 0; index < runs; index++)
        {
            int pair = index + 1;
            string extract = Directory.CreateDirectory(Path.Join(temp, $"Entpacken {pair}")).FullName;
            try
            {
                await MeasureLaunch(copy, target, extract, version, $"Neu | {pair}");
                Check(Directory.EnumerateFiles(extract, "*", SearchOption.AllDirectories).Any(), "Die EXE hat keine Bundle-Dateien entpackt.");
                await MeasureLaunch(copy, target, extract, version, $"Wiederverwendet | {pair}");
            }
            finally { await RemoveMeasurementFolder(extract); }
        }
        return 0;
    }

    static async Task MeasureLaunch(string exe, string target, string extract, Version version, string label)
    {
        string key = Guid.NewGuid().ToString("N");
        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Check(Path.IsPathFullyQualified(localData), "Der lokale Anwendungsdatenordner fehlt.");
        string profile = Path.Join(localData, "Platzblick.Benchmarks", key);
        string settings = Path.Join(profile, "Anzeige.txt");
        var command = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = target };
        command.ArgumentList.Add("--benchmark");
        command.ArgumentList.Add(key);
        command.ArgumentList.Add(target);
        command.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = extract;

        try
        {
            Check(UpdateSettings.Edit(settings, _ => new(version, false)), "Das isolierte Messprofil konnte nicht angelegt werden.");
            var clock = Stopwatch.StartNew();
            using var ui = Process.Start(command) ?? throw new InvalidOperationException("Platzblick konnte nicht gestartet werden.");
            Process? worker = null;
            try
            {
                nint window = 0;
                double? firstResponse = null, firstRow = null;
                while (firstResponse == null || firstRow == null || worker == null)
                {
                    if (ui.HasExited) throw new InvalidOperationException($"Platzblick wurde vorzeitig beendet (Exitcode {ui.ExitCode}).");
                    if (clock.Elapsed >= LaunchLimit)
                        throw new TimeoutException($"{label}: Fensterantwort={firstResponse != null}, sichtbare Zeile={firstRow != null}, Scanner={worker != null}.");

                    ui.Refresh();
                    window = ui.MainWindowHandle;
                    if (OwnWindow(window, ui.Id))
                    {
                        if (firstResponse == null && SendMessageTimeout(window, WmNull, 0, 0, ProbeFlags, 50, out _) != 0)
                            firstResponse = clock.Elapsed.TotalMilliseconds;
                        if (firstResponse != null && firstRow == null && GetProp(window, "Platzblick.RowsReady") == 1)
                            firstRow = clock.Elapsed.TotalMilliseconds;
                        if (worker == null && GetProp(window, "Platzblick.Worker") is var pid && pid > 0)
                        {
                            var candidate = Process.GetProcessById(checked((int)pid));
                            try
                            {
                                _ = candidate.SafeHandle; // Die Prozessreferenz bleibt auch nach dem Ende eindeutig.
                                Check(string.Equals(candidate.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase), "Der Scanner gehört nicht zur Messung.");
                                worker = candidate;
                            }
                            finally { if (worker == null) candidate.Dispose(); }
                        }
                    }
                    if (firstResponse == null || firstRow == null || worker == null) await Task.Delay(10);
                }

                Check(OwnWindow(window, ui.Id) && !worker.HasExited, "Fenster oder Scanner wurde vor dem Schließen beendet.");
                clock.Restart();
                Check(PostMessage(window, WmClose, 0, 0), "Das Messfenster konnte nicht geschlossen werden.");
                double? windowEnd = null, uiEnd = null, workerEnd = null;
                while (windowEnd == null || uiEnd == null || workerEnd == null)
                {
                    if (windowEnd == null && !OwnWindow(window, ui.Id)) windowEnd = clock.Elapsed.TotalMilliseconds;
                    if (uiEnd == null && ui.HasExited) uiEnd = clock.Elapsed.TotalMilliseconds;
                    if (workerEnd == null && worker.HasExited) workerEnd = clock.Elapsed.TotalMilliseconds;
                    if (windowEnd != null && uiEnd != null && workerEnd != null) break;
                    if (clock.Elapsed >= Limit) throw new TimeoutException($"{label}: Fenster, Oberfläche oder Scanner läuft nach dem Schließen weiter.");
                    await Task.Delay(10);
                }
                Check(ui.ExitCode == 0 && worker.ExitCode == 0, $"Fehler beim Beenden (Oberfläche {ui.ExitCode}, Scanner {worker.ExitCode}).");
                Console.WriteLine(FormattableString.Invariant($"{label} | {firstResponse:F1} | {firstRow:F1} | {windowEnd:F1} | {uiEnd:F1} | {workerEnd:F1}"));
            }
            finally
            {
                using (worker)
                {
                    try { await EndMeasurementProcess(ui, descendants: true); }
                    finally { if (worker != null) await EndMeasurementProcess(worker, descendants: false); }
                }
            }
        }
        finally { await RemoveMeasurementFolder(profile); }
    }

    static async Task EndMeasurementProcess(Process process, bool descendants)
    {
        if (process.HasExited) return;
        try { process.Kill(descendants); }
        catch (InvalidOperationException) when (process.HasExited) { }
        using var limit = new CancellationTokenSource(Limit);
        await process.WaitForExitAsync(limit.Token);
    }

    static async Task RemoveMeasurementFolder(string folder)
    {
        // Windows kann entpackte DLLs auch kurz nach dem Prozessende sperren.
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try { Directory.Delete(folder, true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (clock.Elapsed < TimeSpan.FromSeconds(5) && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50);
            }
        }
    }

    static bool OwnWindow(nint window, int process) => window != 0 &&
        GetWindowThreadProcessId(window, out var owner) != 0 && owner == (uint)process;

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint GetProp(nint window, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
