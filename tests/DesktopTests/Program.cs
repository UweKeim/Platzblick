using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [STAThread]
    static int Main(string[] args)
    {
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            string temp = Directory.CreateTempSubdirectory("Platzblick UI ").FullName;
            try
            {
                if (args.Length == 0)
                {
                    await Components(temp);
                    await Pages(temp);
                    await LiveTree(temp);
                    await FrameQueue(temp);
                    await MenuGroups(temp);
                    await Navigation(temp);
                    await Recycling(temp);
                    await PermanentActions(temp);
                    await Elevation(temp);
                    await LanguageTests(temp);
                    await FeedbackTests(temp);
                    await PrivateFeedbackTests(temp);
                    await Updates(temp);
                    await InstanceTests(temp);
                    await ColumnTests(temp);
                }
                else if (args is ["--measure", var exe, var runs]) Environment.ExitCode = await LaunchMetrics(temp, exe, int.Parse(runs));
                else if (args is ["--processes", var appPath]) await ProcessStarts(temp, appPath);
                else if (args is ["--menu"]) await MenuGroups(temp);
                else if (args is ["--columns"]) await ColumnTests(temp);
                else if (args is ["--windows"]) await InstanceTests(temp);
                else if (args is ["--queue"]) await FrameQueue(temp);
                else if (args is ["--live-tree"]) { await LiveTree(temp); await FrameQueue(temp); }
                else if (args is ["--watched", var root, var leaf]) await WhileScanning(temp, leaf, long.MaxValue, root);
                else if (args is ["--feedback"]) { await FeedbackTests(temp); await PrivateFeedbackTests(temp); }
                else if (args is ["--updates"]) { await LanguageTests(temp); await Updates(temp); }
                else if (args is ["--during", var path, var after]) await WhileScanning(temp, path, long.Parse(after));
                else if (args is ["--during", var branch]) await WhileScanning(temp, branch);
                else if (args is ["--expand", var folder]) await Expand(temp, folder);
                else await RealData(temp, args[0], args.Contains("--compare"));
                Console.WriteLine("OK");
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                Console.Error.WriteLine(ex);
            }
            finally
            {
                foreach (var window in app.Windows.Cast<Window>().ToArray()) window.Close();
                await RemoveMeasurementFolder(temp);
                app.Shutdown();
            }
        };
        app.Run();
        return Environment.ExitCode;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static async Task Until(Func<bool> condition, string name, TimeSpan? limit = null)
    {
        var start = Stopwatch.StartNew();
        while (!condition())
        {
            if (start.Elapsed > (limit ?? Limit)) throw new TimeoutException(name);
            await Task.Delay(20);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static MainWindow Open(string root, string settings)
    {
        var window = new MainWindow(root, Prepared(settings), settings) { ShowActivated = false };
        window.Show();
        return window;
    }

    static async Task Expand(string temp, string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var window = Open(Path.GetDirectoryName(path)!, Path.Join(temp, "prefs"));
        Row? Target() => window.Rows.Items.Cast<Row>().FirstOrDefault(row => row.FullPath == path);
        await Until(() => window.Current?.Scanning == false && Target()?.HasChildren == true, "Ausgangslage", TimeSpan.FromMinutes(3));
        var row = Target()!;
        var before = window.Rows.Items.Count;
        var clock = Stopwatch.StartNew();
        window.Toggle(row);
        await Until(() => Target()?.Expanded == true && window.Rows.Items.Count > before, "Aufklappen", TimeSpan.FromSeconds(60));
        var taken = clock.ElapsedMilliseconds;
        var children = window.Rows.Items.Cast<Row>().Where(r => r.Depth == row.Depth + 1).ToList();
        if (children[0].Page is { } page)
        {
            Check(children.Count == PageInfo.Limit + 1 && page.OtherBytes + children.Sum(r => r.Bytes) == row.Bytes, "Größe der Seite");
            Console.WriteLine($"Erste Seite von {page.Total} Einträgen, übrige Summe {page.OtherBytes} Byte.");
        }
        Console.WriteLine($"Aufklappen: {row.FileCount} Dateien, {row.Bytes} Bytes, {window.Rows.Items.Count - before} zusätzliche Zeilen, {taken} ms bis UI-Leerlauf.");
        var first = Target()!;
        window.Toggle(first);
        await Until(() => Target()?.Expanded == false && window.Rows.Items.Count == before, "Zuklappen");
        window.Close();
    }

    static async Task RealData(string temp, string path, bool compare)
    {
        var samples = new List<double>();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        var prev = Clock.Elapsed;
        timer.Tick += (_, _) =>
        {
            var now = Clock.Elapsed;
            samples.Add((now - prev).TotalMilliseconds);
            prev = now;
        };
        var window = Open(path, Path.Join(temp, "prefs"));
        await Until(() => window.Rows.Items.Count > 0 && window.Rows.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsVisible: true }, "Erste Zeile");
        Console.WriteLine($"Erste sichtbare Zeile ab Main: {Clock.ElapsedMilliseconds} ms, DPI: {VisualTreeHelper.GetDpi(window).PixelsPerInchX}");
        prev = Clock.Elapsed;
        timer.Start();
        var input = Stopwatch.StartNew();
        window.Stop();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.Status.Text.Contains("Angehalten"), "Kein sichtbarer Abbruch");
        Console.WriteLine($"Anhalten bis UI-Leerlauf: {input.Elapsed.TotalMilliseconds:F1} ms");
        var latency = new List<double>();
        var dispatcher = window.Dispatcher;
        using var cancel = new CancellationTokenSource();
        var probe = new Thread(() =>
        {
            while (!cancel.Token.WaitHandle.WaitOne(40))
            {
                var sent = Stopwatch.GetTimestamp();
                dispatcher.BeginInvoke(DispatcherPriority.Input, () => latency.Add(Stopwatch.GetElapsedTime(sent).TotalMilliseconds));
            }
        }) { IsBackground = true };
        probe.Start();
        var loop = Stopwatch.StartNew();
        window.Start(path);
        await Until(() => window.Current?.Scanning == false && window.Rows.Items.Count > 0, "Scan", TimeSpan.FromMinutes(18));
        timer.Stop();
        cancel.Cancel();
        probe.Join();
        if (latency.Count > 0)
        {
            latency.Sort();
            Console.WriteLine($"Dispatcher Eingabepriorität n={latency.Count}, p50={latency[latency.Count/2]:F1}, p95={latency[(int)(latency.Count*.95)]:F1}, p99={latency[(int)(latency.Count*.99)]:F1}, max={latency.Last():F1} ms");
        }
        var result = window.Current!;
        Console.WriteLine($"Scan mit Oberfläche: {loop.ElapsedMilliseconds} ms, {result.Root.FileCount} Dateien, {result.Root.Bytes} Bytes, {result.Root.Skipped} übersprungen, live={result.Watching}. Spitze UI {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB, Scanner {window.PeakBytes / 1048576} MiB");
        if (samples.Count > 0)
        {
            samples.Sort();
            Console.WriteLine($"UI-Timer 20 ms, n={samples.Count}, p50={samples[samples.Count/2]:F1}, p95={samples[(int)(samples.Count*.95)]:F1}, p99={samples[(int)(samples.Count*.99)]:F1}, max={samples.Last():F1} ms");
        }
        Check(result.Error == null, "Scanfehler: " + result.Error);
        var sw = Stopwatch.StartNew();
        window.Search.Text = ".dll";
        await Until(() => window.Count.Text.Contains("Treffer"), "Suchergebnis", TimeSpan.FromSeconds(40));
        Console.WriteLine($"Suche einschließlich Verzögerung: {sw.ElapsedMilliseconds} ms, {window.Count.Text}");
        window.Close();
        if (compare)
        {
            var reference = await Task.Run(() =>
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000
                };
                long count = 0, bytes = 0;
                foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options)) { count++; bytes += file.Length; }
                return (count, bytes);
            });
            Check(reference == (result.Root.FileCount, result.Root.Bytes), $"Andere Referenzsumme {reference}");
            Console.WriteLine("Dateizahl und Summe stimmen mit unabhängiger DirectoryInfo-Zählung überein.");
        }
    }

    static void Snapshot(MainWindow window, string name, double factor = 1) => Snapshot(window.Body, name, factor);

    static void Snapshot(FrameworkElement control, string name, double factor)
    {
        var output = Path.GetFullPath("artifacts/test");
        Directory.CreateDirectory(output);
        var image = new RenderTargetBitmap((int)Math.Ceiling(control.ActualWidth * factor),
            (int)Math.Ceiling(control.ActualHeight * factor), 96 * factor, 96 * factor, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(control), null, new Rect(0, 0, control.ActualWidth, control.ActualHeight));
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(file);
    }
    static async Task Components(string temp)
    {
        var root = Path.Join(temp, "Bestand");
        var settings = Path.Join(temp, "Ansicht.txt");
        var missing = Path.Join(root, "Fehlt");
        var window = Open(missing, settings);
        await Until(() => window.Current?.Error != null && window.EmptyMessage.Text.Contains("nicht"), "Fehleranzeige");
        Directory.CreateDirectory(root);
        window.Start(root);
        await Until(() => window.EmptyMessage.Text.Contains("leer") && window.Current?.Watching == true, "Leerer Ordner");
        List<Row> Rows() => window.Rows.Items.Cast<Row>().ToList();
        var photos = Path.Join(root, "Fotos");
        var work = Path.Join(root, "Projekte");
        var notes = Path.Join(work, "Planung.txt");
        Directory.CreateDirectory(photos);
        Directory.CreateDirectory(work);
        File.WriteAllBytes(Path.Join(photos, "Urlaub.jpg"), new byte[6500]);
        File.WriteAllBytes(notes, new byte[3000]);
        File.WriteAllBytes(Path.Join(root, "Prüfung.txt"), new byte[500]);
        await Until(() => Rows().Count == 3 && Rows()[0].Bytes == 6500 && window.Current?.Root.Bytes == 10000, "Live-Anlage");
        window.Rows.SelectedIndex = 1;
        window.Toggle(Rows()[1]);
        await Until(() => Rows().Count == 4 && Rows()[2].Name == "Planung.txt", "Aufklappen");
        var time = Stopwatch.StartNew();
        File.WriteAllBytes(notes, new byte[12000]);
        await Until(() => Rows()[0] is { Expanded: true, Bytes: 12000 } &&
            (window.Rows.SelectedItem as Row)?.Name == "Projekte" && window.Current?.Root.Bytes == 19000, "Neusortieren mit Auswahl");
        Console.WriteLine($"Live-Größenänderung im Fenster: {time.ElapsedMilliseconds} ms");
        window.ByName.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Rows()[0].Name == "Fotos" && Rows()[1].Expanded, "Sortieren");
        window.Search.Text = "plan";
        await Until(() => window.Count.Text.Contains("Treffer") && Rows().Single().FullPath == notes, "Suche");
        File.Move(notes, Path.Join(photos, "Ziel.txt"));
        await Until(() => window.EmptyMessage.Text == "Keine Treffer" && Rows().Count == 0, "Veralteter Suchtreffer");
        window.Search.Clear();
        await Until(() => Rows().Count == 3 && Rows()[0].Bytes == 18500, "Suchende");
        Directory.Delete(photos, true);
        await Until(() => Rows().Count == 2 && window.Current?.Root.Bytes == 500, "Ordner gelöscht");
        Check(Directory.GetFiles(root, "*", SearchOption.AllDirectories).LongLength == window.Current!.Root.FileCount, "Endstand");
        Console.WriteLine("Fehler, leer, live, Auswahl, Sortierung, Suche, Verschieben und Löschen geprüft.");

        var sizes = new[] { 25000000, 18500000, 9400000, 8310000, 6500000, 4200000, 3000000, 2160000, 1700000, 940000, 850000, 15000, 0 };
        string[] names = ["Aufnahmen", "Bibliothek", "Buchhaltung", "Dokumente", "Downloads", "Entwürfe",
            "Fotos", "Musik", "Sicherungen", "Unterlagen mit einem ausführlichen Namen für die Prüfung langer Texte", "Videos", "Webseiten", "Zeichnungen"];
        for (int i = 0; i < sizes.Length; i++)
        {
            var folder = Directory.CreateDirectory(Path.Join(root, names[i]));
            using var file = File.Create(Path.Join(folder.FullName, "Beispiel.dat"));
            file.SetLength(sizes[i]);
        }
        window.Start(root);
        await Until(() => window.Current?.Scanning == false && Rows().Count == names.Length + 2 && Rows()[0].HasChildren, "Beispielordner");
        window.Toggle(Rows()[0]);
        await Until(() => Rows().Count == names.Length + 3, "Beispielzeilen");
        foreach (var theme in new[] { Scheme.Auto, Scheme.Dark, Scheme.Light })
        {
            window.Apply(new(theme, 100));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(((SolidColorBrush)window.Background).Color.R < 100 == Palette.IsDark(theme), "Farbmodus");
            Check(window.Hamburger.IsVisible, "Menü nicht sichtbar");
            Snapshot(window, theme.ToString());
        }
        Console.WriteLine($"Aktuelle Windows-Skalierung: {VisualTreeHelper.GetDpi(window).DpiScaleX:P0}");
        window.Width = 600;
        window.Height = 650;
        foreach (var zoom in new[] { 90, 100, 130, 160 })
        {
            window.Apply(new(Scheme.Dark, zoom));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            foreach (var element in new FrameworkElement[] { window.Search, window.Drives, window.Hamburger, window.Restart, window.BySize })
            {
                var point = element.TranslatePoint(new Point(element.ActualWidth, element.ActualHeight), window.Body);
                Check(point.X <= window.Body.ActualWidth + 2 && point.Y <= window.Body.ActualHeight + 2, $"Außerhalb bei {zoom} %: {element.Name}");
            }
            Check(window.Search.ActualWidth > 80 && window.Rows.ActualHeight > 30, "Platz für Tabelle und Suche");
            if (zoom == 160) Snapshot(window, "Schmal", 2);
        }
        window.Larger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check((string)window.Zoom.Content == "160 %", "Obergrenze");
        window.Change(_ => new(Scheme.Light, 130));
        using var previousWorker = Process.GetProcessById(window.WorkerId!.Value);
        window.Close();
        Check(await window.Saving && Preferences.Read(settings) == new Preferences(Scheme.Light, 130), "Sofortiger Abschluss nach Änderung");
        await previousWorker.WaitForExitAsync().WaitAsync(Limit);
        window = Open(root, settings);
        await Until(() => window.LightMode.Background == window.Resources["Primary"] && (string)window.Zoom.Content == "130 %", "Neustart");
        Check(!new Preferences().Save(Path.Join(settings, "nicht-schreibbar")), "Speicherfehler nicht erkannt");
        File.WriteAllText(settings, "ungültig");
        Check(Preferences.Read(settings) == new Preferences(), "Defekte Einstellungen");
        window.Start(missing);
        window.Start(work);
        await Until(() => window.Current?.Root.Name == work && window.EmptyMessage.Text.Contains("leer"), "Zielwechsel");
        window.Up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => window.Current?.Root.Name == root && Rows().Count > 0, "Übergeordneter Ordner");
        using var interruptedWorker = Process.GetProcessById(window.WorkerId!.Value);
        Check(interruptedWorker.MainModule?.FileName == Path.Join(AppContext.BaseDirectory, "Platzblick.exe"), "Falscher Testprozess");
        interruptedWorker.Kill();
        await Until(() => window.Status.Text.Contains("unterbrochen"), "Abbruch des Scanprozesses");
        await Task.Delay(200);
        Check(window.Current?.Watching == false && window.WorkerId == null, "Alte Live-Anzeige nach Prozessende");
        window.Start(root);
        window.Stop();
        await Task.Delay(350);
        Check(window.Current == null && window.Status.Text.Contains("Angehalten") && window.Rows.Items.Count == 0, "Alter Scan nach Abbruch");
        window.Start(root);
        await Until(() => window.Current?.Scanning == false && Rows().Count > 0, "Erneuter Scan");
        using var finalWorker = Process.GetProcessById(window.WorkerId!.Value);
        window.Close();
        await finalWorker.WaitForExitAsync().WaitAsync(Limit);
        Console.WriteLine("Prozessende und Wiederanlauf nach erzwungenem Scanabbruch geprüft.");
        Console.WriteLine("Farben, Zoom, schmal, DPI-Rendering, Speicherung, Neustart, schneller Wechsel und Abbruch geprüft.");
    }
}
