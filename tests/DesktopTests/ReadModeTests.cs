using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;
using ShapePath = System.Windows.Shapes.Path;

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

    static async Task SystemFileTests(string temp)
    {
        const long mb = 1 << 20;
        const string output = "artifacts/screenshots/system-files";
        const string protectionKey = "ErrorSystemProtected";
        var mounted = Directory.GetLogicalDrives();
        var drive = Enumerable.Range('D', 'Z' - 'D' + 1).Reverse().Select(letter => $@"{(char)letter}:\")
            .First(candidate => !mounted.Contains(candidate, StringComparer.OrdinalIgnoreCase));
        var protectedFiles = new[]
        {
            (File: new DiskFile("pagefile.sys", 8192 * mb), Key: "SystemPageFile"),
            (File: new DiskFile("hiberfil.sys", 4608 * mb), Key: "SystemHibernate"),
            (File: new DiskFile("swapfile.sys", 256 * mb), Key: "SystemSwapFile"),
            (File: new DiskFile("bootmgr", 4 * mb), Key: "SystemBoot"),
            (File: new DiskFile("ntldr", 3 * mb), Key: "SystemBoot"),
            (File: new DiskFile("ntdetect.com", 2 * mb), Key: "SystemBoot"),
            (File: new DiskFile("boot.ini", 1 * mb), Key: "SystemBoot")
        };
        var video = new DiskFile("Projektvideo.mp4", 190 * mb);
        var copy = new DiskFile("pagefile.sys", 32 * mb);
        var backup = new Folder("Sicherung", [], [copy], copy.Bytes, 1, 0);
        var files = protectedFiles.Select(entry => entry.File).Append(video).ToArray();
        var boot = new Folder("Boot", [], [new DiskFile("BCD", mb)], mb, 1, 0);
        var config = new Folder("config", [], [new DiskFile("SOFTWARE", 12 * mb)], 12 * mb, 1, 0);
        DiskFile[] startup = [new("winload.exe", mb), new("winload.efi", mb),
            new("winresume.exe", mb), new("winresume.efi", mb), new("ntoskrnl.exe", mb)];
        var system = new Folder("System32", [config], startup, config.Bytes + startup.Sum(f => f.Bytes), 1 + startup.Length, 0);
        var windows = new Folder("Windows", [system], [], system.Bytes, system.FileCount, 0);
        var demo = new Folder(drive, [backup, boot, windows], files, files.Sum(file => file.Bytes) + backup.Bytes + mb + windows.Bytes, files.Length + 2 + windows.FileCount, 0);
        var empty = Directory.CreateDirectory(Path.Join(temp, nameof(SystemFileTests))).FullName;
        var profile = Path.Join(temp, nameof(SystemFileTests) + ".txt");
        var launches = 0;
        var light = new Preferences(Scheme.Light, 100, UiLanguage.German);

        foreach (bool elevated in new[] { false, true })
        {
            var w = new MainWindow(empty, Prepared(profile), profile)
            {
                Elevated = elevated, ShowActivated = false, Launch = _ => Interlocked.Increment(ref launches)
            };
            w.Show();
            await Until(() => w.Current is { Scanning: false, Watching: true } && w.Largest.IsEnabled, "Leerer Testordner");
            var rows = w.Rows;
            var lockIcon = (Geometry)rows.Resources["LockIcon"];
            w.Apply(light);
            Check(w.Title.Contains("Administrator", StringComparison.Ordinal) == elevated, "Simulierte Administratorrechte");

            void Show(bool scanning = false, bool watching = true, FileFilter? filter = null)
            {
                var view = Views.Build(demo, [], w.Search.Text, Order.Size, true, default, filter: filter);
                w.ShowFrame(new(1, new(demo, scanning, watching), view, 0));
                Check(w.Current?.Root == demo && rows.Items.Count == view.Rows.Length && w.Bytes.Text == Display.Size(demo.Bytes),
                    "Unveränderte Zeilen und Größen");
                if (w.Search.Text == "" && filter == null)
                    Check(w.Count.Text == Display.Files(demo.FileCount), "Systemdateien in der Gesamtzahl");
                else
                    Check(w.Count.Text == TextExtension.T("Matches", view.Matches), "Systemdateien in der Trefferzahl");
            }

            (Row Row, ShapePath? Icon, ListBoxItem Container) Select(string path, bool locked, string? hint = null)
            {
                var row = rows.Items.Cast<Row>().Single(item => item.FullPath == path);
                rows.SelectedItem = row;
                rows.ScrollIntoView(row);
                w.UpdateLayout();
                var container = rows.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
                var icon = Child<ShapePath>(container, "FileIcon");
                Check(container != null && w.PrepareRowMenu(), "Zeile und Menü für " + path);
                Check(Child<TextBlock>(container, "RowSize")?.Text == Display.Size(row.Bytes), "Größe der Zeile für " + path);
                var commands = rows.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                MenuItem Command(string key) => commands.Single(item => Equals(item.Header, TextExtension.T(key)));
                Check(Command("Go").IsEnabled && Command("Copy").IsEnabled, "Explorer und Kopieren verfügbar");
                foreach (var item in new[] { Command("RecycleMenu"), Command("PermanentMenu") })
                    Check(item.IsEnabled == !locked && (!locked ||
                        Equals(item.ToolTip, hint) && ToolTipService.GetShowOnDisabled(item)), "Löschmenü für " + path);
                return (row, icon, container!);
            }

            var sid = new Folder("S-1-5-18", [], [new DiskFile("data", mb)], mb, 1, 0);
            var bin = new Folder("$RECYCLE.Bin", [sid], [], mb, 1, 0);
            var similar = new Folder("$Recycle.Bin.old", [bin], [], mb, 1, 0);
            var volume = new Folder(drive, [bin, similar], [], 2 * mb, 2, 0);
            string binPath = drive + bin.Name;
            string userBin = Path.Join(binPath, sid.Name);
            string other = drive + similar.Name;
            var binView = Views.Build(volume, [binPath, userBin, other], "", Order.Size, true, default);
            w.ShowFrame(new(1, new(volume, false, true), binView, 0));
            foreach (var path in new[] { binPath, userBin, Path.Join(userBin, "data") })
            {
                var reason = TextExtension.T("ErrorProtected");
                Select(path, true, reason);
                foreach (bool permanent in new[] { false, true })
                {
                    w.Status.Text = "";
                    if (permanent) ShiftDelete(w);
                    else Check(KeyDown(rows, Key.Delete), "Entf im Papierkorb");
                    Check(!w.RecyclePanel.IsVisible && w.Status.Text == reason, "Papierkorb geschützt");
                }
            }
            Select(other, false);
            Select(Path.Join(other, bin.Name), false);

            void Protected(string name, string key, bool keyboard = true)
            {
                var path = Path.Join(drive, name);
                var hint = TextExtension.T(protectionKey) + " " + TextExtension.T(key);
                var (row, icon, container) = Select(path, true, hint);
                var description = path + "\n" + hint;
                Check(icon is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Data: not null } &&
                    icon.Data.ToString() == lockIcon.ToString(), "Schloss für " + path);
                // Keine Abfrage auf dem simulierten Laufwerk auslösen.
                var card = w.EntryCard(row, out var times);
                w.ShowTimes(times, null);
                var labels = ((StackPanel)card.Child).Children.OfType<TextBlock>().Select(t => t.Text);
                Check(Child<FrameworkElement>(container, "EntryHost")?.ToolTip is ToolTip &&
                    labels.Contains(path) && labels.Contains(hint) && AutomationProperties.GetName(container) == description,
                    "Pfad und zugängliche Erklärung für " + path);

                void Attempt(Action action)
                {
                    w.Status.Text = "";
                    action();
                    Check(w.Status.Text == hint && !w.RecyclePanel.IsVisible && !w.ConfirmRecycle.IsEnabled &&
                        ReferenceEquals(rows.SelectedItem, row), "Sperrmeldung ohne Löschdialog für " + path);
                }

                if (keyboard)
                {
                    Attempt(() => Check(KeyDown(rows, Key.Delete), "Entf für " + path));
                    Attempt(() => ShiftDelete(w));
                }
                Attempt(() => w.BeginRecycle(row));
                Attempt(() => w.BeginRecycle(row, true));
            }

            void Exercise(string regular, FileFilter? filter = null)
            {
                foreach (var (scanning, watching) in new[] { (true, false), (true, true), (false, true) })
                foreach (bool readOnly in new[] { false, true })
                {
                    w.Apply(light with { ReadOnly = readOnly });
                    Show(scanning, watching, filter);
                    var regularHint = readOnly ? TextExtension.T("ReadModeBlocked") : null;
                    var (_, icon, _) = Select(regular, readOnly, regularHint);
                    Check((icon?.IsVisible == true) == (filter == null) &&
                        (icon?.IsVisible != true || icon.Data?.ToString() != lockIcon.ToString()), "Normales Dateisymbol in " + rows.Tag);
                    foreach (var (file, key) in protectedFiles)
                        if (file.Name.Contains(w.Search.Text, StringComparison.OrdinalIgnoreCase))
                            Protected(file.Name, key);
                    Select(regular, readOnly, regularHint);
                    Protected(protectedFiles[0].File.Name, protectedFiles[0].Key);
                }
            }

            Exercise(Path.Join(drive, video.Name));
            KeyDown(rows, Key.Escape);
            Check(!w.RecyclePanel.IsVisible, "Escape nach der Schutzmeldung");
            foreach (var file in startup)
            {
                w.Search.Text = file.Name;
                await Until(() => Equals(rows.Tag, "Search") && rows.Items.Count == 0, "Startdatei suchen");
                Show();
                Protected(Path.Join(@"Windows\System32", file.Name), "SystemBoot");
                Check(KeyDown(rows, Key.Escape), "Suche nach Startdatei schließen");
                await Until(() => Equals(rows.Tag, "") && rows.Items.Count == 0, "Zurück nach Startdatei");
            }
            w.Search.Text = "SOFTWARE";
            await Until(() => Equals(rows.Tag, "Search") && rows.Items.Count == 0, "Registrierungsdatei suchen");
            Show();
            Protected(@"Windows\System32\config\SOFTWARE", "SystemRegistry");
            Check(KeyDown(rows, Key.Escape), "Registrierungssuche schließen");
            await Until(() => Equals(rows.Tag, "") && rows.Items.Count == 0, "Registrierungssuche geschlossen");
            w.Search.Text = "BCD";
            await Until(() => Equals(rows.Tag, "Search") && rows.Items.Count == 0, "Startkonfiguration suchen");
            Show();
            Protected(@"Boot\BCD", "SystemBoot");
            Check(KeyDown(rows, Key.Escape), "Suche schließen");
            await Until(() => Equals(rows.Tag, "") && rows.Items.Count == 0, "Suche geschlossen");
            w.Search.Text = "BOOT";
            await Until(() => Equals(rows.Tag, "Search") && rows.Items.Count == 0, "Startdateien suchen");
            Show();
            Protected("bootmgr", "SystemBoot");
            Protected("boot.ini", "SystemBoot");
            Check(KeyDown(rows, Key.Escape) && w.Search.Text == "", "Startdateisuche schließen");
            await Until(() => Equals(rows.Tag, "") && rows.Items.Count == 0, "Zurück nach Startdateisuche");
            w.Search.Text = ".sys";
            await Until(() => Equals(rows.Tag, "Search") && rows.Items.Count == 0, "Suchansicht bereit");
            Exercise(Path.Join(drive, backup.Name, copy.Name));
            Check(KeyDown(rows, Key.Escape) && w.Search.Text == "", "Escape aus der Suche");
            await Until(() => Equals(rows.Tag, "") && rows.Items.Count == 0, "Zurück aus der Suche");
            Show();
            Press(w.Largest);
            await Until(() => Equals(rows.Tag, "Largest") && rows.Items.Count == 0, "Dateiansicht bereit");
            Exercise(Path.Join(drive, backup.Name, copy.Name), new(drive));
            Check(KeyDown(rows, Key.Escape) && !w.FileSummary.IsVisible, "Escape aus den größten Dateien");
            await Until(() => Equals(rows.Tag, "") && rows.Items.Count == 0, "Zurück zum Baum");

            if (!elevated)
            {
                Show();
                foreach (var language in LanguageCatalog.Current.Options)
                {
                    w.Apply(light with { Language = language.Profile });
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Check(Display.Language == language && w.TryFindResource("Text." + protectionKey) is string { Length: > 0 },
                        "Lokalisierte Sperre für " + language.Code);
                    Check(Display.Error(new IOException("Dieser Ordner enthält eine geschützte Datei der Windows-Registrierung.")) ==
                        TextExtension.T("ErrorRegistryFolder"), "Ordnerschutz für " + language.Code);
                    foreach (var (file, key) in protectedFiles)
                    {
                        Check(w.TryFindResource("Text." + key) is string { Length: > 0 }, "Lokalisierte Funktion für " + language.Code);
                        Protected(file.Name, key, keyboard: false);
                    }
                }

                foreach (var (theme, zoom, name) in new[]
                {
                    (Scheme.Light, 100, "Hell"), (Scheme.Dark, 100, "Dunkel"), (Scheme.Dark, 160, "Schmal")
                })
                {
                    w.Width = zoom == 100 ? 1050 : w.MinWidth;
                    w.Height = 650;
                    w.Apply(light with { Theme = theme, Zoom = zoom });
                    await Until(() => Math.Abs(w.ActualWidth - w.Width) < 2 && Math.Abs(w.ActualHeight - w.Height) < 2,
                        "Fenstergröße für " + name);
                    Protected(protectedFiles[0].File.Name, protectedFiles[0].Key, keyboard: false);
                    Snapshot(w.Body, name, Math.Max(VisualTreeHelper.GetDpi(w).DpiScaleX, zoom == 160 ? 2 : 1), output);
                }
            }
            w.Close();
        }
        Check(launches == 0, "Keine Explorer-Aufrufe mit synthetischen Zielen");
        Console.WriteLine("Systemdateien in Baum, Suche und größten Dateien geschützt. Menü, Tastatur, Hinweise und Layout geprüft.");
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
            (UiLanguage.Swedish, Scheme.Light, 100, "Swedish"),
            (UiLanguage.Romanian, Scheme.Light, 100, "Romanian"),
            (UiLanguage.Greek, Scheme.Light, 100, "Greek"),
            (UiLanguage.Malay, Scheme.Light, 100, "Malay"),
            (UiLanguage.Thai, Scheme.Light, 100, "Thai"),
            (UiLanguage.Korean, Scheme.Light, 100, "Korean"),
            (UiLanguage.SimpChinese, Scheme.Light, 100, "SimpChinese"),
            (UiLanguage.TradChinese, Scheme.Light, 100, "TradChinese"),
            (UiLanguage.Arabic, Scheme.Light, 100, "Arabic"),
            (UiLanguage.Hebrew, Scheme.Light, 100, "Hebrew"),
            (UiLanguage.Japanese, Scheme.Light, 100, "Japanese"),
            (UiLanguage.Vietnamese, Scheme.Light, 100, "Vietnamese"),
            (UiLanguage.Indonesian, Scheme.Light, 100, "Indonesian"),
            (UiLanguage.Czech, Scheme.Light, 100, "Czech"),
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
                UiLanguage.Romanian => ("Mod doar în citire", "Explorer"),
                UiLanguage.Greek => ("Λειτουργία μόνο για ανάγνωση", "Εξερεύνηση αρχείων"),
                UiLanguage.Malay => ("Mod baca sahaja", "Penjelajah Fail"),
                UiLanguage.Thai => ("โหมดอ่านอย่างเดียว", "File Explorer"),
                UiLanguage.Korean => ("읽기 전용 모드", "파일 탐색기"),
                UiLanguage.SimpChinese => ("只读模式", "文件资源管理器"),
                UiLanguage.TradChinese => ("唯讀模式", "檔案總管"),
                UiLanguage.Arabic => ("وضع القراءة فقط", "مستكشف الملفات"),
                UiLanguage.Hebrew => ("מצב קריאה בלבד", "סייר הקבצים"),
                UiLanguage.Japanese => ("読み取り専用モード", "エクスプローラー"),
                UiLanguage.Vietnamese => ("Chế độ chỉ đọc", "File Explorer"),
                UiLanguage.Indonesian => ("Mode baca-saja", "File Explorer"),
                UiLanguage.Czech => ("Režim jen pro čtení", "Průzkumník"),
                UiLanguage.Swedish => ("Skrivskyddat läge", "Utforskaren"),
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
