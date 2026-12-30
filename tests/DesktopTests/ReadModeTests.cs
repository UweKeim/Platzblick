using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task ReadModeTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Lesemodus")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Pläne")).FullName;
        var nested = Path.Join(folder, "Karte.png");
        var file = Path.Join(root, "Skizze.pdf");
        var other = Path.Join(root, "Notiz.txt");
        File.WriteAllBytes(nested, [1, 2, 3]);
        File.WriteAllBytes(file, [4, 5]);
        File.WriteAllBytes(other, [6]);
        var profile = Path.Join(temp, "Lesemodus.txt");
        var explorer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<MainWindow> StartWindow(bool elevated)
        {
            var window = new MainWindow(root, Prepared(profile), profile)
            {
                Elevated = elevated, ShowActivated = false, Launch = info => explorer.TrySetResult(info.Arguments)
            };
            window.Show();
            await Until(() => window.Current is { Scanning: false, Watching: true, Root.FileCount: 3, Root.Bytes: 6 } &&
                window.Compare.IsEnabled && window.ReadMode.IsEnabled, "Fenster für Lesemodus");
            return window;
        }

        var w = await StartWindow(true);
        var second = await StartWindow(false);
        var rows = w.Rows;
        IEnumerable<Row> Rows() => rows.Items.Cast<Row>();
        MenuItem Command(string key) => rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, TextExtension.T(key)));
        void Select(string path, bool locked)
        {
            rows.SelectedItem = Rows().Single(r => r.FullPath == path);
            Check(w.PrepareRowMenu() && Command("Go").IsEnabled && Command("Copy").IsEnabled &&
                Command("RecycleMenu").IsEnabled == !locked && Command("PermanentMenu").IsEnabled == !locked,
                "Menü für " + Path.GetFileName(path));
        }
        void Blocked(string path)
        {
            Select(path, true);
            foreach (bool permanent in new[] { false, true })
            {
                w.Status.Text = "";
                if (permanent) ShiftDelete(w);
                else Check(KeyDown(rows, Key.Delete), "Entf");
                Check(w.Status.Text == TextExtension.T("ReadModeBlocked") && !w.RecyclePanel.IsVisible &&
                    !w.ConfirmRecycle.IsEnabled && (rows.SelectedItem as Row)?.FullPath == path, "Löschsperre " + path);
            }
        }
        async Task ToggleReadMode(bool enabled)
        {
            Choose(MenuCommand(w, "Settings"));
            var box = w.ReadMode;
            await Until(() => box.IsVisible, "Einstellungen eingeblendet");
            Check(box.IsEnabled && box.IsTabStop && box.Focusable && box.IsChecked == !enabled,
                "Lesemodus in den Einstellungen");
            box.BringIntoView();
            box.Focus();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            foreach (var key in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, Key.Space)
                    { RoutedEvent = key });
            Check(box.IsChecked == enabled && w.Title.EndsWith(" · Lesemodus") == enabled &&
                await w.Saving && Preferences.Read(profile).ReadOnly == enabled, "Leertaste, Titel und gespeicherter Lesemodus");
            Press(w.Back);
        }

        Check(w.Title == $"Platzblick {MainWindow.CurrentVersion} · Administrator" && w.ReadMode.IsChecked == false,
            "Lesemodus ab Werk aus");
        Select(file, false);
        var recycle = Command("RecycleMenu");
        var oldPermanent = Command("PermanentMenu");
        var menu = rows.ContextMenu!;
        menu.PlacementTarget = rows;
        menu.IsOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(menu.IsOpen, "Menü vor dem Sperren geöffnet");
        w.Apply(new(ReadOnly: true));
        Check(!menu.IsOpen, "Offenes Menü beim Sperren geschlossen");
        foreach (var old in new[] { recycle, oldPermanent })
        {
            Choose(old);
            Check(!w.RecyclePanel.IsVisible && !w.ConfirmRecycle.IsEnabled, "Alter Menüeintrag gesperrt");
        }
        w.Apply(new());
        Select(folder, false);
        Choose(Command("PermanentMenu"));
        w.Apply(new(ReadOnly: true));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!w.RecyclePanel.IsVisible && !w.ConfirmRecycle.IsEnabled && File.Exists(nested),
            "Laufende Ordnerprüfung beim Einschalten verworfen");
        foreach (var key in new[] { "RecycleMenu", "PermanentMenu" })
        {
            w.Apply(new());
            Select(file, false);
            Choose(Command(key));
            await Until(() => w.ConfirmRecycle.IsEnabled && w.RecyclePath.Text == file, "Vorbereitete Aktion " + key);
            w.Apply(new(ReadOnly: true));
            Check(!w.RecyclePanel.IsVisible && !w.ConfirmRecycle.IsEnabled, "Bestätigung beim Sperren verworfen");
            Press(w.ConfirmRecycle);
            Check(File.Exists(file) && !w.RecyclePanel.IsVisible, "Alte Bestätigung wirkungslos");
        }
        w.Apply(new());
        await ToggleReadMode(true);
        Check(w.Title.Contains("Administrator") && second.ReadMode.IsChecked == false &&
            second.Title == $"Platzblick {MainWindow.CurrentVersion}", "Bereits geöffnetes Fenster bleibt unabhängig");
        second.Rows.SelectedItem = second.Rows.Items.Cast<Row>().Single(r => r.FullPath == file);
        Check(KeyDown(second.Rows, Key.Delete), "Entf im zweiten Fenster");
        await Until(() => second.ConfirmRecycle.IsEnabled, "Löschen im zweiten Fenster weiterhin möglich");
        Press(second.CancelRecycle);
        second.Close();

        Blocked(file);
        Choose(Command("Go"));
        Check(await explorer.Task.WaitAsync(Limit) == $"/select,\"{file}\"", "Explorer für die gewählte Datei");
        Blocked(folder);
        Check(Command("RefreshFolder").IsEnabled && Command("Compare").IsEnabled, "Ordneraktionen verfügbar");
        Choose(Command("RefreshFolder"));
        await Until(() => w.Current?.Refresh?.Status == RefreshStatus.Complete && w.Compare.IsEnabled, "Ordner aktualisieren");
        Press(w.Compare);
        await Until(() => w.Comparison.IsVisible && w.CompareRows.Items.Count == 2, "Vergleich im Lesemodus");
        Press(w.CompareBack);
        await Until(() => rows.IsVisible && rows.Items.Count == 3, "Baum nach Vergleich");
        Choose(MenuCommand(w, "Settings"));
        Check(w.ReadMode.IsChecked == true, "Lesemodus beim erneuten Öffnen");
        Press(w.Group1M);
        Press(w.Back);
        await Until(() => Rows().Any(r => r.IsGroup), "Gruppierung im Lesemodus");
        rows.SelectedItem = Rows().Single(r => r.IsGroup);
        Check(!w.PrepareRowMenu() && KeyDown(rows, Key.Delete), "Gruppe ohne Dateimenü");
        ShiftDelete(w);
        Check(!w.RecyclePanel.IsVisible && KeyDown(rows, Key.Right), "Gruppe öffnen");
        await Until(() => Rows().Any(r => r.FullPath == file && r.Depth == 1), "Datei in der Gruppe");
        Blocked(file);
        w.Search.Text = "Skizze";
        await Until(() => rows.Items.Count == 1 && Rows().Single().FullPath == file, "Suchtreffer");
        Blocked(file);
        Press(w.Clear);
        await Until(() => Rows().Any(r => r.IsGroup), "Baum nach Suche");
        Press(w.Largest);
        await Until(() => w.FileSummary.IsVisible && rows.Items.Count == 3, "Größte Dateien");
        Blocked(nested);
        Press(w.FileBack);
        await Until(() => Rows().Any(r => r.IsGroup), "Baum nach größten Dateien");
        Press(w.Types);
        await Until(() => w.TypeRows.IsVisible && w.TypeRows.Items.Count == 3, "Dateitypen");
        w.TypeRows.SelectedItem = w.TypeRows.Items.Cast<TypeRow>().Single(r => r.Extension == ".pdf");
        Press(w.TypeOpen);
        await Until(() => w.FileSummary.IsVisible && rows.Items.Count == 1, "Typ-Treffer");
        Blocked(file);

        var fresh = await StartWindow(false);
        Check(fresh.ReadMode.IsChecked == true && fresh.Title.EndsWith(" · Lesemodus"), "Neues Fenster übernimmt die Sperre");
        await ToggleReadMode(false);
        Select(file, false);
        ShiftDelete(w);
        await Until(() => w.ConfirmRecycle.IsEnabled && w.RecyclePath.Text == file, "Entsperrter Typ-Treffer");
        Check(KeyDown(w, Key.Escape) && !w.RecyclePanel.IsVisible, "Löschung abgebrochen");
        fresh.Rows.SelectedItem = fresh.Rows.Items.Cast<Row>().Single(r => r.FullPath == folder);
        ShiftDelete(fresh);
        Check(fresh.Status.Text == TextExtension.T("ReadModeBlocked") && !fresh.RecyclePanel.IsVisible,
            "Neues Fenster bleibt nach Entsperren des ersten geschützt");
        fresh.Close();
        await ToggleReadMode(true);
        w.Close();
        var restarted = await StartWindow(true);
        Check(restarted.ReadMode.IsChecked == true && restarted.Title.EndsWith(" · Lesemodus") &&
            File.ReadAllBytes(nested).SequenceEqual(new byte[] { 1, 2, 3 }) &&
            File.ReadAllBytes(file).SequenceEqual(new byte[] { 4, 5 }) && File.ReadAllBytes(other).Single() == 6,
            "Lesemodus und vollständiger Bestand nach Neustart");
        await ReadModeScreenshots(restarted);
        restarted.Close();
        Console.WriteLine("Lesemodus, Menü, Tastatur, Bestätigungen, Ansichten, Fenster und Neustart geprüft.");
    }

    static async Task ReadModeScreenshots(MainWindow w)
    {
        const string output = "artifacts/screenshots/readonly";
        const long mb = 1 << 20;
        foreach (var (language, theme, zoom, name) in new[] {
            (UiLanguage.German, Scheme.Dark, 100, "Deutsch"),
            (UiLanguage.English, Scheme.Light, 100, "English"),
            (UiLanguage.Italian, Scheme.Light, 100, "Italiano"),
            (UiLanguage.Polish, Scheme.Light, 100, "Polski"),
            (UiLanguage.Ukrainian, Scheme.Light, 100, "Ukrainian"),
            (UiLanguage.Turkish, Scheme.Light, 100, "Turkish"),
            (UiLanguage.Russian, Scheme.Light, 100, "Russian"),
            (UiLanguage.Dutch, Scheme.Light, 100, "Nederlands"),
            (UiLanguage.German, Scheme.Dark, 160, "Schmal") })
        {
            bool de = language == UiLanguage.German;
            var (label, explorer) = language switch
            {
                UiLanguage.German => ("Lesemodus", "Explorer"),
                UiLanguage.Italian => ("Modalità di sola lettura", "Esplora file"),
                UiLanguage.Polish => ("Tryb tylko do odczytu", "Eksplorator"),
                UiLanguage.Ukrainian => ("Режим лише для читання", "Провідник"),
                UiLanguage.Turkish => ("Salt okunur mod", "Dosya Gezgini"),
                UiLanguage.Russian => ("Режим «Только чтение»", "Проводник"),
                UiLanguage.Dutch => ("Alleen-lezen", "Verkenner"),
                _ => ("Read-only mode", "Explorer")
            };
            w.Width = zoom == 100 ? 1050 : w.MinWidth;
            w.Height = zoom == 100 ? 700 : w.MinHeight;
            w.Apply(new(theme, zoom, language, ReadOnly: true));
            await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2 && Math.Abs(w.ActualHeight - w.Height) < 2 &&
                !w.Rows.Items.Cast<Row>().Any(r => r.IsGroup), "Fenstergröße für Lesemodus");
            Choose(MenuCommand(w, "Settings"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var box = w.ReadMode;
            var hint = w.ReadModeHint;
            var page = w.PageScroll;
            page.ScrollToVerticalOffset(page.VerticalOffset + box.TranslatePoint(new Point(), page).Y - (zoom == 100 ? page.ViewportHeight / 4 : 14));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(box.IsChecked == true && w.Title.EndsWith(" · " + label) && AutomationProperties.GetName(box) == label &&
                box.Content is TextBlock text && text.Text == label && hint.Text.Contains(explorer) &&
                hint.Text == AutomationProperties.GetHelpText(box), "Beschriftung und Erklärung " + name);
            Check(!w.Browser.IsVisible && w.Settings.IsVisible && box.IsVisible && hint.IsVisible &&
                page.ScrollableWidth == 0 && box.TranslatePoint(new Point(), page).Y >= 0 &&
                hint.TranslatePoint(new Point(0, hint.ActualHeight), page).Y <= page.ActualHeight, "Lesemodus sichtbar " + name);
            Snapshot(w.Body, name, zoom / 100.0, output);
            Press(w.Back);
            if (zoom != 100) continue;

            DiskFile[] files = [new("Trailer.mp4", 940 * mb), new("Poster.tif", 450 * mb),
                new(de ? "Katalog.pdf" : "Catalog.pdf", 215 * mb), new("Logo.png", 36 * mb)];
            var demo = new Folder(de ? @"D:\Ausstellung" : @"D:\Exhibition", [], files, files.Sum(f => f.Bytes), files.Length, 0);
            w.ShowFrame(new(1, new(demo, false, true), Views.Build(demo, [], "", Order.Size, true, default), 0));
            w.Rows.SelectedIndex = 0;
            Check(w.PrepareRowMenu() && KeyDown(w.Rows, Key.Delete) && w.Status.Text == TextExtension.T("ReadModeBlocked"),
                "Löschhinweis " + name);
            var menu = w.Rows.ContextMenu!;
            menu.PlacementTarget = w.Rows;
            menu.Placement = PlacementMode.Relative;
            menu.HorizontalOffset = 220;
            menu.VerticalOffset = 28;
            menu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(menu.IsVisible && w.Location.Text == demo.Name && w.Rows.Items.Count == files.Length &&
                w.Rows.Items.Cast<Row>().All(r => r.FullPath.StartsWith(demo.Name, StringComparison.Ordinal)) &&
                menu.Items.OfType<MenuItem>().Count(i => !i.IsEnabled && Equals(i.ToolTip, w.Status.Text)) == 2,
                "Nur Beispieldaten und beide Sperrhinweise");
            SnapshotPopup(w, menu, name + "-Menu", output);
            menu.IsOpen = false;
        }
    }
}
