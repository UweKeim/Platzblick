using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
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
                    await TreePages(temp);
                    await LiveTree(temp);
                    await FrameQueue(temp);
                    await LocateInWorker(temp);
                    await SpaceMapTests(temp);
                    await SpaceMapLayout(temp);
                    await BookmarkTests(temp);
                    await BookmarkLimit(temp);
                    await BookmarkScreenshots(temp);
                    await ResultJumpTests(temp);
                    await ResultJumpScreenshots(temp);
                    await MenuGroups(temp);
                    await Navigation(temp);
                    await Recycling(temp);
                    await PermanentActions(temp);
                    await MixedPaths(temp);
                    await StartSurface(temp);
                    await Elevation(temp);
                    await StartupTests(temp);
                    await LanguageTests(temp);
                    await FeedbackTests(temp);
                    await PrivateFeedbackTests(temp);
                    await Updates(temp);
                    await InstanceTests(temp);
                    await WindowPlacementTests(temp);
                    await TipWorkerTests(temp);
                    await EntryTipTests(temp);
                    await UsageTests(temp);
                    await FolderOverviewTests(temp);
                    await ContrastTests(temp);
                    await AccessTests(temp);
                    await ExclusionTests(temp);
                    await IndexTests(temp);
                    await FavoriteTests(temp);
                    await ColumnTests(temp);
                    await LargestFiles(temp);
                    await SearchKinds(temp);
                    await ComparisonTests(temp);
                    await FolderRefreshTests(temp);
                    await SkippedTests(temp);
                    await GroupedJump(temp);
                    await GroupingTests(temp);
                    await FileTypeTests(temp);
                    await ReadModeStorage(temp);
                    await ReadModeTests(temp);
                    await SystemFileTests(temp);
                }
                else if (args is ["--measure", var exe, var runs]) Environment.ExitCode = await LaunchMetrics(temp, exe, int.Parse(runs));
                else if (args is ["--processes", var appPath]) await ProcessStarts(temp, appPath);
                else if (args is ["--handover"])
                {
                    var folder = Directory.CreateDirectory(Path.Join(temp, "Bestand", "Aufnahmen"));
                    File.WriteAllText(Path.Join(folder.FullName, "Notiz.txt"), "Test");
                    await StartSurface(temp);
                    await Elevation(temp);
                    await Navigation(temp);
                    await AdministratorStartup(temp);
                    await NewsPreferences(temp);
                }
                else if (args is ["--page-metrics"]) await PageMetrics(temp);
                else if (args is ["--tree-pages"]) { await Pages(temp); await TreePages(temp); }
                else if (args is ["--paths"]) await MixedPaths(temp);
                else if (args is ["--menu"]) await MenuGroups(temp);
                else if (args is ["--columns"]) await ColumnTests(temp);
                else if (args is ["--largest-during", var reference]) await LargestDuringScan(temp, reference);
                else if (args is ["--largest"]) await LargestFiles(temp);
                else if (args is ["--read-mode"]) await ReadModeTests(temp);
                else if (args is ["--system-files"]) await SystemFileTests(temp);
                else if (args is ["--read-storage"]) await ReadModeStorage(temp);
                else if (args is ["--types"]) await FileTypeTests(temp);
                else if (args is ["--group"]) { await GroupedJump(temp); await GroupingTests(temp); }
                else if (args is ["--group-jump"]) await GroupedJump(temp);
                else if (args is ["--skipped"]) await SkippedTests(temp);
                else if (args is ["--refresh"]) await FolderRefreshTests(temp);
                else if (args is ["--changes"]) await ComparisonTests(temp);
                else if (args is ["--kinds"]) await SearchKinds(temp);
                else if (args is ["--windows"]) await InstanceTests(temp);
                else if (args is ["--favorites"]) await FavoriteTests(temp);
                else if (args is ["--access"]) await AccessTests(temp);
                else if (args is ["--contrast"]) await ContrastTests(temp);
                else if (args is ["--exclusions"]) await ExclusionTests(temp);
                else if (args is ["--index"]) await IndexTests(temp);
                else if (args is ["--usage"]) await UsageTests(temp);
                else if (args is ["--overview"]) await FolderOverviewTests(temp);
                else if (args is ["--entry-tips"]) { await TipWorkerTests(temp); await EntryTipTests(temp); }
                else if (args is ["--window-placement"]) await WindowPlacementTests(temp);
                else if (args is ["--bookmark-during", var bRoot, var bName]) await ResultJumpDuringScan(temp, bRoot, bName, true);
                else if (args is ["--jump-during", var scanRoot, var scanName]) await ResultJumpDuringScan(temp, scanRoot, scanName);
                else if (args is ["--jump-shots"]) await ResultJumpScreenshots(temp);
                else if (args is ["--bookmark-limit"]) await BookmarkLimit(temp);
                else if (args is ["--bookmark-shots"]) await BookmarkScreenshots(temp);
                else if (args is ["--map-shots"]) await SpaceMapLayout(temp);
                else if (args is ["--map"]) await SpaceMapTests(temp);
                else if (args is ["--bookmarks"]) await BookmarkTests(temp);
                else if (args is ["--layout"]) await Components(temp);
                else if (args is ["--jump"]) await ResultJumpTests(temp);
                else if (args is ["--locate"]) await LocateInWorker(temp);
                else if (args is ["--queue"]) await FrameQueue(temp);
                else if (args is ["--live-tree"]) { await LiveTree(temp); await FrameQueue(temp); }
                else if (args is ["--watched", var root, var leaf]) await WhileScanning(temp, leaf, long.MaxValue, root);
                else if (args is ["--feedback"]) { await FeedbackTests(temp); await PrivateFeedbackTests(temp); }
                else if (args is ["--missing-language", var fallback]) await MissingLanguage(temp, fallback);
                else if (args is ["--languages"]) await LanguageTests(temp);
                else if (args is ["--startup"]) await StartupTests(temp);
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

    static async Task AccessTests(string temp)
    {
        var root = Path.Join(temp, "Access");
        var folder = Directory.CreateDirectory(Path.Join(root, "Fotos"));
        File.WriteAllBytes(Path.Join(folder.FullName, "Bild.png"), new byte[2048]);
        var w = Open(root, Path.Join(temp, "access-settings"));
        await Until(() => w.Current?.Scanning == false && w.Rows.Items.Count == 1, "Baum für UI Automation");
        w.Apply(new(Scheme.Dark, 160, UiLanguage.German));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var list = FrameworkElementAutomationPeer.CreatePeerForElement(w.Rows)!;
        AutomationPeer Peer(int index)
        {
            w.Rows.UpdateLayout();
            list.ResetChildrenCache();
            return list.GetChildren()[index];
        }
        void Verify(int index, string name, string kind, params string[] parts)
        {
            var item = Peer(index);
            var status = item.GetItemStatus();
            Check(item.GetName() == name && status.StartsWith(kind + ",") && parts.All(part => status.Contains(part)),
                $"UI Automation {item.GetName()} / {status}");
        }
        Verify(0, "Fotos", "Ordner", "Zugeklappt", Display.Files(1), Display.Size(2048), Display.Share(1));
        w.Toggle((Row)w.Rows.Items[0]);
        await Until(() => w.Rows.Items.Count == 2, "Offener Ordner");
        Verify(0, "Fotos", "Ordner", "Aufgeklappt");
        Verify(1, "Bild.png", "Datei", "Ebene 2", Display.Size(2048));
        w.Apply(new(Scheme.Light, 100, UiLanguage.English));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Verify(0, "Fotos", "Folder", "Expanded");
        Verify(1, "Bild.png", "File", "Level 2", Display.Share(1));

        var display = new Display();
        string Read(Row row, string property) => (string)display.Convert(row, typeof(string), property, Display.Culture);
        var parent = (Row)w.Rows.Items[0];
        var page = parent with { Page = new(root, 0, 130, 1024, false) };
        Check(Read(page, "itemStatus") == "" && Read(page, "range").Contains("130"), "Paging");
        var group = parent with { GroupParent = root, IsFolder = false };
        Check(Read(group, "itemStatus").Contains(TextExtension.T("PageGroup")) && Read(group, "itemStatus").Contains("Expanded"), "Group");
        Check(Read(parent with { Skipped = 3 }, "itemStatus").Contains(TextExtension.T("Ignored", 3)), "Skipped");
        var system = parent with { FullPath = @"C:\pagefile.sys", IsFolder = false, HasChildren = false };
        Check(Read(system, "range").Contains(TextExtension.T("ErrorSystemProtected")), "Protected");
        w.Toggle(parent);
        await Until(() => w.Rows.Items.Count == 1, "Closed folder");
        Verify(0, "Fotos", "Folder", "Collapsed");
        w.Search.Text = "Bild.png";
        await Until(() => w.Rows.Items.Count == 1 && ((Row)w.Rows.Items[0]).Name == "Bild.png", "Search");
        Verify(0, "Bild.png", "File", Display.Size(2048));
        Check(!Peer(0).GetItemStatus().Contains("Level"), "Flat search");
        w.Close();
        await w.Saving;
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

    static void Snapshot(FrameworkElement control, string name, double factor, string output = "artifacts/test")
    {
        Directory.CreateDirectory(output);
        var image = new RenderTargetBitmap((int)Math.Ceiling(control.ActualWidth * factor),
            (int)Math.Ceiling(control.ActualHeight * factor), 96 * factor, 96 * factor, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        var bounds = new Rect(control.RenderSize);
        var viewport = control.LayoutTransform.TransformBounds(bounds);
        viewport.Offset(VisualTreeHelper.GetOffset(control));
        Visual source = control;
        // Ein VisualBrush eines RTL-Kindes allein verliert die Richtungsumkehr des Fensters.
        if (control.FlowDirection == FlowDirection.RightToLeft &&
            PresentationSource.FromVisual(control)?.RootVisual is Visual root && root != control)
        {
            viewport = control.TransformToAncestor(root).TransformBounds(bounds);
            source = root;
        }
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(source) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = viewport }, null, bounds);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(file);
    }
    static void SnapshotPopup(MainWindow w, ContextMenu menu, string name, string output)
    {
        // Das Kontextmenü hat ein eigenes Fenster. Beide WPF-Flächen ohne Desktop aufnehmen.
        var origin = w.Body.PointFromScreen(menu.PointToScreen(new Point()));
        var scene = new Canvas { Background = new VisualBrush(w.Body) };
        var popup = new Border { Width = menu.ActualWidth, Height = menu.ActualHeight, Background = new VisualBrush(menu) };
        scene.Children.Add(popup);
        Canvas.SetLeft(popup, origin.X);
        Canvas.SetTop(popup, origin.Y);
        scene.Measure(w.Body.RenderSize);
        scene.Arrange(new Rect(w.Body.RenderSize));
        Snapshot(scene, name, 1, output);
    }

    static async Task SearchKinds(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Sucharten")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Projekt")).FullName;
        var other = Directory.CreateDirectory(Path.Join(root, "Archiv")).FullName;
        var file = Path.Join(other, "Projekt");
        File.WriteAllBytes(file, [1]);
        File.WriteAllBytes(Path.Join(folder, "Projekt.txt"), [2, 3]);
        var w = Open(root, Path.Join(temp, "Kinds.txt"));
        var rows = w.Rows;
        Row At(int i) => (Row)rows.Items[i];
        void Select(SearchKind kind)
        {
            Press(w.Kinds);
            var menu = w.Kinds.ContextMenu!;
            var items = menu.Items.Cast<MenuItem>().ToArray();
            Check(menu.IsOpen && items.Length == 3 && items.Single(i => i.IsChecked).Header.Equals(w.KindLabel.Text), "Aktive Trefferart");
            menu.IsOpen = false;
            Choose(items.Single(i => i.Header.Equals(TextExtension.T(kind.ToString()))));
        }

        await Until(() => w.Current is { Scanning: false, Watching: true } && rows.Items.Count == 2, "Vollständiger Baum");
        var worker = w.WorkerId;
        Check(!w.Kinds.IsVisible, "Kein Filter im Baum");
        w.Search.Focus();
        w.Search.Text = "pROJ";
        await Until(() => w.Count.Text == "3 Treffer" && rows.Items.Count == 3, "Alle Treffer");
        Check(w.KindLabel.Text == "Alle" && w.Search.MoveFocus(new(FocusNavigationDirection.Next)) && w.Kinds.IsFocused,
            "Trefferarten per Tab erreichen");
        Select(SearchKind.Files);
        await Until(() => rows.Items.Count == 2 && At(0).Name == "Projekt.txt", "Nur Dateien");
        Check(w.Search.IsFocused && At(1).FullPath == file && w.Current!.Root.Bytes == 3 && w.Bytes.Text == "3 Byte",
            "Fokus, Zweig und Gesamtgröße");
        Press(w.ByName);
        await Until(() => At(0).FullPath == file && At(1).Name == "Projekt.txt", "Dateien nach Namen");
        rows.SelectedIndex = 0;
        w.BeginRecycle(At(0), true);
        await Until(() => w.ConfirmRecycle.IsEnabled, "Löschvorschau");
        Check(w.RecyclePath.Text == file, "Gleichnamiger Ordner ausgeschlossen");
        Press(w.CancelRecycle);
        Check(File.Exists(file) && Directory.Exists(folder), "Löschung abgebrochen");
        Select(SearchKind.Folders);
        Select(SearchKind.All);
        Select(SearchKind.Files);
        Select(SearchKind.Folders);
        await Until(() => rows.Items.Count == 1 && At(0).FullPath == folder && rows.SelectedIndex == -1, "Letzte Wahl gewinnt");
        w.Search.Text = "Projekt.txt";
        await Until(() => w.EmptyMessage.Text == "Keine Treffer" && rows.Items.Count == 0, "Nur Dateiname");
        Check(w.KindLabel.Text == "Ordner" && w.Kinds.IsVisible, "Trefferart trotz leerer Liste");
        w.Search.Text = "Projekt";
        await Until(() => rows.Items.Count == 1 && At(0).FullPath == folder, "Neuer Begriff");
        rows.SelectedIndex = 0;
        Check(w.PrepareRowMenu(), "Ordnermenü");
        Choose(rows.ContextMenu!.Items.OfType<MenuItem>().Single(m => m.Header.Equals(TextExtension.T("Largest"))));
        w.Search.Text = "Projekt";
        w.FileExtension.Text = "txt";
        await Until(() => rows.Items.Count == 1 && At(0).Name == "Projekt.txt", "Größte Dateien unabhängig");
        Check(!w.Kinds.IsVisible && !At(0).IsFolder, "Kein Typfilter in der Dateiliste");
        Press(w.FileBack);
        await Until(() => rows.Items.Count == 1 && (rows.SelectedItem as Row)?.FullPath == folder, "Ordnerwahl wiederhergestellt");
        Check(w.Search.Text == "Projekt" && w.Kinds.IsVisible && w.KindLabel.Text == "Ordner", "Gleicher Suchtext bei Rückkehr");
        Choose(MenuCommand(w, "Settings"));
        SelectLanguage(w, UiLanguage.English);
        Press(w.Back);
        await Until(() => w.Kinds.IsVisible && w.KindLabel.Text == "Folders" && w.Count.Text == "1 match", "Einstellungen");
        Check(AutomationProperties.GetName(w.Kinds).StartsWith("Folders") && w.WorkerId == worker, "Zugänglicher Name und Scan");
        var added = Directory.CreateDirectory(Path.Join(other, "Projektteam")).FullName;
        await Until(() => w.Count.Text == "2 matches" && rows.Items.Cast<Row>().All(x => x.IsFolder), "Neuer Ordner");
        Directory.Delete(added);
        await Until(() => w.Count.Text == "1 match" && At(0).FullPath == folder, "Entfernter Ordner");
        Press(w.Clear);
        await Until(() => !w.Kinds.IsVisible && rows.Items.Count == 2 && w.Count.Text == "2 files", "Baum nach Leeren");
        w.Search.Text = "Projekt";
        await Until(() => w.KindLabel.Text == "All" && rows.Items.Count == 3, "Neue Suche");
        Select(SearchKind.Files);
        w.Search.Text = "   ";
        await Until(() => !w.Kinds.IsVisible && w.Count.Text == "2 files", "Nur Leerzeichen");
        w.Search.Text = "Projekt";
        await Until(() => w.KindLabel.Text == "All" && rows.Items.Count == 3, "Rücksetzen nach Leerzeichen");
        Select(SearchKind.Folders);
        w.Start(other);
        await Until(() => w.Current is { Scanning: false, Watching: true } && rows.Items.Count == 1 && !w.Kinds.IsVisible, "Zielwechsel");
        w.Search.Text = "Projekt";
        await Until(() => w.KindLabel.Text == "All" && w.Count.Text == "1 match" && At(0).FullPath == file, "Alle im neuen Ziel");
        await KindScreenshots(w, Select);
        w.Close();
        await w.Saving;
        Console.WriteLine("Trefferarten, Tastatur, Sortierung, Löschziel, Live-Aktualisierung, Sprache, Rückkehr und Zielwechsel geprüft.");
    }

    static async Task KindScreenshots(MainWindow w, Action<SearchKind> select)
    {
        const string output = "artifacts/screenshots/kinds";
        const string term = "Projekt";
        var project = new Folder("Projekt Nord", [], [new("Projektplan.pdf", 2048)], 2048, 1, 0);
        var root = new Folder(@"D:\Archiv", [project, new("Projekt Süd", [], [], 0, 0, 0)], [new("Projekt.zip", 4096)], 6144, 2, 0);
        async Task Capture(SearchKind kind, string name)
        {
            var view = Views.Build(root, [], w.Search.Text, Order.Name, false, default, kind: kind);
            w.ShowFrame(new(1, new(root, false, true), view, 0));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.Location.Text == root.Name && w.Current?.Root.Name == root.Name, "Nur Beispieldaten in der Vorschau");
            Snapshot(w.Body, name, w.Scale.ScaleX, output);
        }
        async Task Sample(SearchKind kind, string name, bool popup)
        {
            select(kind);
            await Until(() => w.Rows.ItemsSource != null && w.Current?.Root.Name != root.Name, "Aktuelle Suchansicht");
            await Capture(kind, name);
            if (!popup) return;
            Press(w.Kinds);
            var menu = w.Kinds.ContextMenu!;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(menu.IsOpen && menu.IsVisible && w.Kinds.ContextMenu == menu, "Menü bleibt geöffnet");
            Snapshot(menu, name + "-Menu", 1, output);
            menu.IsOpen = false;
        }
        w.Apply(new(Scheme.Light, 100, UiLanguage.German));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Sample(SearchKind.All, "Alle", true);
        await Sample(SearchKind.Files, "Dateien", false);
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        foreach (var language in new[] { UiLanguage.German, UiLanguage.English })
        {
            w.Apply(new(Scheme.Dark, 160, language));
            await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2, "Schmale Ansicht");
            w.Search.Text = term;
            await Sample(SearchKind.Folders, "Ordner-" + language, true);
            w.Search.Text = "Projektplanung für das gesamte kommende Kalenderjahr";
            w.Search.CaretIndex = w.Search.Text.Length;
            await Until(() => w.Rows.Items.Count == 0 && w.EmptyMessage.Text == TextExtension.T("NoMatches"), "Langer Begriff");
            Check(w.Search.ActualWidth > 100 && w.Rows.ActualHeight > 48 &&
                w.Kinds.TranslatePoint(new Point(w.Kinds.ActualWidth, 0), w.Body).X <= w.Body.ActualWidth, "Platz für Trefferart");
            await Capture(SearchKind.Folders, "Lang-" + language);
        }
    }

    static async Task LargestDuringScan(string temp, string path)
    {
        var w = Open(path, Path.Join(temp, "large-run.txt"));
        // Die Anzeige darf Zwischenstände überspringen, wenn der Zielordner schnell eingelesen ist.
        await Until(() => w.Largest.IsEnabled, "Erster Stand");
        bool partial = w.Current!.Scanning;
        Console.WriteLine($"Vor Abbruch: {w.Current.Root.FileCount} Dateien, Scan läuft: {partial}");
        int? worker = w.WorkerId;
        Press(w.Largest);
        Check(w.FileSummary.IsVisible && w.WorkerId == worker, "Dateien bei laufendem Scan");
        w.FileExtension.Text = "dll";
        w.Stop();
        await Until(() => w.Status.Text == TextExtension.T("Incomplete") && w.Rows.ItemsSource != null, "Dateisuche anhalten");
        Check(w.Rows.Items.Cast<Row>().All(x => x.FullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)), "Teilergebnisse");
        Press(w.FileBack);
        await Until(() => w.Summary.IsVisible && w.Rows.ItemsSource != null, "Zurück nach Stopp");
        w.Start(path);
        // Nach dem Abbruch darf der erneute, warme Scan auch schon fertig sein.
        await Until(() => w.Largest.IsEnabled, "Wiederanlauf");
        Console.WriteLine($"Erster sichtbarer Stand nach Neustart: {w.Current!.Root.FileCount} Dateien, Scan läuft: {w.Current.Scanning}");
        Press(w.Largest);
        w.FileExtension.Text = "dll";
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.Rows.Items.Count > 0, "Endstand", TimeSpan.FromMinutes(2));
        var actual = w.Rows.Items.Cast<Row>().ToArray();
        var expected = await Task.Run(() => new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000
            }).Where(x => x.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
              .Select(x => x.Length).OrderDescending().Take(1000).ToArray());
        Check(actual.All(x => x.FullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) &&
              actual.Select(x => x.Bytes).SequenceEqual(expected), "Dateiliste gegen unabhängige Größen");
        Press(w.FileBack);
        await Until(() => w.Summary.IsVisible && w.Rows.Items.Count > 0 && ((Row)w.Rows.Items[0]).IsFolder, "Zurück nach Abschluss");
        w.Close();
        Console.WriteLine($"Größte Dateien, Anhalten, Rückkehr und Neustart. {actual.Length} Größen unabhängig geprüft.");
    }

    static async Task LargestFiles(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Archiv")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var nested = Directory.CreateDirectory(Path.Join(scope, "Reise")).FullName;
        var sibling = Directory.CreateDirectory(Path.Join(root, "Fotos alt")).FullName;
        var empty = Directory.CreateDirectory(Path.Join(root, "Leer")).FullName;
        var large = Path.Join(nested, "Bild 01.JPG");
        const int mb = 1024 * 1024;
        void Create(string file, long size)
        {
            using var stream = File.Create(file);
            stream.SetLength(size);
        }
        await Task.Run(() =>
        {
            for (int i = 0; i < 1000; i++) Create(Path.Join(scope, $"Probe {i:D4}.txt"), i);
            Create(large, 2 * mb);
            Create(Path.Join(scope, "Bild 02.jpg"), mb);
            Create(Path.Join(scope, "Probe.jpg"), mb / 2);
            Create(Path.Join(sibling, "Bild 01.JPG"), 4 * mb);
        });
        var settings = Path.Join(temp, "Largest.txt");
        var launches = new System.Collections.Concurrent.ConcurrentQueue<ProcessStartInfo>();
        bool low = false;
        var w = new MainWindow(root, Prepared(settings), settings)
        {
            ShowActivated = false, Launch = launches.Enqueue, MemoryLimit = _ => Volatile.Read(ref low)
        };
        w.Show();
        var rows = w.Rows;
        Row At(int i) => (Row)rows.Items[i];
        void Branch(string path)
        {
            rows.SelectedItem = rows.Items.Cast<Row>().Single(row => row.FullPath == path);
            Check(w.PrepareRowMenu(), "Ordnermenü");
            Choose(rows.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, TextExtension.T("Largest"))));
        }

        // Der Änderungsbeobachter läuft schon, wenn nur die drei Ordnernamen vorliegen.
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.Largest.IsEnabled &&
            rows.Items.Count == 3 && w.Current.Root.FileCount == 1004, "Vollständiger Dateibaum");
        var worker = w.WorkerId;
        Press(w.ByName);
        await Until(() => At(0).FullPath == scope && At(0).HasChildren, "Baum nach Namen");
        w.Toggle(At(0));
        await Until(() => rows.Items.Count == 104 && At(1).Page != null, "Blättern");
        rows.SelectedIndex = 1;
        Check(KeyDown(rows, Key.Right), "Seite per Tastatur wechseln");
        await Until(() => At(1).Page?.Offset == 100, "Zweite Seite");
        rows.SelectedIndex = 50;
        var selected = At(50).FullPath;
        rows.ScrollIntoView(rows.SelectedItem);
        var scroll = Child<ScrollViewer>(rows, "")!;
        await Until(() => scroll.VerticalOffset > 0, "Scrollposition");
        double offset = scroll.VerticalOffset;
        Press(w.Largest);
        await Until(() => rows.Items.Count == 1000 && w.Count.Text == "1.000 von 1.004 Treffern", "Gesamtes Ziel");
        Check(At(0).Bytes == 4 * mb && w.FileScope.Text == root && w.FileExtension.IsFocused, "Ziel, Größe, Fokus");
        Check(w.FileExtension.MoveFocus(new(FocusNavigationDirection.Next)) && w.FileMinimum.IsFocused, "Filter per Tab");
        Check(KeyDown(w.FileMinimum, Key.Escape), "Zurück per Esc");
        await Until(() => rows.Items.Count == 104 && At(1).Page?.Offset == 100, "Zurück auf die zweite Seite");
        Check(At(0).Expanded && At(0).FullPath == scope && (rows.SelectedItem as Row)?.FullPath == selected &&
            Math.Abs(scroll.VerticalOffset - offset) < 2, $"Auswahl und Position {offset} / {scroll.VerticalOffset}");

        w.Search.Text = "Fotos";
        await Until(() => rows.Items.Count == 2, "Ordnersuche");
        Branch(scope);
        await Until(() => rows.Items.Count == 1000 && w.Count.Text == "1.000 von 1.003 Treffern", "Zweig");
        Check(w.Search.Text == "" && w.FileScope.Text == scope && At(0).FullPath == large &&
            rows.Items.Cast<Row>().All(r => !r.IsFolder && r.FullPath.StartsWith(scope + Path.DirectorySeparatorChar)), "Nur Dateien im Zweig");
        var first = rows.ItemContainerGenerator.ContainerFromIndex(0);
        Check(Child<TextBlock>(first, "ParentName")!.Text == nested, "Fundort");
        Press(Child<Button>(first, "ShowFile")!);
        Check(rows.SelectedIndex == 0 && KeyDown(rows, Key.Enter), "Explorer per Tastatur");
        await Until(() => launches.Count == 2, "Explorer-Aufrufe");
        Check(launches.All(p => p.FileName.EndsWith("explorer.exe") && !p.UseShellExecute &&
            p.Arguments == $"/select,\"{large}\""), "Explorer-Ziel");
        w.FileExtension.Text = "jPg";
        await Until(() => rows.Items.Count == 3, "Endung ohne Punkt");
        w.FileMinimum.Text = "0,5";
        await Until(() => rows.Items.Count == 3 && At(2).Bytes == mb / 2, "Dezimalgrenze");
        w.FileExtension.Text = "*.jpg";
        w.Search.Text = "Bild";
        w.FileMinimum.Text = "1";
        await Until(() => rows.Items.Count == 2 && At(1).Bytes == mb, "Kombinierte Filter");
        foreach (var size in new[] { "-1", "abc", "8796093022208" })
        {
            w.FileMinimum.Text = size;
            Check(w.EmptyMessage.Text == TextExtension.T("InvalidSize") && rows.Items.Count == 0, "Ungültige Mindestgröße");
        }
        w.FileMinimum.Text = "1.5";
        w.FileExtension.Text = "a/b";
        Check(w.EmptyMessage.Text == TextExtension.T("InvalidExtension"), "Ungültige Endung");
        w.FileExtension.Text = ".JPG";
        await Until(() => w.Count.Text == "1 Treffer" && At(0).FullPath == large, "Dezimalpunkt");
        w.Apply(new(Scheme.Dark, 110, UiLanguage.English));
        Check(w.Count.Text == "1 match" && AutomationProperties.GetName(w.Search) == "Search by file name", "Sprachwechsel");
        rows.SelectedIndex = 0;
        w.BeginRecycle(At(0), true);
        await Until(() => w.ConfirmRecycle.IsEnabled, "Löschvorschau");
        Press(w.CancelRecycle);
        Check(File.Exists(large), "Abbruch");
        var added = Path.Join(scope, "Bild 03.jpg");
        Create(added, 3 * mb);
        await Until(() => rows.Items.Count == 2 && At(0).FullPath == added && (rows.SelectedItem as Row)?.FullPath == large, "Neue größte Datei");
        w.BeginRecycle(At(1), true);
        await Until(() => w.ConfirmRecycle.IsEnabled, "Löschen");
        Press(w.ConfirmRecycle);
        await Until(() => !w.RecyclePanel.IsVisible && !File.Exists(large) && rows.Items.Count == 1 && At(0).FullPath == added, "Live nach Löschung");
        File.Move(added, Path.Join(sibling, "Bild 03.jpg"));
        await Until(() => w.EmptyMessage.Text == "No matches" && rows.Items.Count == 0, "Verschoben");
        Press(w.FileBack);
        await Until(() => rows.Items.Count == 2 && (rows.SelectedItem as Row)?.FullPath == scope, "Zurück zur Suche");
        Check(w.Search.Text == "Fotos" && w.WorkerId == worker, "Gleicher Scan");
        w.Search.Clear();
        await Until(() => rows.Items.Count == 104 && At(1).Page?.Offset == 100, "Ordnerbaum erhalten");
        Branch(empty);
        await Until(() => w.EmptyMessage.Text == "No files found", "Leerer Zweig");
        w.FileExtension.Text = "jpg";
        w.Start(sibling);
        await Until(() => w.Current is { Scanning: false, Watching: true } && rows.Items.Count == 2 && w.Summary.IsVisible, "Zielwechsel");
        Press(w.Largest);
        await Until(() => w.FileScope.Text == sibling && rows.Items.Count == 2, "Neues Ziel");
        Check(w.FileMinimum.Text == "" && w.FileExtension.Text == "" && w.Search.Text == "", "Filter zurückgesetzt");
        w.Stop();
        await Until(() => w.Status.Text == TextExtension.T("Incomplete") && rows.Items.Count == 2, "Anhalten");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze");
        Check(rows.Items.Count == 0 && !w.FileSummary.IsVisible && !w.Largest.IsEnabled && !w.Search.IsEnabled, "Kein veralteter Dateimodus");
        Volatile.Write(ref low, false);
        w.Start(empty);
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.Largest.IsEnabled, "Wiederanlauf");
        await LargestScreenshots(w);
        w.Close();
        Console.WriteLine("Größte Dateien, Explorer-Aufruf, Filter, Löschung, Rückkehr, Zielwechsel und Speichergrenze geprüft.");
    }

    static async Task LargestScreenshots(MainWindow w)
    {
        const long mb = 1024 * 1024;
        var media = new Folder("Medien", [], [new("Stadtrundgang.mp4", 2760 * mb), new("Ausstellung.mp4", 480 * mb)], 3240 * mb, 2, 0);
        var root = new Folder(@"D:\Archiv", [media], [new("Sommerfest.zip", 1190 * mb), new("Aufnahmen.zip", 704 * mb),
            new("Katalog.pdf", 196 * mb), new("Planung.xlsx", 5 * mb)], 5335 * mb, 6, 0);
        void Sample(FileFilter? filter = null) => w.ShowFrame(new(1, new(root, false, true),
            Views.Build(root, [], "", filter == null ? Order.Name : Order.Size, filter != null, default, filter: filter), 0));
        async Task Resize(double width, double height, Preferences preferences)
        {
            w.Width = width;
            w.Height = height;
            w.Apply(preferences);
            await Until(() => Math.Abs(w.ActualWidth - width) < 2 && Math.Abs(w.ActualHeight - height) < 2, "Fenstergröße");
        }
        void Capture(string name) => Snapshot(w.Body, name, w.Scale.ScaleX, "artifacts/screenshots/largest");
        Sample();
        await Resize(w.MinWidth, w.MinHeight, new(Scheme.Dark, 160, UiLanguage.English));
        Capture("Tree");
        await Resize(1080, 650, new(Scheme.Light, 100, UiLanguage.German));
        Capture("Baum");
        Press(w.Largest);
        await Until(() => w.EmptyMessage.Text == "Keine Dateien gefunden", "Leere Vorschau");
        Sample(new(root.Name));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture("Dateien");
        foreach (var language in new[] { UiLanguage.German, UiLanguage.English, UiLanguage.Italian, UiLanguage.Dutch, UiLanguage.Polish, UiLanguage.Ukrainian, UiLanguage.Turkish, UiLanguage.Russian, UiLanguage.Swedish, UiLanguage.Czech, UiLanguage.Romanian, UiLanguage.Greek, UiLanguage.Indonesian, UiLanguage.Malay, UiLanguage.Vietnamese, UiLanguage.Thai, UiLanguage.Japanese, UiLanguage.Korean, UiLanguage.SimpChinese, UiLanguage.TradChinese, UiLanguage.Arabic, UiLanguage.Hebrew })
        {
            await Resize(w.MinWidth, w.MinHeight, new(Scheme.Dark, 160, language));
            Check(w.FileMinimum.TranslatePoint(new Point(w.FileMinimum.ActualWidth, 0), w.Body).X + 26 < w.Body.ActualWidth &&
                w.Rows.ActualHeight >= 54 && w.FileBack.IsVisible && w.Search.IsVisible, "Filter und Treffer bei 160 %");
            Capture("Schmal-" + language);
        }
        await Resize(1080, 650, new(Scheme.Dark, 100, UiLanguage.English));
        w.FileExtension.Text = ".tif";
        w.FileMinimum.Text = "500";
        w.FileBack.Focus();
        await Until(() => w.EmptyMessage.Text == "No matches", "Leere Vorschau");
        Capture("Empty");
        w.FileExtension.Text = ".zip";
        await Until(() => w.EmptyMessage.Text == "No matches", "Filtervorschau");
        Sample(new(root.Name, ".zip", 500 * mb));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture("Filter");
        w.FileMinimum.Text = "-1";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture("Invalid");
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
