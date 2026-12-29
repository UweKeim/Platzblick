using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task StartupTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Fensterstart")).FullName;
        var settings = Path.Join(temp, "Fensterstart.txt");
        var client = Prepared(settings);
        Check(new Preferences(Scheme.Light, 90, UiLanguage.English).Save(settings), "Englisches Testprofil");
        MainWindow w;
        using (File.Open(settings + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            w = new MainWindow(root, client, settings) { ShowActivated = false };
            w.Show();
            await Until(() => w.IsLoaded, "Fenster trotz belegter Profildatei geladen");
            Check(w.WorkerId == null && w.Current == null && w.Location.Text != root, "Kein vorzeitiger Scan beim Warten auf das Profil");
        }
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.AutomaticUpdates.IsEnabled,
            "Leeres Ziel nach Freigabe des Profils");
        Check(w.Rows.Items.Count == 0 && w.DriveLabel.Text == "Drive" && w.Scale.ScaleX == .9 &&
            w.EmptyMessage.Text == TextExtension.T("Empty"), "Erstes Ergebnis mit gespeichertem Profil");
        w.Close();
        await w.Saving;

        for (int i = 0; i < 160; i++) File.WriteAllBytes(Path.Join(root, $"Bild {i:D3}.jpg"), [1]);
        var profile = Path.Join(temp, "Sofortstart.txt");
        var updates = Prepared(profile);
        var check = new TaskCompletionSource<Version?>(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.Check = _ => check.Task;
        Check(UpdateSettings.Edit(profile, s => s with { Automatic = true }), "Automatische Prüfung aktiviert");
        w = new MainWindow(root, updates, profile) { ShowActivated = false, Instances = new WindowInstances(profile, false), Elevated = false };
        w.Show();
        await Until(() => updates.Checks == 1 && w.Current is { Watching: true, Scanning: false } && w.Rows.Items.Count == 101,
            "Erste volle Seite trotz wartender Updateprüfung");
        var worker = w.WorkerId;
        Check(worker != null && w.Current!.Root.FileCount == 160 && w.Current.Root.Bytes == 160 &&
            w.Rows.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsVisible: true }, "Sichtbare Seite und Summe");
        var resources = w.Resources.MergedDictionaries.Count;
        for (int i = 0; i < 6; i++)
        {
            bool english = i % 2 == 0;
            w.Apply(new(english ? Scheme.Light : Scheme.Dark, english ? 90 : 160,
                english ? UiLanguage.English : UiLanguage.German));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.DriveLabel.Text == (english ? "Drive" : "Laufwerk") &&
                AutomationProperties.GetName(w.Hamburger) == (english ? "Menu" : "Menü") &&
                w.Resources.MergedDictionaries.Count == resources && w.WorkerId == worker &&
                w.Count.Text == (english ? "160 files" : "160 Dateien"), "Sprachwechsel ohne alte Texte oder weitere Scanner");
        }
        check.SetResult(null);
        await Until(() => MenuCommand(w, "CheckUpdates").IsEnabled, "Updateprüfung beendet");
        Check(updates.Checks == 1 && w.WorkerId == worker, "Einmalige Prüfung und unveränderter Scanner");

        // Ab hier nur Beispieldaten für die Vorschau.
        const long gb = 1L << 30;
        static Folder Example(string name, int size, int count) => new(name, [], [new("Beispiel", size * gb)], size * gb, count, 0);
        Folder[] folders = [Example("Videos", 165, 724), Example("Fotos", 64, 12011), Example("Projekte", 17, 536),
            Example("Downloads", 5, 65), Example("Dokumente", 3, 502)];
        var demo = new Folder(@"D:\Archiv", folders, [], folders.Sum(f => f.Bytes), folders.Sum(f => f.FileCount), 0);
        w.Width = 1050;
        w.Height = 650;
        foreach (var (language, theme, name) in new[] {
            (UiLanguage.German, Scheme.Dark, "Start"), (UiLanguage.English, Scheme.Light, "English") })
        {
            w.Apply(new(theme, 100, language));
            w.ShowFrame(new(1, new(demo, false, true), Views.Build(demo, [], "", Order.Size, true, default), 0));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.Rows.Items.Count == folders.Length && w.Location.Text == demo.Name, "Vorschau enthält nur Beispieldaten");
            Snapshot(w.Body, name, 1, "artifacts/screenshots/start");
        }
        w.Close();
        await w.Saving;
        Console.WriteLine("Verzögertes Profil, leeres Ziel, volle Seite, wartende Updateprüfung und wiederholter Sprachwechsel geprüft.");
    }

    static async Task LanguageTests(string temp)
    {
        foreach (var name in new[] { "Platzblick.Strings", "Platzblick.Actions" })
        {
            var resources = new ResourceManager(name, typeof(MainWindow).Assembly);
            var english = resources.GetResourceSet(CultureInfo.GetCultureInfo("en"), true, false);
            foreach (DictionaryEntry item in resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!)
                Check(!string.IsNullOrWhiteSpace(english?.GetString((string)item.Key)), "Englischer Text fehlt " + item.Key);
        }

        Check(Display.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("de-AT")).Name == "de-DE" &&
            Display.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("en-GB")).Name == "en-US" &&
            Display.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("fr-FR")).Name == "en-US", "Windows-Sprache");
        await PreferencesStorage(temp);
        var settings = Path.Join(temp, "Language.txt");
        File.WriteAllLines(settings, ["Dark", "110"]);
        Check(Preferences.Read(settings) == new Preferences(Scheme.Dark, 110), "Ältere Einstellungen");
        foreach (var invalid in new[] { "", "0", "999", "-1", "Group500M" })
        {
            File.WriteAllLines(settings, ["Dark", "110", "English", "", invalid]);
            Check(Preferences.Read(settings) == new Preferences(Scheme.Dark, 110, UiLanguage.English), "Unbekannte Gruppierung ignorieren");
        }
        foreach (var size in Preferences.GroupSizes.Values)
        {
            var profile = new Preferences(Scheme.Dark, 110, UiLanguage.German, GroupBelow: size);
            Check(profile.Save(settings) && Preferences.Read(settings) == profile, "Grenzwert ohne geänderte Spalten speichern");
        }
        File.WriteAllLines(settings, ["Dark", "110", "999"]);
        Check(Preferences.Read(settings) == new Preferences(Scheme.Dark, 110), "Unbekannte Sprache");

        var root = Directory.CreateDirectory(Path.Join(temp, "Sprache")).FullName;
        var path = Path.Join(root, "Prüfung.dat");
        File.WriteAllBytes(path, new byte[1536]);
        await ParallelPreferences(root, Path.Join(temp, "Parallel.txt"));
        var window = new MainWindow(root, Prepared(settings), settings) { ShowActivated = false, Elevated = true };
        window.Show();
        await Until(() => window.Current?.Watching == true && window.Rows.Items.Count == 1, "Sprachtest");
        window.Search.Text = "Prüf";
        await Until(() => window.Count.Text == "1 Treffer", "Suche vor Sprachwechsel");
        window.Rows.SelectedIndex = 0;
        var worker = window.WorkerId;
        string? SizeText() => Child<TextBlock>(window.Rows.ItemContainerGenerator.ContainerFromIndex(0), "RowSize")?.Text;
        Check(SizeText() == "1,5 KB" && window.Bytes.Text == "1,5 KB", "Deutsche Größenangabe");
        Choose(MenuCommand(window, "Settings"));
        Press(window.EnglishLanguage);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.PageTitle.Text == "Settings" && window.DriveLabel.Text == "Drive" &&
            AutomationProperties.GetName(window.Hamburger) == "Menu" &&
            AutomationProperties.GetItemStatus(window.EnglishLanguage) == "Selected" &&
            (string)window.Zoom.Content == "110%" && window.Title == $"Platzblick {MainWindow.CurrentVersion} · Administrator", "Englische Einstellungen");
        Check(window.DarkMode.Background == window.Resources["Primary"] && await window.Saving &&
            Preferences.Read(settings) == new Preferences(Scheme.Dark, 110, UiLanguage.English), "Englisch gespeichert");
        Snapshot(window, "SettingsEnglish", 1.5);
        Press(window.Back);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.WorkerId == worker && window.Search.Text == "Prüf" && window.Count.Text == "1 match" &&
            (window.Rows.SelectedItem as Row)?.FullPath == path, "Aktive Ansicht beibehalten");
        Check(window.Bytes.Text == "1.5 KB" && SizeText() == "1.5 KB" && window.Status.Text == "Tracking changes" &&
            window.BySize.Content.ToString()!.Contains("Size"), "Englische Ansicht " + SizeText());
        Check(MenuCommand(window, "Settings").InputGestureText == "Ctrl+," && MenuCommand(window, "Exit").Header.ToString() == "Exit", "Menü");
        Check(window.PrepareRowMenu(), "Kontextmenü");
        var actions = window.Rows.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        Check(actions[^2].InputGestureText == "Del" && actions[^1].InputGestureText == "Shift+Del", "Löschkürzel");
        Choose(actions[^1]);
        await Until(() => window.ConfirmRecycle.IsEnabled, "Englische Löschvorschau");
        Check(window.ActionHint.Text.Contains("cannot be undone") && window.RecycleCaption.Text.Contains("Permanently delete"),
            "Warnung vor endgültigem Löschen");
        Press(window.CancelRecycle);
        Check(File.Exists(path) && !window.RecyclePanel.IsVisible, "Abbruch");
        Choose(MenuCommand(window, "About"));
        Check((string)window.SourceLink.Content == "Source code on GitHub" &&
            (string)window.SourceLink.ToolTip == MainWindow.SourceUrl, "Englischer Quelltextlink");
        Check((string)window.History.Content == "Release notes" && (string)window.Project.ToolTip == MainWindow.ProjectUrl &&
            MainWindow.ProjectUrl.EndsWith("/en/") && (string)window.History.ToolTip == MainWindow.NotesUrl, "Englische Projektlinks");
        Press(window.Back);
        Check(TextExtension.T("FileCount", 1234) == "1,234 files" && Display.Size(1) == "1 byte", "Zahlen");
        var tiny = ((Row)window.Rows.SelectedItem) with { Fraction = .00001 };
        string Share() => (string)new Display().Convert(tiny, typeof(string), "share", Display.Culture);
        Check(Share() == "< 0.1%", "Kleiner Anteil");
        Check(Display.Error(new IOException("Der Eintrag wurde inzwischen ersetzt. Bitte neu auswählen.")).Contains("replaced") &&
            Display.Error(new IOException("Mehrere Einträge verweisen auf dieselbe Datei. Bitte diese einzeln löschen."))
                .Contains("delete them individually") &&
            Display.Error(new UnauthorizedAccessException()) == "Access denied.", "Übersetzte Dateifehler");
        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Light, 160, UiLanguage.English));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(window, "EnglishNarrow", 2);
        window.Close();

        window = Open(Path.Join(root, "Missing"), settings);
        await Until(() => window.Status.Text.StartsWith("Folder unavailable") && window.EmptyMessage.Text == "Could not read the folder.", "Neustart Englisch");
        Check(window.EmptyMessage.ToolTip?.ToString() == window.Status.Text, "Fehlerhinweis");
        window.Start(path);
        await Until(() => window.Status.Text == "Choose a folder or drive.", "Datei als Scanziel");
        Choose(MenuCommand(window, "Settings"));
        Press(window.GermanLanguage);
        Check(window.PageTitle.Text == "Einstellungen" && window.Status.Text == "Bitte einen Ordner oder ein Laufwerk auswählen." &&
            Share() == "< 0,1 %" && TextExtension.T("FileCount", 1234) == "1.234 Dateien", "Zurück zu Deutsch");
        Press(window.EnglishLanguage);
        Press(window.SystemLanguage);
        window.Close();
        Check(await window.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 110), "Schnelle Wechsel und Schließen");
        var system = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            window = Open(root, settings);
            await Until(() => window.Count.Text == "1 file" && window.Current?.Watching == true, "Windows-Vorgabe Englisch");
            Choose(MenuCommand(window, "Settings"));
            Press(window.GermanLanguage);
            Check(window.PageTitle.Text == "Einstellungen", "Deutsch auf englischem System");
            Press(window.SystemLanguage);
        Check(window.PageTitle.Text == "Settings", "Systemvorgabe wiederherstellen");
            window.Close();
            Check(await window.Saving, "Systemvorgabe gespeichert");
        }
        finally { CultureInfo.CurrentUICulture = system; }
        Console.WriteLine("Sprachen, Einstellungen, Neustart, Suche, Auswahl, Zahlen und Fehlermeldungen geprüft.");
    }

    static async Task PreferencesStorage(string temp)
    {
        temp = Path.Join(temp, "Profile");
        var file = Path.Join(temp, "Preferences.txt");
        var light = new Preferences(Scheme.Light, 90, UiLanguage.German);
        var dark = new Preferences(Scheme.Dark, 160, UiLanguage.English);
        Check(Preferences.Read(file) == new Preferences() && light.Save(file) && Preferences.Read(file) == light, "Profildatei neu anlegen");
        File.WriteAllText(file, "Beschädigtes Profil");
        Check(Preferences.Read(file) == new Preferences() &&
            Preferences.Edit(file, p => p with { Zoom = 120 }) && Preferences.Read(file) == new Preferences(Zoom: 120),
            "Beschädigtes Profil mit Standardwerten und der gewählten Einstellung wiederherstellen");

        Check(light.Save(file), "Prüfprofil bereitstellen");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(Preferences.Read(file) == light && !dark.Save(file) && Preferences.Read(file) == light,
                "Fehlgeschlagener Dateiaustausch lässt das vorherige Profil lesbar");
            var companions = Directory.EnumerateFiles(temp).Where(path => path.StartsWith(file + ".", StringComparison.OrdinalIgnoreCase));
            Check(companions.SequenceEqual([file + ".lock"]), "Temporäre Datei nach Fehler entfernen");
        }
        string lockFile = file + ".lock";
        var attributes = File.GetAttributes(lockFile);
        try
        {
            File.SetAttributes(lockFile, attributes | FileAttributes.ReadOnly);
            Check(Preferences.Read(file) == light && !dark.Save(file), "Profil mit schreibgeschützter Sperrdatei lesen");
        }
        finally { File.SetAttributes(lockFile, attributes); }
        using (File.Open(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var other = Path.Join(temp, "AnderesProfil.txt");
            var waiting = Task.Run(() => dark.Save(file));
            Check(dark.Save(other) && Preferences.Read(other) == dark, "Unabhängiges Profil trotz Sperre speichern");
            Check(!await waiting, "Belegte Schreibsperre begrenzt abwarten");
        }
        Check(Preferences.Read(file) == light && dark.Save(file) && Preferences.Read(file) == dark,
            "Nach Freigabe der Schreibsperre erneut speichern");

        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedLight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var saved = Preferences.Read(file);
                started.TrySetResult();
                Check(saved == light || saved == dark, "Gleichzeitige Leser sehen nur vollständige Profile");
                if (saved == light) observedLight.TrySetResult();
                await Task.Delay(1);
            }
        });
        try
        {
            await started.Task.WaitAsync(Limit);
            Check(await Task.Run(() => light.Save(file)), "Speichern während paralleler Leser");
            await observedLight.Task.WaitAsync(Limit);
            await Task.Run(() =>
            {
                for (int i = 0; i < 50; i++)
                    Check((i % 2 == 0 ? light : dark).Save(file), "Speichern während paralleler Leser");
            });
        }
        finally
        {
            stop.Cancel();
            await reader;
        }
        Check(Preferences.Read(file) == dark, "Letzter gespeicherter Stand nach parallelen Lesezugriffen");
    }

    static async Task ParallelPreferences(string root, string settings)
    {
        File.WriteAllLines(settings, ["Dark", "110"]);
        var first = Open(root, settings);
        var second = Open(root, settings);
        await Until(() => first.Current?.Watching == true && second.Current?.Watching == true, "Zwei Fenster mit demselben Altprofil");
        Choose(MenuCommand(first, "Settings"));
        Choose(MenuCommand(second, "Settings"));
        Press(first.EnglishLanguage);
        Press(second.Larger);
        Press(first.LightMode);
        Press(second.Group10M);
        Check(first.PageTitle.Text == "Settings" && first.LightMode.Background == first.Resources["Primary"] &&
            second.Scale.ScaleX == 1.2, "Sofortige Wirkung der drei Einstellungen");
        var both = await Task.WhenAll(first.Saving, second.Saving);
        Check(both.All(saved => saved) && Preferences.Read(settings) == new Preferences(Scheme.Light, 120, UiLanguage.English, GroupBelow: 10 << 20),
            "Parallele Änderungen von Sprache, Zoom, Gruppierung und Design zusammenführen");

        Press(second.DarkMode);
        Check(await second.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 120, UiLanguage.English, GroupBelow: 10 << 20),
            "Erneute Auswahl des im Fenster angezeigten Designs als letzte Änderung speichern");
        string original = File.ReadAllText(settings);
        using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Press(first.GermanLanguage);
            Check(!await first.Saving && first.PageTitle.Text == "Einstellungen", "Sprachwechsel trotz gesperrtem Profil");
            await Until(() => first.Status.Text == TextExtension.T("SaveError"), "Sichtbarer Speicherfehler");
        }
        Check(File.ReadAllText(settings) == original, "Gesperrtes Profil bleibt erhalten");

        Press(second.Larger);
        Check(await second.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 130, UiLanguage.English, GroupBelow: 10 << 20),
            "Anderes Fenster nach Freigabe speichern");
        Press(first.GermanLanguage);
        first.Close();
        second.Close();
        Check(await first.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 130, UiLanguage.German, GroupBelow: 10 << 20),
            "Gleiche Auswahl nach Speicherfehler wiederholen und sofort schließen");

        var reopened = Open(root, settings);
        await Until(() => reopened.Current?.Watching == true, "Gemeinsames Profil nach Neustart");
        Choose(MenuCommand(reopened, "Settings"));
        Check(reopened.PageTitle.Text == "Einstellungen" &&
            AutomationProperties.GetItemStatus(reopened.GermanLanguage) == TextExtension.T("Selected") &&
            AutomationProperties.GetItemStatus(reopened.Group10M) == TextExtension.T("Selected") &&
            reopened.DarkMode.Background == reopened.Resources["Primary"] && (string)reopened.Zoom.Content == "130 %",
            "Neustart übernimmt alle gespeicherten Felder");
        reopened.Close();
    }
}
