using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static bool KeyDown(UIElement element, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element), 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(args);
        return args.Handled;
    }

    static void CheckCancellation(MainWindow window, Key key)
    {
        var action = window.ConfirmRecycle;
        var cancel = window.CancelRecycle;
        var left = action.TranslatePoint(new(action.ActualWidth, 0), window.Body);
        var right = cancel.TranslatePoint(new(0, 0), window.Body);
        Check(left.X < right.X && Math.Abs(left.Y - right.Y) < 1 && cancel.IsDefault && !action.IsDefault,
            "Abbrechen rechts als Standard");
        Check(cancel.IsFocused, "Anfangsfokus auf Abbrechen");
        Check(cancel.MoveFocus(new(FocusNavigationDirection.Next)) && action.IsFocused &&
            action.MoveFocus(new(FocusNavigationDirection.Next)) && cancel.IsFocused, "Aktion und Abbrechen per Tab");
        Check(KeyDown(cancel, key) && !window.RecyclePanel.IsVisible, "Abbrechen per " + key);
    }

    static ContextMenu MainMenu(MainWindow window)
    {
        Press(window.Hamburger);
        var menu = window.Hamburger.ContextMenu!;
        Check(menu.IsOpen, "Hauptmenü");
        return menu;
    }

    static MenuItem MenuCommand(MainWindow window, string key)
    {
        var menu = MainMenu(window);
        var item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, TextExtension.T(key)));
        menu.IsOpen = false;
        return item;
    }

    static async Task MenuGroups(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Hauptmenü")).FullName;
        var prefs = Path.Join(temp, "Menü.txt");
        var client = Prepared(prefs);
        var reply = new TaskCompletionSource<Version?>();
        client.Check = _ => reply.Task;

        foreach (bool elevated in new[] { false, true })
        foreach (bool updates in new[] { true, false })
        {
            var window = new MainWindow(root, updates ? client : null, prefs) { ShowActivated = false, Elevated = elevated };
            window.Show();
            await Until(() => window.Current?.Watching == true, "Menüfenster bereit");

            var admin = elevated ? "Elevated" : "OpenAdmin";
            List<string?> keys = ["NewWindow", admin, null, "Settings"];
            if (updates) keys.Add("CheckUpdates");
            keys.AddRange([null, "FeedbackMenu", "About", null, "Exit"]);
            foreach (var (theme, language, zoom, screenshot, rtl) in new[]
            {
                (Scheme.Dark, UiLanguage.German, 100, "Menue-Dunkel", false),
                (Scheme.Light, UiLanguage.English, 100, "Menu-Light", false),
                (Scheme.Light, UiLanguage.French, 100, "Menu-Francais", false),
                (Scheme.Dark, UiLanguage.French, 160, "Menu-Francais-160", false),
                (Scheme.Light, UiLanguage.Spanish, 100, "Menu-Espanol", false),
                (Scheme.Dark, UiLanguage.Spanish, 160, "Menu-Espanol-160", false),
                (Scheme.Light, UiLanguage.PortugueseBR, 100, "Menu-Portugues", false),
                (Scheme.Dark, UiLanguage.PortugueseBR, 160, "Menu-Portugues-160", false),
                (Scheme.Light, UiLanguage.Italian, 100, "Menu-Italiano", false),
                (Scheme.Dark, UiLanguage.Italian, 160, "Menu-Italiano-160", false),
                (Scheme.Light, UiLanguage.Polish, 100, "Menu-Polski", false),
                (Scheme.Light, UiLanguage.Ukrainian, 100, "Menu-Ukrainian", false),
                (Scheme.Light, UiLanguage.Turkish, 100, "Menu-Turkish", false),
                (Scheme.Light, UiLanguage.Russian, 100, "Menu-Russian", false),
                (Scheme.Light, UiLanguage.Dutch, 100, "Menu-Nederlands", false),
                (Scheme.Dark, UiLanguage.Polish, 160, "Menu-Polski-160", false),
                (Scheme.Dark, UiLanguage.Ukrainian, 160, "Menu-Ukrainian-160", false),
                (Scheme.Dark, UiLanguage.Turkish, 160, "Menu-Turkish-160", false),
                (Scheme.Dark, UiLanguage.Russian, 160, "Menu-Russian-160", false),
                (Scheme.Dark, UiLanguage.Dutch, 160, "Menu-Nederlands-160", false),
                (Scheme.Dark, UiLanguage.German, 160, "Menue-160", false),
                (Scheme.Dark, UiLanguage.English, 100, "Menu-RTL", true),
                (Scheme.Light, UiLanguage.English, 160, "Menu-RTL-160", true)
            })
            {
                window.Width = zoom == 160 ? window.MinWidth : 1050;
                window.Height = zoom == 160 ? window.MinHeight : 700;
                window.Apply(new(theme, zoom, language));
                window.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var menu = MainMenu(window);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var entries = menu.Items.Cast<object>().Select(item => item switch
                {
                    MenuItem entry => entry.Header as string ?? "",
                    Separator => null,
                    _ => ""
                });
                Check(entries.SequenceEqual(keys.Select(key => key == null ? null : TextExtension.T(key))),
                    $"Menügruppen und Reihenfolge ({elevated}, {updates}, {language}, {zoom} %)");
                Check(menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, TextExtension.T(admin))).IsEnabled == !elevated,
                    "Administratoraktion nur im Standardfenster");
                foreach (var separator in menu.Items.OfType<Separator>())
                {
                    var child = VisualTreeHelper.GetChildrenCount(separator) == 1 ? VisualTreeHelper.GetChild(separator, 0) : null;
                    var line = child as Border;
                    Check(separator.IsVisible && !separator.IsEnabled && !separator.Focusable &&
                        line is { ActualHeight: > 0, Background: SolidColorBrush brush } &&
                        brush.Color == ((SolidColorBrush)window.Resources["Line"]).Color,
                        $"Sichtbarer, themengerechter Menütrenner ({line?.ActualHeight}, {line?.Background}, {window.Resources["Line"]})");
                }
                static Rect ScreenBounds(FrameworkElement element) => new(element.PointToScreen(new(0, 0)),
                    element.PointToScreen(new(element.ActualWidth, element.ActualHeight)));
                var area = ScreenBounds(window.Body);
                area.Inflate(2, 2);
                Check(menu.FlowDirection == window.FlowDirection && area.Contains(ScreenBounds(menu)),
                    $"Menü vollständig im Fenster bei {zoom} % ({window.FlowDirection}, {ScreenBounds(menu)})");
                if (!elevated && updates) Snapshot(menu, screenshot, 1.5);
                menu.IsOpen = false;
            }
            window.FlowDirection = FlowDirection.LeftToRight;
            if (!elevated && updates)
            {
                Choose(MenuCommand(window, "CheckUpdates"));
                await Until(() => client.Checks == 1, "Manuelle Updateprüfung");
                Check(!MenuCommand(window, "CheckUpdates").IsEnabled, "Menüeintrag während der Prüfung deaktiviert");
                reply.SetResult(null);
                await Until(() => MenuCommand(window, "CheckUpdates").IsEnabled, "Menüeintrag nach Abschluss wieder aktiv");
            }
            window.Close();
            await window.Saving;
        }
        Console.WriteLine("Menügruppen für alle Sprachen, Farben, Zoomstufen, Rechte und Updatequellen geprüft.");
    }

    static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    static async Task Pages(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Bilder")).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        await Task.Run(() =>
        {
            for (int i = 0; i < 201; i++) File.WriteAllBytes(Path.Join(folder, $"Bild {i:D3}.jpg"), new byte[i]);
            File.WriteAllBytes(Path.Join(root, "Unterlagen"), new byte[9100]);
            File.WriteAllBytes(Path.Join(root, "Notiz"), new byte[200]);
        });
        var window = Open(root, Path.Join(temp, "prefs"));
        Row RowAt(int index) => (Row)window.Rows.Items[index];
        T Find<T>(int index, string name) where T : FrameworkElement =>
            Child<T>(window.Rows.ItemContainerGenerator.ContainerFromIndex(index), name)
                ?? throw new Exception($"Bedienelement fehlt: {index} {name}");
        await Until(() => window.Current?.Scanning == false && window.Rows.Items.Count == 3, "Seitenbaum");
        foreach (var theme in new[] { Scheme.Dark, Scheme.Light })
        {
            window.Apply(new(theme, 100));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            foreach (var (index, band) in new[] { (0, "Hot"), (1, "Warm"), (2, "Fill") })
                Check(Find<Border>(index, "ShareBar").Background == window.Resources[band], "Balken " + band);
        }
        Check(Display.Band(0) == "Fill" && Display.Band(.1999) == "Fill" && Display.Band(.2) == "Warm" &&
              Display.Band(.4999) == "Warm" && Display.Band(.5) == "Hot" && Display.Band(1) == "Hot", "Farbgrenzen");
        window.FlowDirection = FlowDirection.RightToLeft;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var arrow = (TextBlock)Find<Button>(0, "Toggle").Content;
        Check(arrow.RenderTransform.Value.M11 < 0, "Geschlossener Winkel zeigt nach links");
        window.Rows.SelectedIndex = 0;
        Check(KeyDown(window.Rows, Key.Left), "RTL öffnen");
        await Until(() => window.Rows.Items.Count == 104 && RowAt(1).Page?.Total == 201, "RTL erste Seite");
        window.Rows.SelectedIndex = 1;
        Check(KeyDown(window.Rows, Key.Left), "RTL weiter");
        await Until(() => RowAt(1).Page?.Offset == 100, "RTL zweite Seite");
        window.Rows.SelectedIndex = 1;
        Check(KeyDown(window.Rows, Key.Right), "RTL zurück");
        await Until(() => RowAt(1).Page?.Offset == 0, "RTL wieder am Anfang");
        window.Rows.SelectedIndex = 2;
        Check(KeyDown(window.Rows, Key.Right) && window.Rows.SelectedIndex == 0, "RTL zum übergeordneten Ordner");
        Check(KeyDown(window.Rows, Key.Right), "RTL schließen");
        await Until(() => window.Rows.Items.Count == 3 && !RowAt(0).Expanded, "RTL geschlossen");
        window.FlowDirection = FlowDirection.LeftToRight;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var toggle = Find<Button>(0, "Toggle");
        Check(((TextBlock)toggle.Content).RenderTransform.Value.M11 > 0, "Winkel wieder nach rechts");
        Check(toggle.ClickMode == ClickMode.Press, "Winkel muss beim Drücken reagieren");
        Press(toggle);
        Check(window.Status.Text.Contains("geöffnet"), "Keine Sofortantwort");
        await Until(() => window.Rows.Items.Count == 104 && RowAt(1).Page?.Total == 201, "Erste Seite");
        Check(RowAt(2).Bytes == 200 && !Find<Button>(1, "FirstPage").IsEnabled, "Erstes Ergebnis");
        window.Apply(new(Scheme.Dark, 100));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(window, "Seiten");
        window.Rows.SelectedIndex = 1;
        KeyDown(window.Rows, Key.Delete);
        Check(!window.RecyclePanel.IsVisible, "Navigation darf nicht gelöscht werden");
        Press(Find<Button>(1, "NextPage"));
        await Until(() => RowAt(1).Page?.Offset == 100 && RowAt(2).Bytes == 100, "Weiter");
        Press(Find<Button>(1, "PreviousPage"));
        await Until(() => RowAt(1).Page?.Offset == 0, "Zurück");
        Press(Find<Button>(1, "LastPage"));
        await Until(() => RowAt(1).Page?.Offset == 200 && window.Rows.Items.Count == 5, "Letzte Seite");
        Check(RowAt(2).Bytes == 0 && !Find<Button>(1, "NextPage").IsEnabled, "Seitenende");
        File.Delete(Path.Join(folder, "Bild 000.jpg"));
        await Until(() => RowAt(1).Page is { Offset: 100, Total: 200 }, "Letzter Eintrag verschwunden");
        File.WriteAllBytes(Path.Join(folder, "Bild 000.jpg"), []);
        await Until(() => RowAt(1).Page?.Total == 201, "Erneut drei Seiten");
        Check(RowAt(1).Page!.Offset == 100, "Rücksprung auf die zuvor entfernte letzte Seite");
        Press(Find<Button>(1, "FirstPage"));
        await Until(() => RowAt(1).Page?.Offset == 0, "Anfang");
        window.Rows.SelectedIndex = 2;
        KeyDown(window.Rows, Key.Delete);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Vorbereitung vor Seitenwechsel");
        Press(Find<Button>(1, "NextPage"));
        Check(!window.RecyclePanel.IsVisible, "Freigabe beim Seitenwechsel verwerfen");
        await Until(() => RowAt(1).Page?.Offset == 100, "Zweite Seite");
        File.Delete(Path.Join(folder, "Bild 000.jpg"));
        await Until(() => RowAt(1).Page?.Total == 200, "Erneut zwei Seiten");
        Press(Find<Button>(1, "FirstPage"));
        await Until(() => RowAt(1).Page?.Offset == 0, "Erste Seite");
        window.Search.Text = "Bild 001";
        await Until(() => window.Rows.Items.Count == 1 && RowAt(0).Bytes == 1, "Suche außerhalb der Seite");
        window.Search.Clear();
        await Until(() => window.Rows.Items.Count == 104, "Suchende");
        Press(window.BySize);
        await Until(() => RowAt(2).Expanded && RowAt(3).Page?.Offset == 0 && RowAt(4).Bytes == 1, "Sortierte Seite");
        var row = RowAt(2);
        window.Toggle(row);
        window.Toggle(row);
        window.Toggle(row);
        await Until(() => window.Rows.Items.Count == 3 && !RowAt(2).Expanded, "Schnelles Umschalten");
        window.Start(folder);
        await Until(() => window.Rows.Items.Count == 101 && RowAt(0).Page?.Total == 200, "Seite auf oberster Ebene");
        window.Rows.SelectedIndex = 0;
        KeyDown(window.Rows, Key.Right);
        await Until(() => RowAt(0).Page?.Offset == 100, "Tastatur");
        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Light, 160));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(window, "SeitenSchmal", 1.5);
        Check(Find<Button>(0, "FirstPage").IsVisible, "Schmale Navigation");
        window.Close();
        Console.WriteLine("Balken, Seiten, Suchumfang, Umschalten, Sortierung und Live-Seitenende geprüft.");
    }

    static async Task Navigation(string temp)
    {
        var root = Path.Join(temp, "Bestand");
        var prefs = Path.Join(temp, "Navigation.txt");
        int calls = 0;
        ProcessStartInfo? launched = null;
        var window = new MainWindow(root, Prepared(prefs), prefs)
        {
            ShowActivated = false,
            Elevated = false,
            StartupTimeout = TimeSpan.FromMilliseconds(70),
            Launch = info =>
            {
                launched = info;
                int call = Interlocked.Increment(ref calls);
                if (call == 1) throw new Win32Exception(1223);
                if (call == 2 || call == 4) throw new Win32Exception(2);
            }
        };
        window.Show();
        window.Width = 1050;
        window.Apply(new());
        Choose(MenuCommand(window, "Settings"));
        await Until(() => window.Settings.IsVisible && window.Current?.Scanning == false, "Navigation mit Scan");
        var worker = window.WorkerId;
        Press(window.LightMode);
        Press(window.Smaller);
        Check((string)window.Zoom.Content == "90 %" && !window.Smaller.IsEnabled, "Untergrenze");
        Press(window.AutoMode);
        Press(window.Zoom);
        Press(window.DarkMode);
        Press(window.Larger);
        Check(await window.Saving && Preferences.Read(prefs) == new Preferences(Scheme.Dark, 110), "Speicherung");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(window, "Einstellungen");
        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Light, 160));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(window, "EinstellungenSchmal", 1.5);
        Press(window.Back);
        await Until(() => window.Browser.IsVisible, "Zurück");
        window.Apply(new(Scheme.Dark, 100));
        window.Width = 1040;
        window.Height = 700;
        window.Toggle((Row)window.Rows.Items[0]);
        await Until(() => ((Row)window.Rows.Items[0]).Expanded, "Aufklappen vor Unterseite");
        Choose(MenuCommand(window, "Settings"));
        Check(KeyDown(window, Key.Escape) && window.Browser.IsVisible && ((Row)window.Rows.Items[0]).Expanded,
            "Esc muss zum selben Baum zurückkehren");
        FocusManager.SetFocusedElement(window, window.Search);
        Choose(MenuCommand(window, "OpenAdmin"));
        await Until(() => window.Status.Text.Contains("abgebrochen"), "UAC-Abbruch");
        Check(window.Body.IsEnabled && !window.AdminProgress.IsVisible && ((Row)window.Rows.Items[0]).Expanded &&
            FocusManager.GetFocusedElement(window) == window.Search,
            "UAC-Abbruch erhält die Ansicht");
        Check(launched is { Verb: "runas", UseShellExecute: true } && launched.ArgumentList[0] == root && launched.ArgumentList[1] == "--ready",
            "Unverändertes Startziel");
        Choose(MenuCommand(window, "OpenAdmin"));
        await Until(() => window.Status.Text.Contains("fehlgeschlagen"), "Startfehler");
        Check(window.Body.IsEnabled && !window.AdminProgress.IsVisible, "Bedienung nach Startfehler");
        Choose(MenuCommand(window, "OpenAdmin"));
        await Until(() => Volatile.Read(ref calls) == 3 && window.Status.Text.Contains("nicht gemeldet"), "Start ohne Rückmeldung");
        Check(window.Body.IsEnabled && !window.AdminProgress.IsVisible, "Bedienung nach Zeitüberschreitung");
        window.Search.Text = "Aufnahmen";
        await Until(() => window.Rows.Items.Count == 1, "Suche");
        window.Rows.SelectedIndex = 0;
        Choose(MenuCommand(window, "About"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.About.IsVisible && window.VersionText.Text.Contains(typeof(MainWindow).Assembly.GetName().Version!.ToString(3)), "Version");
        Snapshot(window, "Info");
        Press(window.Project);
        Check(!window.AdminProgress.IsVisible, "Projektlink ohne Neustarthinweis");
        await Until(() => window.Status.Text.Contains("Projektseite"), "Zuordnungsfehler");
        Check(launched!.FileName == "https://platzblick.uwe.co/de/", "Deutscher Projektlink");
        Press(window.SourceLink);
        await Until(() => launched?.FileName == "https://github.com/UweKeim/Platzblick/tree/v" + MainWindow.CurrentVersion, "Quelltext der Version");
        Press(window.Back);
        Check(window.Search.Text == "Aufnahmen" && window.Rows.SelectedIndex == 0 && worker == window.WorkerId, "Suche erhalten");
        KeyDown(window, Key.F1);
        Check(window.About.IsVisible, "F1");
        KeyDown(window, Key.Escape);
        Choose(MenuCommand(window, "Exit"));
        Check(!window.IsVisible, "Beenden");
        var elevated = new MainWindow(root, Prepared(prefs), prefs) { ShowActivated = false, Elevated = true };
        elevated.Show();
        Check(!MenuCommand(elevated, "Elevated").IsEnabled, "Bereits erhöht");
        elevated.Close();
        Console.WriteLine("Hauptmenü, Seiten, Einstellungen, Versionsanzeige, Link und simulierter UAC-Start geprüft.");
    }

    static async Task Recycling(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, Guid.NewGuid().ToString("N"))).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Ordner")).FullName;
        var file = Path.Join(root, "Dokument.txt");
        File.WriteAllBytes(Path.Join(folder, "Inhalt.txt"), [2,3]);
        File.WriteAllBytes(file, [1]);
        var window = Open(root, Path.Join(temp, "prefs"));
        await Until(() => window.Current?.Scanning == false && window.Rows.Items.Count == 2, "Papierkorb-Testdaten");
        KeyDown(window.Rows, Key.Delete);
        Check(!window.RecyclePanel.IsVisible, "Ohne Auswahl");
        Check(!window.PrepareRowMenu(), "Kein Kontextmenü ohne Auswahl");
        window.Rows.SelectedIndex = 0;
        var right = (ListBoxItem)window.Rows.ItemContainerGenerator.ContainerFromIndex(1);
        right.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Check(window.Rows.SelectedIndex == 1 && window.PrepareRowMenu(), "Rechtsklick auf andere Zeile");
        Choose((MenuItem)window.Rows.ContextMenu!.Items[^2]);
        await Until(() => window.RecyclePath.Text == file && window.ConfirmRecycle.IsEnabled, "Kontextmenü für Datei");
        foreach (var key in new[] { Key.Enter, Key.Space })
        {
            CheckCancellation(window, key);
            Check(File.Exists(file), "Papierkorb abgebrochen");
            KeyDown(window.Rows, Key.Delete);
            await Until(() => window.ConfirmRecycle.IsEnabled, "Erneute Vorschau");
        }
        Press(window.CancelRecycle);
        window.Rows.SelectedIndex = 0;
        Check(window.PrepareRowMenu(), "Kontextmenü für Ordner");
        window.Rows.ContextMenu.IsOpen = true;
        window.Rows.SelectedIndex = 1;
        Check(!window.Rows.ContextMenu.IsOpen && !window.RecyclePanel.IsVisible, "Veraltetes Menü");
        window.Rows.SelectedIndex = 0;
        KeyDown(window.Search, Key.Delete);
        Check(!window.RecyclePanel.IsVisible, "Entf in Suche");
        KeyDown(window.Rows, Key.Delete);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Vorbereitung");
        Check(window.RecyclePath.Text == folder && Directory.Exists(folder), "Bestätigung vor Aktion");
        Snapshot(window, "Papierkorb");
        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Dark, 160));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(window, "PapierkorbSchmal", 1.5);
        var bottom = window.ConfirmRecycle.TranslatePoint(new(0, window.ConfirmRecycle.ActualHeight), window.Body);
        Check(bottom.Y <= window.Body.ActualHeight && window.Rows.ActualHeight >= 32, "Aktion bei maximaler Schrift");
        window.Apply(new(Scheme.Dark, 100));
        KeyDown(window, Key.Escape);
        Check(!window.RecyclePanel.IsVisible && Directory.Exists(folder), "Abbruch");
        KeyDown(window.Rows, Key.Delete);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Löschvorschau");
        window.Rows.SelectedIndex = 1;
        Check(!window.RecyclePanel.IsVisible && Directory.Exists(folder), "Neue Auswahl muss alte Freigabe aufheben");
        KeyDown(window.Rows, Key.Delete);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Dateivorschau");
        var other = Path.Join(root, "Neuer Eintrag");
        File.WriteAllBytes(other, [5,6,7]);
        await Until(() => window.Current!.Root.Bytes == 6, "Unabhängige Änderung");
        Check(window.ConfirmRecycle.IsEnabled && window.RecyclePath.Text == file, "Freigabe bei unabhängiger Änderung");
        File.Move(file, file + ".alt");
        await Until(() => !window.RecyclePanel.IsVisible, "Veraltete Freigabe nach externer Änderung");
        File.Move(file + ".alt", file);
        File.Delete(other);
        await Until(() => window.Current!.Root.Bytes == 3 && window.Rows.Items.Count == 2, "Unveränderte Testdaten");
        window.Rows.SelectedIndex = 0;
        window.BeginRecycle((Row)window.Rows.SelectedItem);
        window.Start(root);
        await Until(() => window.Current?.Scanning == false && window.Rows.Items.Count == 2, "Erneuter Scan");
        Check(!window.RecyclePanel.IsVisible && Directory.Exists(folder), "Eingabe beim Zielwechsel verworfen");
        window.Rows.SelectedIndex = 1;
        KeyDown(window.Rows, Key.Delete);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Gesperrtes Ziel");
        using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Press(window.ConfirmRecycle);
            await Until(() => window.CancelRecycle.IsEnabled && !window.ConfirmRecycle.IsEnabled &&
                window.RecycleCaption.Text.Contains("gesperrt"), "Sperrhinweis");
            Check(File.Exists(file) && window.Rows.Items.Count == 2, "Gesperrtes Ziel bleibt erhalten");
            Press(window.CancelRecycle);
        }
        foreach (var target in new[] { file, folder })
        {
            if (target == file) window.Search.Text = "Dokument";
            await Until(() => window.Rows.Items.Count == (target == file ? 1 : 2), "Zeile für Papierkorb");
            window.Rows.SelectedIndex = 0;
            KeyDown(window.Rows, Key.Delete);
            await Until(() => window.ConfirmRecycle.IsEnabled, "Papierkorb aktiv");
            Check(window.RecyclePath.Text == target, "Anderes Ziel im Aktionsbereich");
            try
            {
                Press(window.ConfirmRecycle);
                Press(window.ConfirmRecycle);
                await Until(() => window.Status.Text.Contains("verschoben") && !window.RecyclePanel.IsVisible &&
                    !Path.Exists(target), "Rückmeldung zum Papierkorb");
                await Until(() => window.Current!.Root.Bytes == (target == file ? 2 : 1) &&
                    window.Rows.Items.Count == (target == file ? 0 : 1), "Live-Abgleich nach Verschieben");
            }
            finally
            {
                if (!Path.Exists(target)) await RecycleRestore.RestoreAsync(target);
            }
            window.Search.Clear();
            await Until(() => window.Current!.Root.Bytes == 3 && window.Rows.Items.Count == 2, "Wiederherstellung in der Liste");
            Check(File.ReadAllBytes(file).SequenceEqual(new byte[] {1}) &&
                File.ReadAllBytes(Path.Join(folder, "Inhalt.txt")).SequenceEqual(new byte[] {2,3}), "Inhalt");
        }
        window.Stop();
        window.Rows.SelectedIndex = 0;
        window.BeginRecycle((Row)window.Rows.Items[0]);
        Check(window.RecyclePanel.IsVisible && window.RecycleCaption.Text.Contains("F5") && !window.ConfirmRecycle.IsVisible, "Veraltete Daten");
        window.Start(root);
        await Until(() => window.Current?.Scanning == false && window.Rows.Items.Count == 2, "Neustart für Schließtest");
        window.Rows.SelectedIndex = 1;
        KeyDown(window.Rows, Key.Delete);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Schließtest");
        try
        {
            Press(window.ConfirmRecycle);
            window.Close();
            await Until(() => !window.IsVisible && !File.Exists(file), "Schließen nach Verschieben");
        }
        finally
        {
            if (!File.Exists(file)) await RecycleRestore.RestoreAsync(file);
        }
        Console.WriteLine("Papierkorb im Fenster inkl. Abbruch, Zielwechsel, Suche, Sperre und Wiederherstellung geprüft.");
    }
}
