using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "Sleep")]
    static extern void PauseDispatcher(uint milliseconds);

    static async Task InstanceTests(string temp)
    {
        var settings = Path.Join(temp, "Windows.txt");
        var client = Prepared(settings);
        var path = Directory.CreateDirectory(Path.Join(temp, "Fenster Ä")).FullName;
        var child = Directory.CreateDirectory(Path.Join(path, "Urlaub")).FullName;
        var other = Directory.CreateDirectory(path + " 2").FullName;
        for (int i = 0; i < 140; i++) File.WriteAllBytes(Path.Join(path, $"Foto {i:000}.jpg"), [1]);
        File.WriteAllBytes(Path.Join(child, "Ein Foto.jpg"), [1]);
        File.WriteAllBytes(Path.Join(other, "Daten"), [2]);
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, path);
        Check(WindowInstances.Normalize(relative + @"\.\") == path &&
            WindowInstances.Normalize(@"C:\") != WindowInstances.Normalize(@"D:\") &&
            WindowInstances.Normalize(@"\\server\share\Fotos\..\Bilder\") == @"\\server\share\Bilder", "Zielvergleich");

        var launches = new List<ProcessStartInfo>();
        MainWindow OpenWindow(string root, bool last = false, bool separate = false, bool admin = false)
        {
            var w = new MainWindow(root, client, settings)
            {
                Elevated = admin, ShowActivated = false, Instances = new WindowInstances(settings, admin),
                LastWindow = last, ForceWindow = separate,
                Launch = info => { lock (launches) launches.Add(info); }
            };
            w.Show();
            return w;
        }
        static Task Ready(MainWindow w) => Until(() => w.AutomaticUpdates.IsEnabled && w.Current is { Scanning: false, Watching: true }, "Fenster bereit");
        static async Task Reused(MainWindow w)
        {
            await Until(() => !w.IsVisible, "Fenster wiederverwendet");
            Check(w.WorkerId == null && w.Current == null, "Kein zweiter Scan");
        }

        var first = OpenWindow(path);
        await Ready(first);
        var pid = first.WorkerId;
        var menu = MenuCommand(first, "NewWindow");
        Check((string)menu.Header == "Neues Fenster" && menu.InputGestureText == "Strg+N", "Menüeintrag");
        Choose(menu);
        await Until(() => { lock (launches) return launches.Count == 1; }, "Neues Fenster per Menü");
        Check(ApplicationCommands.New.InputGestures.OfType<KeyGesture>().Any(g => g.Key == Key.N && g.Modifiers == ModifierKeys.Control)
            && ApplicationCommands.New.CanExecute(null, first.Rows), "Strg+N");
        ApplicationCommands.New.Execute(null, first.Rows);
        await Until(() => { lock (launches) return launches.Count == 2; }, "Neues Fenster per Tastatur");
        Check(launches.All(p => p.ArgumentList is ["--new-window", var folder] && folder == path && !p.UseShellExecute), "Startziel");

        var probe = new WindowInstances(settings, false);
        var native = new WindowInteropHelper(first).Handle;
        Check(probe.Claim(0, path, false, false, out var same) == StartChoice.Activate && native == same, "Passendes HWND");
        // Den Dispatcher dieses Testfensters vorübergehend anhalten. Die Gegenstelle muss zeitlich begrenzt aufgeben.
        var ping = Task.Run(() => probe.Activate(native));
        for (int i = 0; !ping.IsCompleted && i < 50; i++) PauseDispatcher(50);
        Check(ping.IsCompleted && !await ping, "Hängendes Fenster mit begrenzter Wartezeit");
        Check(await Task.Run(() => probe.Activate(native)), "Nach erneuter Antwort aktivieren");

        var page = (Row)first.Rows.Items[0];
        Check(page.Page != null, "Erste Seite");
        first.Rows.SelectedIndex = 0;
        KeyDown(first.Rows, Key.Right);
        await Until(() => first.Rows.Items[0] is Row { Page.Offset: 100 }, "Zweite Seite");
        first.Rows.SelectedIndex = 30;
        first.Rows.ScrollIntoView(first.Rows.SelectedItem);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var selected = first.Rows.SelectedItem;
        var offset = first.Rows.ItemContainerGenerator.ContainerFromIndex(30);
        Check(offset != null && first.Rows.ItemContainerGenerator.ContainerFromIndex(0) == null, "Liste gescrollt");
        first.WindowState = WindowState.Minimized;
        await Reused(OpenWindow(relative.ToUpperInvariant() + @"\"));
        await Until(() => first.WindowState != WindowState.Minimized, "Minimiertes Fenster wiederhergestellt");
        Check(first.WorkerId == pid && first.Rows.SelectedItem == selected && first.Rows.Items[0] is Row { Page.Offset: 100 } &&
            first.Rows.ItemContainerGenerator.ContainerFromIndex(30) != null, "Seite und Auswahl nach Rückkehr");
        first.Search.Text = "Foto 014";
        await Until(() => first.Rows.Items.Count == 1, "Suche vor Mehrfachstart");
        await Reused(OpenWindow(other, last: true));
        Check(first.WorkerId == pid && first.Search.Text == "Foto 014" && first.Rows.Items.Count == 1, "Suche erhalten");

        var second = OpenWindow(other);
        await Ready(second);
        Check(second.WorkerId != pid && second.Current!.Root.Bytes == 1, "Ähnliche Namen getrennt");
        second.WindowState = WindowState.Minimized;
        second.Instances!.Active();
        await Reused(OpenWindow(path, last: true));
        await Until(() => second.WindowState != WindowState.Minimized, "Zuletzt aktives Fenster");
        var extra = OpenWindow(path, separate: true);
        await Ready(extra);
        Check(extra.WorkerId != pid, "Explizites separates Fenster");
        extra.Close();
        var admin = OpenWindow(path, admin: true);
        await Ready(admin);
        Check(admin.WorkerId != pid, "Berechtigungen trennen");
        await Reused(OpenWindow(path, admin: true));
        admin.Close();

        foreach (bool english in new[] { false, true })
        {
            Check(new Preferences(english ? Scheme.Dark : Scheme.Light, 160, english ? UiLanguage.English : UiLanguage.German).Save(settings), "Sprache und Zoom");
            var branch = OpenWindow(english ? temp : child);
            branch.Width = branch.MinWidth;
            branch.Height = branch.MinHeight;
            await Until(() => branch.StartupPanel.IsVisible, "Überschneidung in beiden Richtungen");
            Check(branch.WorkerId == null && branch.StartupAction.IsFocused && branch.StartupSeparate.IsVisible &&
                !branch.Browser.IsEnabled && !ApplicationCommands.New.CanExecute(null, branch.StartupAction) &&
                branch.StartupTitle.Text.Contains(english ? "overlap" : "überschneiden"), "Scan erst nach Entscheidung");
            var bottom = branch.StartupCancel.TranslatePoint(new Point(0, branch.StartupCancel.ActualHeight), branch.Body).Y;
            Check(bottom <= branch.Body.ActualHeight && branch.StartupInfo.ActualHeight > 40, "Schaltflächen ohne Scrollen erreichbar");
            Snapshot(branch, english ? "OverlapEn" : "OverlapDe", 1.5);
            if (english) Check(KeyDown(branch.StartupAction, Key.Escape), "Abbruch per Escape");
            else Press(branch.StartupAction);
            await Reused(branch);
        }
        Check(new Preferences(Scheme.Dark, 100, UiLanguage.German).Save(settings), "Profil zurücksetzen");
        var nested = OpenWindow(child);
        await Until(() => nested.StartupPanel.IsVisible, "Separater Scan angeboten");
        Press(nested.StartupSeparate);
        await Ready(nested);
        Check(nested.WorkerId != pid && nested.Current!.Root.Bytes == 1, "Bewusst separat scannen");
        nested.Close();

        var next = new Version(99, 0, 0);
        client.Check = _ => Task.FromResult<Version?>(next);
        foreach (var w in new[] { first, second })
        {
            Choose(MenuCommand(w, "CheckUpdates"));
            await Until(() => w.InstallUpdate.IsVisible && w.InstallUpdate.IsEnabled, "Update gefunden");
            Press(w.InstallUpdate);
            Check(w.UpdateText.Text.Contains("anderen Platzblick") && w.InstallUpdate.IsEnabled, "Hinweis und Wiederholung");
        }
        Check(client.Installs == 0 && first.Search.Text == "Foto 014" && second.IsVisible, "Kein Verlust durch parallele Update-Versuche");
        second.Close();
        File.WriteAllBytes(Path.Join(path, "Foto 014 neu.jpg"), [1]);
        await Until(() => first.Rows.Items.Count == 2, "Verbleibendes Fenster bleibt live");
        client.Install = (_, token) => Task.Delay(-1, token);
        Press(first.InstallUpdate);
        await Until(() => client.Installs == 1, "Installation nach Schließen");
        var waiting = OpenWindow(other, separate: true);
        await Until(() => waiting.StartupPanel.IsVisible, "Kein neuer Scan während Installation");
        Check(!waiting.StartupSeparate.IsVisible && waiting.WorkerId == null, "Update auch bei separatem Start beachten");
        Press(first.DismissUpdate);
        await Until(() => first.InstallUpdate.IsEnabled && first.InstallUpdate.IsVisible, "Abbruch des Downloads");
        Press(waiting.StartupAction);
        await Ready(waiting);
        waiting.Close();
        first.Start(other);
        await Until(() => first.Current is { Watching: true } && first.WorkerId != pid, "Zielwechsel");
        await Reused(OpenWindow(other));
        var previous = OpenWindow(path);
        await Ready(previous);
        previous.Close();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Install = (progress, _) => { progress.Report(100); return done.Task; };
        Press(first.InstallUpdate);
        await Until(() => client.Installs == 2 && !first.Browser.IsEnabled, "Anwendungswechsel begonnen");
        var id = Guid.NewGuid();
        using var rendered = new EventWaitHandle(false, EventResetMode.ManualReset, MainWindow.SignalName(id));
        var updated = new MainWindow(other, client, settings)
        {
            ShowActivated = false, ForceWindow = true, Elevated = false, Instances = new WindowInstances(settings, false)
        };
        updated.ConfirmStartup(id, update: true);
        updated.Show();
        await Until(() => rendered.WaitOne(0), "Neues Fenster meldet Bereitschaft");
        await Task.Delay(250);
        done.SetResult();
        await Until(() => !first.IsVisible, "Erfolgreiche Installation");
        Check(!updated.StartupPanel.IsVisible, "Updatefenster wartet selbstständig auf sein bisheriges Fenster");
        await Ready(updated);
        updated.Close();
        Check(client.Installs == 2 && client.Path == other, "Nur eine erfolgreiche Installation mit aktuellem Ziel");
        await ProcessStarts(temp, Path.Join(AppContext.BaseDirectory, "Platzblick.exe"));
        Console.WriteLine("Fensterwahl, Zielwechsel, Seiten, Suche, Berechtigungsstufen und Updateabstimmung OK.");
    }

    static async Task ProcessStarts(string temp, string exe)
    {
        var key = Guid.NewGuid().ToString("N");
        string profile = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Platzblick.Benchmarks", key);
        var windows = new List<Process>();
        var workers = new List<Process>();
        var path = Directory.CreateDirectory(Path.Join(temp, "Gleiches Ziel")).FullName;
        File.WriteAllBytes(Path.Join(path, "Eintrag.txt"), [2]);
        Process Start(string target)
        {
            var info = new ProcessStartInfo(Path.GetFullPath(exe)) { WorkingDirectory = temp, UseShellExecute = false };
            info.ArgumentList.Add("--benchmark");
            info.ArgumentList.Add(key);
            info.ArgumentList.Add(target);
            var app = Process.Start(info)!;
            windows.Add(app);
            return app;
        }
        static nint Window(Process app)
        {
            app.Refresh();
            return app.HasExited ? 0 : app.MainWindowHandle;
        }
        async Task<Process> Worker(Process app)
        {
            await Until(() => Window(app) is var h && OwnWindow(h, app.Id) && GetProp(h, "Platzblick.RowsReady") == 1, "Bedienbarer Prozess");
            var worker = Process.GetProcessById((int)GetProp(Window(app), "Platzblick.Worker"));
            _ = worker.SafeHandle;
            Check(string.Equals(worker.MainModule?.FileName, Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase), "Eigener Scanprozess");
            workers.Add(worker);
            return worker;
        }
        try
        {
            Prepared(Path.Join(profile, "Anzeige.txt"));
            var a = Start(path);
            var b = Start(path.ToUpperInvariant() + @"\");
            await Until(() => a.HasExited || b.HasExited, "Zeitgleiche Starts zusammenführen");
            var owner = a.HasExited ? b : a;
            Check((a.HasExited ? a : b).ExitCode == 0 && !owner.HasExited, "Ein Prozess übrig");
            var scan = await Worker(owner);
            var third = Start(path);
            await Until(() => third.HasExited, "Dritter Start");
            Check(third.ExitCode == 0 && GetProp(Window(owner), "Platzblick.Worker") == scan.Id && !scan.HasExited, "Ein unveränderter Scanner");
            owner.Kill();
            await Until(() => owner.HasExited && scan.HasExited, "Scanner nach Prozessabbruch beendet");
            var reopened = Start(path);
            var next = await Worker(reopened);
            Check(reopened.CloseMainWindow(), "Fenster schließen");
            await Until(() => reopened.HasExited && next.HasExited, "Neustart und reguläres Ende");
            Check(reopened.ExitCode == 0 && next.ExitCode == 0, "Rückgabewerte nach Neustart");
            Console.WriteLine("Zwei gleichzeitige Starts, erneuter Aufruf, Prozessabbruch und Neustart OK.");
        }
        finally
        {
            foreach (var p in windows.Concat(workers))
            {
                using (p) await EndMeasurementProcess(p, descendants: windows.Contains(p));
            }
            await RemoveMeasurementFolder(profile);
        }
    }
}
