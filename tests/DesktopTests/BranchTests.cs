using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static T? Child<T>(DependencyObject? element, string name) where T : FrameworkElement
    {
        if (element == null) return null;
        if (element is T found && found.Name == name) return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (Child<T>(VisualTreeHelper.GetChild(element, i), name) is { } result) return result;
        return null;
    }

    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static async Task LocateInWorker(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, nameof(LocateInWorker))).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        await Task.Run(() =>
        {
            for (int i = 0; i < 205; i++)
            {
                File.WriteAllBytes(Path.Join(root, $"A{i:D3}"), [1]);
                File.WriteAllBytes(Path.Join(folder, $"A{i:D3}"), [1]);
                File.WriteAllBytes(Path.Join(folder, $"Bild {i:D3}"), []);
            }
        });
        var file = Path.Join(folder, "Bild 204");
        using var session = new ScanSession();
        Platzblick.Frame? latest = null;
        string? failure = null;
        var running = Task.Run(() => session.Run(f => Volatile.Write(ref latest, f),
            error => Volatile.Write(ref failure, error), _ => false));
        Request Jump(int revision, bool isFolder = false) => new(revision, root, [], "", Order.Name, false, false,
            Locate: new(file, isFolder), GroupBelow: 1, GroupName: "Gruppe");
        try
        {
            session.Send(Jump(1));
            await Until(() => Volatile.Read(ref latest) is { State: { Scanning: false, Watching: true } }, "Sprung beim Start");
            var first = latest!;
            var pages = first.Location!;
            Check(first.Table.Rows.Length == 0 && first.Skipped == null && pages.Count == 3 &&
                pages[root] == 200 && pages[folder] == 200 && pages["\0" + folder] == 200,
                "Der Scanprozess liefert nur die drei gesuchten Seiten.");
            session.Send(Jump(2) with { Expanded = [.. pages.Keys], Pages = pages, Locate = null });
            await Until(() => Volatile.Read(ref latest)?.Revision == 2, "Baum mit Gruppenseite");
            Check(latest!.Table.Rows.Single(r => r.FullPath == file) is { Depth: 2, Bytes: 0, IsFolder: false },
                "Exakte Datei nach Übertragung der Gruppenkennung.");
            for (int i = 3; i <= 152; i++) session.Send(Jump(i, isFolder: i % 2 == 0));
            await Until(() => Volatile.Read(ref latest)?.Revision == 152, "Letzter von 150 Sprüngen");
            Check(latest!.Location == null, "Datei ist kein Ordner.");
            File.Move(file, Path.Join(folder, "Verschoben"));
            Directory.CreateDirectory(file);
            await Until(() => Volatile.Read(ref latest)?.Location is { Count: 2 }, "Datei durch Ordner ersetzt");
            session.Send(Jump(153));
            await Until(() => Volatile.Read(ref latest)?.Revision == 153, "Dateisuche nach Typwechsel");
            Check(latest!.Location == null, "Keine Auswahl eines gleichnamigen Ordners.");
            session.Send(Jump(154, true) with { Stop = true });
            await Until(() => Volatile.Read(ref latest) is { Revision: 154, Location.Count: 2 }, "Sprung mit gestopptem Scan");
        }
        finally
        {
            session.Dispose();
            await running.WaitAsync(Limit);
        }
        Check(failure == null, "Scanprozess für Seitensprung");
        Console.WriteLine("Drei Seitengrenzen, 150 Folgeanfragen, Live-Typwechsel und Stopp geprüft.");
    }

    static async Task FrameQueue(string temp)
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        using var session = new ScanSession();
        var state = new Platzblick.Core.Snapshot(new(temp, [], [], 0, 0, 0), false, true);
        int received = 0;
        long last = -1;
        void Show(Platzblick.Frame value) { received++; last = value.Revision; }
        for (int i = 0; i < 1000; i++) session.Post(new(i, state, new([], 0), 0), dispatcher, Show);
        await Until(() => last == 999, "Letzte Ansicht");
        Check(received == 1, "Veraltete Ansichten nachgeholt");
        session.Post(new(1000, state, new([], 0), 0), dispatcher, Show);
        await Until(() => last == 1000, "Nächste Ansicht");
        session.Post(new(1001, state, new([], 0), 0), dispatcher, Show);
        session.Dispose();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Check(received == 2, "Ansicht nach Beenden");

        const long gib = 1024L * 1024 * 1024;
        Check(!ScanSession.LowMemory(5 * gib, 96 * gib, 20 * gib, 100 * gib, 18 * gib) &&
              !ScanSession.LowMemory(gib / 8, 8 * gib, 0, 12 * gib, 0) &&
              ScanSession.LowMemory(gib, 8 * gib, gib / 4, 12 * gib, 2 * gib) &&
              ScanSession.LowMemory(gib, 8 * gib, 3 * gib, 12 * gib, gib / 4) &&
              ScanSession.LowMemory(5 * gib, 8 * gib, 2 * gib, 12 * gib, 3 * gib), "Speichergrenzen");
        var root = Directory.CreateDirectory(Path.Join(temp, "Speicher")).FullName;
        var settings = Path.Join(temp, "Speicher.txt");
        File.WriteAllBytes(Path.Join(root, "Probe"), [1]);
        bool low = false;
        var w = new MainWindow(root, Prepared(settings), settings)
        {
            ShowActivated = false, Elevated = false,
            MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        await Until(() => w.Current?.Watching == true && w.Rows.Items.Count == 1, "Vor Speichergrenze");
        using var worker = Process.GetProcessById(w.WorkerId!.Value);
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze");
        await worker.WaitForExitAsync().WaitAsync(Limit);
        Check(w.Status.Text.Contains("Speichermangel") && w.Current?.Watching == false, "Abbruch sichtbar");
        Check(w.Rows.Items.Count == 0 && !w.Search.IsEnabled, "Veraltete Daten bei Speichergrenze");
        w.Apply(new(Scheme.Light, 100, UiLanguage.English));
        Check(w.Status.Text.Contains("low memory") && w.Title == $"Platzblick {MainWindow.CurrentVersion}", "Englischer Hinweis und Titel");
        Volatile.Write(ref low, false);
        Press(w.Restart);
        await Until(() => w.Current is { Watching: true, Error: null } && w.WorkerId != null, "Erneuter Scan");
        Check(w.Search.IsEnabled, "Suche nach erneutem Start");
        w.Search.Text = "missing";
        await Until(() => w.Rows.Items.Count == 0 && w.EmptyMessage.Text == "No matches", "Leere Suche");
        w.Stop();
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory", "Speichergrenze bei leerer Liste");
        Check(w.Status.Text.Contains("low memory") && w.EmptyMessage.Text == w.Status.Text &&
              (string)w.EmptyMessage.ToolTip == w.Status.Text, "Speicherhinweis bei leerer Liste");
        w.Apply(new(Scheme.Light, 100, UiLanguage.German));
        Check(w.EmptyMessage.Text.Contains("Speichermangel"), "Deutscher Speicherhinweis");
        w.Close();
        Console.WriteLine("1000 Meldungen, Abbruch, Speichergrenzen, Neustart und Titel geprüft.");
    }

    static async Task LiveTree(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Live")).FullName;
        var path = root;
        var chain = new List<string>();
        await Task.Run(() =>
        {
            foreach (int count in new[] { 24, 344, 92, 46, 43, 463 })
            {
                for (int i = 1; i < count; i++) File.WriteAllBytes(Path.Join(path, $"f{i}"), [1]);
                path = Directory.CreateDirectory(Path.Join(path, "Ordner")).FullName;
                chain.Add(path);
            }
            for (int i = 0; i < 15; i++) Directory.CreateDirectory(Path.Join(path, $"d{i}"));
            for (int i = 0; i < 5308; i++) File.WriteAllBytes(Path.Join(path, $"d{i % 15}", $"f{i}"), [1]);
            using var file = File.Create(Path.Join(path, "d0", "f0"));
            file.SetLength(1024 * 1024);
        });
        var window = Open(root, Path.Join(temp, "Live.txt"));
        var list = window.Rows;
        Row Find(string name) => list.Items.Cast<Row>().Single(r => r.FullPath == name);
        Button? Arrow(string name) => Child<Button>(list.ItemContainerGenerator.ContainerFromItem(Find(name)), "Toggle");
        await Until(() => window.Current is { Scanning: false, Watching: true }, "Überwachung");
        foreach (var part in chain.SkipLast(1))
        {
            Press(Arrow(part)!);
            await Until(() => Find(part).Expanded, "Übergeordneten Ordner öffnen");
        }
        Check(Find(path).FileCount == 5308 && list.Items.Count == 407, "Tiefer Testbaum");
        int events = 0, resets = 0, lost = 0;
        ((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged += (_, e) =>
        {
            events++;
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
        };
        async Task Change(bool inside = false)
        {
            var arrow = Arrow(path)!;
            var point = arrow.TranslatePoint(new Point(14, 14), list);
            var prior = window.Current!.Root.Bytes;
            events = 0;
            File.AppendAllText(inside ? Path.Join(path, "d0", "f0") : Path.Join(chain[^2], "f1"), "x");
            await Until(() => window.Current!.Root.Bytes == prior + 1, "Live-Änderung");
            if (arrow != Arrow(path) || list.InputHitTest(point) is not DependencyObject hit ||
                (hit != arrow && !arrow.IsAncestorOf(hit))) lost++;
            Check(events < 12, "Unveränderte Zeilen ersetzt");
            Console.WriteLine($"{list.Items.Count} Zeilen, ein Byte geändert, {events} Listenereignisse, {resets} Resets, {lost} Winkel verloren.");
        }
        await Change();
        await Change(true);
        var clock = Stopwatch.StartNew();
        Press(Arrow(path)!);
        await Until(() => Find(path).Expanded && list.Items.Count == 422, "Aufklappen nach Live-Änderung");
        Console.WriteLine($"5308 Dateien, 15 direkte Einträge, {clock.ElapsedMilliseconds} ms.");
        Check(list.SelectedItem as Row == Find(path), "Auswahl");
        var first = Path.Join(path, "d0");
        Press(Arrow(first)!);
        await Until(() => list.Items.Count == 523, "Weitere Seite");
        await Change();
        await Change(true);
        for (int i = 0; i < 3; i++)
        {
            Press(Arrow(path)!);
            await Until(() => !Find(path).Expanded && list.Items.Count == 407, "Schließen");
            var size = Find(path).Bytes;
            File.AppendAllText(Path.Join(path, "d0", "f0"), "x");
            Press(Arrow(path)!);
            await Until(() => Find(path).Expanded && Find(path).Bytes == size + 1 && list.Items.Count == 523,
                "Gleichzeitig ändern und erneut öffnen");
        }
        var rows = list.Items.Cast<Row>().ToArray();
        void Repeat() => window.ShowFrame(new(0, window.Current!, new(rows, rows.Length), 0));
        events = 0;
        Repeat();
        Check(events == 0, "Identischer Stand über 500 Zeilen");
        int index = list.SelectedIndex;
        Check(rows[index].FullPath == path, "Auswahl nach Wiederholung");
        foreach (var fraction in new[] { .4999999, .5000001, .502 })
        {
            rows[index] = rows[index] with { Fraction = fraction };
            Repeat();
            Check(list.SelectedItem as Row == rows[index], "Farb- oder Prozentgrenze verschluckt");
        }
        Check(lost == 0 && resets == 0, "Liste oder Winkel bei Live-Änderung ersetzt");
        window.Close();
    }

    static async Task WhileScanning(string temp, string folder, long after = 0, string? root = null)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        root = root == null ? Path.GetPathRoot(path)! : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var window = Open(root, Path.Join(temp, "prefs"));
        var chain = new Stack<string>();
        for (DirectoryInfo? step = new(path); step?.Parent != null && !step.FullName.Equals(root, StringComparison.OrdinalIgnoreCase); step = step.Parent) chain.Push(step.FullName);
        while (chain.TryPop(out var part))
        {
            Row? Target() => window.Rows.Items.Cast<Row>().FirstOrDefault(row => string.Equals(row.FullPath, part, StringComparison.OrdinalIgnoreCase));
            await Until(() => Target()?.HasChildren == true, "Ordner im laufenden Scan", TimeSpan.FromMinutes(8));
            if (part == path && after > 0)
                await Until(() => window.Current!.Root.FileCount >= after || !window.Current.Scanning, "Erfasste Dateien", TimeSpan.FromMinutes(12));
            var row = Target()!;
            window.Rows.SelectedItem = row;
            window.Rows.ScrollIntoView(row);
            Button? Arrow() => Child<Button>(window.Rows.ItemContainerGenerator.ContainerFromItem(Target()!), "Toggle");
            await Until(() => Arrow()?.IsVisible == true, "Winkel");
            var watch = Stopwatch.StartNew();
            Press(Arrow()!);
            await Until(() => Target()?.Expanded == true, "Pfeilklick", TimeSpan.FromSeconds(60));
            var ms = watch.Elapsed.TotalMilliseconds;
            var target = Target()!;
            var children = window.Rows.Items.Cast<Row>().SkipWhile(r => r != target).Skip(1).TakeWhile(r => r.Depth > target.Depth).Count();
            Console.WriteLine($"Tiefe {target.Depth}, {target.FileCount} Dateien, {children} Zeilen, {ms:F1} ms, Scan läuft={window.Current!.Scanning}, bisher {window.Current.Root.FileCount} Dateien.");
            if (part != path) continue;
            Check(children > 0, "Kein Inhalt");
            Console.WriteLine($"Überwachung={window.Current.Watching}, Zeilen={window.Rows.Items.Count}, Spitze UI {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB, Scanner {window.PeakBytes / 1048576} MiB.");
            await Task.Delay(1800);
            Check(Target()?.Expanded == true, "Ordner beim Aktualisieren wieder geschlossen");
            if (after == long.MaxValue)
            {
                Check(window.Current is { Scanning: false, Watching: true }, "Aktive Überwachung");
                for (int i = 0; i < 3; i++)
                {
                    Press(Arrow()!);
                    await Until(() => Target()?.Expanded == false, "Schließen nach Scanende");
                    watch.Restart();
                    Press(Arrow()!);
                    await Until(() => Target()?.Expanded == true && window.Rows.SelectedItem as Row == Target(), "Wieder öffnen");
                    Console.WriteLine($"Erneut geöffnet in {watch.ElapsedMilliseconds} ms.");
                }
            }
        }
        window.Close();
    }
}
