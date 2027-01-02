using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task ContrastTests(string temp)
    {
        const string output = "artifacts/screenshots/contrast";
        string root = Directory.CreateDirectory(Path.Join(temp, "Kontrast")).FullName;
        var file = Path.Join(root, "Pläne.txt");
        File.WriteAllBytes(file, new byte[900]);
        File.WriteAllBytes(Path.Join(Directory.CreateDirectory(Path.Join(root, "Bilder")).FullName, "Ton"), new byte[100]);
        var first = Open(root, Path.Join(temp, "contrast.txt"));
        var second = Open(root, Path.Join(temp, "contrast-other.txt"));
        static Color Paint(Brush value) => ((SolidColorBrush)value).Color;
        Color BrushColor(string key) => Paint((Brush)first.FindResource(key));
        static double Ratio(Color a, Color b)
        {
            static double Linear(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
            static double L(Color c) => .2126 * Linear(c.R / 255d) + .7152 * Linear(c.G / 255d) + .0722 * Linear(c.B / 255d);
            return (Math.Max(L(a), L(b)) + .05) / (Math.Min(L(a), L(b)) + .05);
        }
        try
        {
            await Until(() => first.Current is { Scanning: false } && first.Rows.Items.Count == 2 &&
                second.Current is { Scanning: false }, "Beide Kontrastfenster bereit");
            var worker = first.WorkerId;
            var other = second.Background;
            var dark = new Palette.Contrast(Colors.Black, Colors.White, Colors.Yellow, Colors.Black);
            var light = new Palette.Contrast(Colors.White, Colors.Black, Colors.Navy, Colors.White);
            var tinted = new Palette.Contrast(Color.FromRgb(25, 30, 45), Colors.Ivory, Colors.PaleGreen, Colors.Black);
            foreach (var scheme in new[] { Scheme.Auto, Scheme.Light, Scheme.Dark })
            {
                first.Apply(new(scheme, scheme == Scheme.Light ? 160 : 100, UiLanguage.German));
                var original = Paint(first.Background);
                var danger = BrushColor("Danger");
                first.Rows.SelectedIndex = 0;
                foreach (var colors in new[] { dark, light, tinted })
                {
                    first.ApplyColors(colors);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Check(Paint(first.Background) == colors.Canvas && Paint(first.Search.Foreground) == colors.Text &&
                        Paint(first.Drives.Foreground) == colors.HighlightText && Paint(first.Drives.Background) == colors.Highlight &&
                        Paint(first.DriveLabel.Foreground) == colors.HighlightText, "Systemfarben im Hauptfenster");
                    foreach (string ink in new[] { "Ink", "Muted", "Caution", "Focus", "Page", "Live", "Fill" })
                    foreach (string surface in new[] { "Surface", "Bar", "Selected", "Hover" })
                        Check(Ratio(BrushColor(ink), BrushColor(surface)) >= 4.5, ink + " auf " + surface);
                    foreach (string ink in new[] { "Hot", "Warm", "Fill" })
                        Check(Ratio(BrushColor(ink), BrushColor("Track")) >= 3, "Anteil " + ink);
                    Check(first.Rows.SelectedIndex == 0 && first.WorkerId == worker && second.Background == other,
                        "Farbwechsel ohne Neustart und ohne Eingriff in das zweite Fenster");
                    if (scheme == Scheme.Light && colors == dark)
                        Snapshot(first.Rows, "Baum", 1.6, output);
                }
                first.ApplyColors(null);
                Check(Paint(first.Background) == original && BrushColor("Danger") == danger, "Farbauswahl wiederhergestellt");
            }
            first.ApplyColors(dark);
            Check(first.Drives.Focus(), "Tastaturfokus auf der primären Aktion");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var face = (Border)first.Drives.Template.FindName("Face", first.Drives);
            Check(Paint(face.BorderBrush) == dark.HighlightText, "Fokusrahmen auf hervorgehobener Fläche");
            Press(first.Hamburger);
            await Until(() => first.Hamburger.ContextMenu is { IsOpen: true, ActualHeight: > 0 }, "Kontrastmenü");
            var menu = first.Hamburger.ContextMenu!;
            Check(Paint(menu.Background) == dark.Canvas && Paint(menu.Foreground) == dark.Text, "Kontrastmenü lesbar");
            var command = menu.Items.OfType<MenuItem>().First();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            command.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, first.Drives, command)
                { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var background = (Border)command.Template.FindName("B", command);
            var shortcut = (TextBlock)command.Template.FindName("Shortcut", command);
            Check(shortcut.Text.Length > 0 && Paint(shortcut.Foreground) == dark.HighlightText, "Kürzel auf der Auswahlfarbe");
            Check(command.IsHighlighted && Paint(background.Background) == dark.Highlight &&
                Paint(command.Foreground) == dark.HighlightText, "Menüfokus");
            Snapshot(menu, "Menü", 1.25, output);
            menu.IsOpen = false;
            first.BeginRecycle((Row)first.Rows.SelectedItem, true);
            await Until(() => first.ConfirmRecycle.IsEnabled, "Kontrastbestätigung");
            Check(Paint(first.ConfirmRecycle.Foreground) == dark.HighlightText && Paint(first.ConfirmRecycle.Background) == dark.Highlight &&
                first.CancelRecycle.IsDefault, "Kontrast bei endgültiger Aktion");
            first.ApplyColors(light);
            Check(Paint(first.ConfirmRecycle.Foreground) == light.HighlightText && Paint(first.ConfirmRecycle.Background) == light.Highlight,
                "Kontrastwechsel bei offener Bestätigung");
            Press(first.CancelRecycle);
            Check(File.Exists(file), "Unveränderte Testdatei");
            Press(first.Map);
            await Until(() => first.MapChart.Children.Count == 2, "Kontrastkarte");
            var tile = (Button)first.MapChart.Children[0];
            Check(Paint(tile.Background) == BrushColor("Hover"), "Karte nutzt Kontrastfarben");
            first.ApplyColors(dark);
            Check(Paint(tile.Background) == BrushColor("Hover"), "Karte wechselt mit");
            first.ApplyColors(null);
            Check(Paint(tile.Background).A == 78 && first.WorkerId == worker, "Kartenfarben zurückgesetzt");
        }
        finally
        {
            first.Close();
            second.Close();
            await Task.WhenAll(first.Saving, second.Saving);
        }
        Console.WriteLine("Drei Kontrastpaletten, alle Designs, Farbrückkehr, Menü, Bestätigung und Karte geprüft.");
    }

    static async Task StartSurface(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Test")).FullName;
        var settings = Path.Join(temp, "Testprofil.txt");
        var profile = new TaskCompletionSource<Preferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(root, Prepared(settings), settings, profile.Task)
        {
            Elevated = true, ShowActivated = false, Instances = new WindowInstances(settings, true)
        };
        window.ConfirmStartup(Guid.NewGuid());
        window.Show();
        foreach (var scheme in new[] { Scheme.Dark, Scheme.Light })
        {
            window.Apply(new(scheme, 100));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!window.Browser.IsEnabled, "Verzögerter Start");
            Snapshot(window, $"Handover{scheme}");
            using var png = File.OpenRead($"artifacts/test/Handover{scheme}.png");
            var frame = BitmapFrame.Create(png);
            var pixel = new byte[4];
            var point = window.Rows.TranslatePoint(new Point(18, 30), window.Body);
            frame.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
            var expected = ((SolidColorBrush)window.FindResource("Surface")).Color;
            Check(pixel[0] == expected.B && pixel[1] == expected.G && pixel[2] == expected.R,
                $"Listenfläche beim Start in {scheme} weicht von {expected} ab");
        }
        profile.SetResult(new(Scheme.Dark, 100));
        await Until(() => window.Browser.IsEnabled && window.Current?.Scanning == false, "Start mit Profil");
        Snapshot(window, "HandoverReady");
        window.Close();
    }

    static async Task Elevation(string temp)
    {
        string root = Directory.CreateDirectory(Path.Join(temp, "Übernahme mit Leerzeichen")).FullName;
        var settings = Path.Join(temp, "Übernahme.txt");
        var launch = new TaskCompletionSource<ProcessStartInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new MainWindow(root, Prepared(settings), settings)
        {
            Elevated = false, ShowActivated = false,
            Launch = info => launch.SetResult(info)
        };
        original.Show();
        await Until(() => original.Current?.Scanning == false, "Normaler Start");
        Check(original.Title == $"Platzblick {MainWindow.CurrentVersion}", "Normaler Fenstertitel");
        original.Apply(new(Scheme.Dark, 100));
        Choose(MenuCommand(original, "OpenAdmin"));
        var request = await launch.Task.WaitAsync(Limit);
        Check(request.ArgumentList is [var path, "--ready", _] && path == root && request.Verb == "runas" &&
            request.UseShellExecute && original.AdminProgress.IsVisible && !original.Hamburger.IsEnabled &&
            !original.Body.IsEnabled, "Übergabe sperrt weitere Aktionen");
        bool covered = false;
        original.Closing += (_, _) => covered = original.AdminProgress.IsVisible;
        Snapshot(original, "AdminRestart");
        original.Width = 600;
        original.Height = 520;
        foreach (var language in Enum.GetValues<UiLanguage>().Where(x => x != UiLanguage.Auto))
        {
            original.Apply(new(Scheme.Light, 180, language));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var message = ((StackPanel)original.AdminProgress.Child).Children.OfType<TextBlock>().Last();
            Check(message.Text == TextExtension.T("AdminWaiting") && message.ActualHeight > 0 &&
                message.TranslatePoint(new Point(0, message.ActualHeight), original.Body).Y < original.Body.ActualHeight,
                $"Text beim Neustart in {language}");
            if (language == UiLanguage.Polish) Snapshot(original, "AdminRestartPolish");
            if (language == UiLanguage.Ukrainian) Snapshot(original, "AdminRestartUkrainian");
            if (language == UiLanguage.Turkish) Snapshot(original, "AdminRestartTurkish");
            if (language == UiLanguage.Russian) Snapshot(original, "AdminRestartRussian");
            if (language == UiLanguage.Swedish) Snapshot(original, "AdminRestartSwedish");
            if (language == UiLanguage.Romanian) Snapshot(original, "AdminRestartRomanian");
            if (language == UiLanguage.Greek) Snapshot(original, "AdminRestartGreek");
            if (language == UiLanguage.Malay) Snapshot(original, "AdminRestartMalay");
            if (language == UiLanguage.Thai) Snapshot(original, "AdminRestartThai");
            if (language == UiLanguage.Korean) Snapshot(original, "AdminRestartKorean");
            if (language == UiLanguage.SimpChinese) Snapshot(original, "AdminRestartSimpChinese");
            if (language == UiLanguage.TradChinese) Snapshot(original, "AdminRestartTradChinese");
            if (language == UiLanguage.Arabic) Snapshot(original, "AdminRestartArabic");
            if (language == UiLanguage.Hebrew) Snapshot(original, "AdminRestartHebrew");
            if (language == UiLanguage.Japanese) Snapshot(original, "AdminRestartJapanese");
            if (language == UiLanguage.Vietnamese) Snapshot(original, "AdminRestartVietnamese");
            if (language == UiLanguage.Indonesian) Snapshot(original, "AdminRestartIndonesian");
            if (language == UiLanguage.Czech) Snapshot(original, "AdminRestartCzech");
            if (language == UiLanguage.Dutch) Snapshot(original, "AdminRestartDutch");
        }
        original.Apply(new(Scheme.Dark, 100));
        var id = Guid.ParseExact(request.ArgumentList[2], "N");
        var normal = new MainWindow(root, Prepared(settings), settings) { Elevated = false, ShowActivated = false };
        normal.ConfirmStartup(id);
        normal.Show();
        await Until(() => normal.Current?.Scanning == false, "Fehlende Erhöhung");
        normal.Close();
        Check(original.IsVisible, "Ursprüngliches Fenster vor Übergabe beendet");
        var admin = new MainWindow(root, Prepared(settings), settings) { Elevated = true, ShowActivated = false };
        admin.ConfirmStartup(id);
        admin.Show();
        await Until(() => !original.IsVisible && admin.IsVisible && admin.Current?.Root.Name == root, "Übergabe");
        Check(covered && admin.Title == $"Platzblick {MainWindow.CurrentVersion} · Administrator" && !MenuCommand(admin, "Elevated").IsEnabled, "Administratortitel");
        admin.Close();

        int attempts = 0;
        var leaving = new MainWindow(root, Prepared(settings), settings)
        {
            Elevated = false, ShowActivated = false, Launch = _ => Interlocked.Increment(ref attempts)
        };
        leaving.Show();
        await Until(() => leaving.Current != null, "Scan gestartet");
        var action = MenuCommand(leaving, "OpenAdmin");
        Choose(action);
        Choose(action);
        Check(leaving.AdminProgress.IsVisible, "Hinweis vor dem eigentlichen Start");
        leaving.Close();
        await Until(() => !leaving.Launching, "Abbruch vor dem Rechtewechsel");
        Check(attempts == 0, "Kein Start nach dem Schließen");
        Console.WriteLine("Simulierter Rechtewechsel mit echter Fensterübernahme, Bereitschaft und Titel geprüft.");
    }


    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);

    static void ShiftDelete(MainWindow window) => ModifiedKey(window, ModifierKeys.Shift, Key.Delete);

    static void ControlEnter(MainWindow window) => ModifiedKey(window, ModifierKeys.Control, Key.Enter);

    static void ModifiedKey(MainWindow window, ModifierKeys modifier, Key key)
    {
        // Nur den Tastaturzustand des eigenen Testthreads setzen. Keine Eingaben an den Desktop senden.
        var original = new byte[256];
        Check(GetKeyboardState(original), "Tastaturzustand");
        var state = (byte[])original.Clone();
        if (modifier.HasFlag(ModifierKeys.Shift)) state[0x10] = state[0xA0] = 128;
        if (modifier.HasFlag(ModifierKeys.Control)) state[0x11] = state[0xA2] = 128;
        try
        {
            Check(SetKeyboardState(state) && Keyboard.Modifiers == modifier, modifier.ToString());
            Check(KeyDown(window.Rows, key), $"{modifier}+{key}");
        }
        finally { Check(SetKeyboardState(original), "Tastaturzustand wiederherstellen"); }
    }

    static async Task RemovalDuringScan(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Scan")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "dist")).FullName;
        var file = Path.Join(folder, "build.js");
        var extra = Path.Join(folder, "app.css");
        File.WriteAllBytes(file, new byte[2048]);
        File.WriteAllBytes(extra, [1, 2]);
        var window = Open(root, Path.Join(temp, "Scan.txt"));
        await Until(() => window.Current?.Scanning == false && window.Rows.Items.Count == 1, "Testordner");
        window.Rows.SelectedIndex = 0;
        window.Toggle((Row)window.Rows.SelectedItem);
        await Until(() => window.Rows.Items.Count == 3, "Aufgeklappter Ordner");
        var state = window.Current!;
        var rows = window.Rows.Items.Cast<Row>().ToArray();
        // Zwischenstände am realen Scanbestand reproduzierbar nachstellen, auch auf schnellen Laufwerken.
        void Show(bool scanning = true, int skipped = 0, bool watching = true)
        {
            var partial = rows[0] with { Skipped = skipped, FileCount = scanning ? 1 : 2, Bytes = scanning ? 2 : 2050 };
            window.ShowFrame(new(0, state with { Scanning = scanning, Watching = watching, Root = state.Root with { Skipped = 1 } },
                new View([partial, rows[1], rows[2]], 0), 0));
        }

        MenuItem Command()
        {
            var right = (ListBoxItem)window.Rows.ItemContainerGenerator.ContainerFromIndex(0);
            right.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Check(window.Rows.SelectedItem is Row { Expanded: true } && window.PrepareRowMenu(), "Rechtsklick auf dist");
            return (MenuItem)window.Rows.ContextMenu!.Items[^1];
        }

        void Blocked(string key)
        {
            Check(window.RecyclePanel.IsVisible && !window.ConfirmRecycle.IsVisible && !window.ConfirmRecycle.IsEnabled &&
                window.RecycleCaption.Text == TextExtension.T(key) && window.ActionHint.Text == TextExtension.T("RetryRemoval") &&
                (string)window.CancelRecycle.Content == TextExtension.T("CloseRemoval") && window.RecyclePath.Text == folder,
                "Sichtbarer Hinweis " + key);
            Press(window.ConfirmRecycle);
            Check(File.Exists(file) && File.Exists(extra), "Gesperrtes Ziel");
        }

        Show();
        Choose(Command());
        Check(window.RecyclePanel.IsVisible && window.RecyclePath.Text == folder, "Sofortige Prüfung");
        await Until(() => window.ConfirmRecycle.IsEnabled, "Ordner im laufenden Scan");
        Check(window.ActionHint.Text.Contains("2 Dateien") && window.ActionHint.Text.Contains("2.050 Byte") &&
            window.Current!.Scanning, "Unabhängig ermittelter Umfang");
        Snapshot(window, "DeleteDuringScan");
        Show(false);
        Check(window.ConfirmRecycle.IsEnabled && KeyDown(window, Key.Enter) && File.Exists(file), "Scanende ohne Freigabe");
        Show();
        window.Rows.SelectedIndex = 1;
        ShiftDelete(window);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Umschalt+Entf beim Scan");
        Check(window.RecyclePath.Text == file && KeyDown(window, Key.Escape) && File.Exists(file), "Datei abgebrochen");

        var menu = Command();
        Show(skipped: 1);
        Choose(menu);
        Blocked("IncompleteFolder");
        Show(false);
        await Task.Delay(3100);
        Blocked("IncompleteFolder");
        Check(KeyDown(window, Key.Enter) && !window.RecyclePanel.IsVisible, "Hinweis schließen");
        Show();
        menu = Command();
        Show(watching: false);
        Choose(menu);
        Blocked("RefreshFirst");
        Press(window.CancelRecycle);
        Show();
        Choose(Command());
        Show(skipped: 1);
        Show(false);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Blocked("IncompleteFolder");
        KeyDown(window, Key.Escape);

        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        Show();
        Choose(Command());
        KeyDown(window, Key.Escape);
        ShiftDelete(window);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Erneute Prüfung nach Abbruch");
        Check(window.ActionHint.Text.Contains("2 files") && window.ActionHint.Text.Contains("2,050 bytes"), "Englischer Umfang");
        Snapshot(window, "DeleteDuringScanEn", 1.5);
        var added = Path.Join(folder, "Neu");
        File.WriteAllBytes(added, [9]);
        Press(window.ConfirmRecycle);
        await Until(() => !window.ConfirmRecycle.IsVisible && window.CancelRecycle.IsEnabled, "Inhalt geändert");
        Check(File.Exists(added) && File.Exists(file) && File.Exists(extra) && window.RecyclePanel.IsVisible, "Geänderte Inhalte erhalten");
        Press(window.CancelRecycle);
        await Until(() => window.Current?.Root.Bytes == 2051, "Aktualisierter Bestand");
        var live = window.Current!;
        window.ShowFrame(new(0, live with { Scanning = true }, new View(window.Rows.Items.Cast<Row>().ToArray(), 0), 0));
        Choose(Command());
        await Until(() => window.ConfirmRecycle.IsEnabled, "Neu geprüft");
        Check(window.ActionHint.Text.Contains("3 files") && window.Current!.Scanning, "Aktueller Umfang vor Bestätigung");
        Press(window.ConfirmRecycle);
        Press(window.ConfirmRecycle);
        await Until(() => !Directory.Exists(folder) && window.Rows.Items.Count == 0 && window.Current?.Root.Bytes == 0 &&
            !window.RecyclePanel.IsVisible && window.Status.Text == TextExtension.T("Deleted"), "Bestätigte Löschung im Scan");
        window.Close();
        Console.WriteLine("Laufender Scan, Kontextmenü, Umschalt+Entf, Umfang, Abbruch, Statuswechsel und Bestätigung geprüft.");
    }

    static async Task PermanentActions(string temp)
    {
        await RemovalDuringScan(temp);
        var root = Directory.CreateDirectory(Path.Join(temp, Guid.NewGuid().ToString("N"))).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Briefentwürfe")).FullName;
        var file = Path.Join(root, "Notiz.txt");
        var other = Path.Join(root, "Behalten.txt");
        File.WriteAllBytes(Path.Join(folder, "Text"), [1,2,3]);
        File.WriteAllBytes(file, [1,2]);
        File.WriteAllBytes(other, [1]);
        var window = Open(root, Path.Join(temp, "Actions.txt"));
        await Until(() => window.Current?.Scanning == false && window.Current.Root.Bytes == 6, "Löschdaten");
        async Task Preview(string target)
        {
            window.Rows.SelectedItem = window.Rows.Items.Cast<Row>().Single(r => r.FullPath == target);
            Check(window.PrepareRowMenu(), "Kontextmenü fehlt");
            var item = (MenuItem)window.Rows.ContextMenu!.Items[^1];
            Check(item.Header.ToString() == TextExtension.T("PermanentMenu"), "Aktion");
            Choose(item);
            await Until(() => window.ConfirmRecycle.IsEnabled, "Bestätigung aktiv");
            Check(window.RecyclePath.Text == target && window.ActionHint.Text.Contains(TextExtension.T("NoUndo")) &&
                window.ConfirmRecycle.Content.ToString() == TextExtension.T("Permanent"), "Hinweis und Ziel");
        }
        await Preview(folder);
        Check(window.ActionHint.Text.StartsWith("1 Datei · 3 Byte"), "Umfang nach Scanende");
        Snapshot(window, "Endgueltig");
        foreach (var key in new[] { Key.Enter, Key.Space })
        {
            CheckCancellation(window, key);
            Check(Directory.Exists(folder), "Endgültiges Löschen abgebrochen");
            await Preview(folder);
        }
        KeyDown(window, Key.Escape);
        Check(!window.RecyclePanel.IsVisible && Directory.Exists(folder), "Abbruch");
        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        await Preview(file);
        Snapshot(window, "DeleteEnglish", 1.5);
        var bottom = window.ConfirmRecycle.TranslatePoint(new Point(0, window.ConfirmRecycle.ActualHeight), window.Body);
        Check(bottom.Y <= window.Body.ActualHeight && window.ActionHint.Text.Contains("cannot be undone"), "Warnung bei 160 %");
        window.Rows.SelectedItem = window.Rows.Items.Cast<Row>().Single(r => r.FullPath == other);
        Check(!window.RecyclePanel.IsVisible && File.Exists(file), "Auswahlwechsel");
        window.Apply(new(Scheme.Light, 100, UiLanguage.German));
        await Preview(file);
        File.Move(file, file + ".alt");
        File.WriteAllBytes(file, [9,9]);
        Press(window.ConfirmRecycle);
        await Until(() => window.CancelRecycle.IsEnabled && !window.ConfirmRecycle.IsEnabled, "Ersatz erkannt");
        Check(File.ReadAllBytes(file)[0] == 9, "Ersatzdatei entfernt");
        window.Rows.SelectedIndex = -1;
        Check(window.RecyclePanel.IsVisible && window.RecycleCaption.Text.Contains("ersetzt") &&
            !window.ConfirmRecycle.IsVisible, "Fehler nach Verlust der Auswahl");
        Press(window.CancelRecycle);
        File.Delete(file + ".alt");
        window.Search.Text = "Notiz";
        await Until(() => window.Rows.Items.Count == 1 && window.Current!.Root.Bytes == 6, "Suchansicht");
        await Preview(file);
        bool changingDuringDelete = false;
        void TryChangingMode(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (window.ReadMode.IsEnabled) return;
            window.ReadMode.IsChecked = true;
            window.ReadMode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            changingDuringDelete = window.ReadMode.IsChecked == false;
        }
        window.ReadMode.IsEnabledChanged += TryChangingMode;
        Press(window.ConfirmRecycle);
        Press(window.ConfirmRecycle);
        await Until(() => !File.Exists(file) && window.Rows.Items.Count == 0 && window.Current!.Root.Bytes == 4 &&
            window.Status.Text.Contains("Endgültig gelöscht"), "Endgültige Löschung in der Suche");
        window.ReadMode.IsEnabledChanged -= TryChangingMode;
        Check(changingDuringDelete && window.ReadMode.IsEnabled && window.ReadMode.IsChecked == false,
            "Lesemodus erst nach Ende der bestätigten Dateioperation umschaltbar");
        window.Search.Clear();
        await Until(() => window.Rows.Items.Count == 2, "Verbleibende Dateien");
        await Preview(folder);
        Press(window.ConfirmRecycle);
        await Until(() => !Directory.Exists(folder) && window.Rows.Items.Count == 1 && window.Current!.Root.Bytes == 1 &&
            !window.RecyclePanel.IsVisible, "Ordner und Inhalt");
        Check(File.ReadAllBytes(other).SequenceEqual(new byte[] {1}), "Fremdes Ziel");
        window.Stop();
        window.Rows.SelectedIndex = 0;
        window.BeginRecycle((Row)window.Rows.SelectedItem, true);
        Check(window.RecyclePanel.IsVisible && !window.ConfirmRecycle.IsVisible && window.RecycleCaption.Text == TextExtension.T("RefreshFirst") &&
            File.Exists(other), "Abgebrochener Scan");
        window.Close();
        Console.WriteLine("Endgültiges Löschen von Datei und Ordner mit Bestätigung und Live-Summen geprüft.");
    }
}
