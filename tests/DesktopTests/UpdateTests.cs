using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;

static partial class Program
{
    static FakeUpdates Prepared(string settings)
    {
        Check(UpdateSettings.Edit(settings, _ => new(MainWindow.CurrentVersion, false)), "Testprofil");
        return new();
    }

    sealed class FakeUpdates : IUpdateClient
    {
        internal int Checks, Installs;
        internal Func<CancellationToken, Task<Version?>> Check = _ => Task.FromResult<Version?>(null);
        internal Func<IProgress<int>, CancellationToken, Task> Install = (_, _) => Task.CompletedTask;
        internal string? Path;
        internal Version? Version;

        public Task<Version?> CheckAsync(CancellationToken token)
        {
            Checks++;
            return Check(token);
        }

        public Task InstallAsync(Version version, string scanPath, IProgress<int> progress, CancellationToken token)
        {
            Installs++;
            Path = scanPath;
            Version = version;
            return Install(progress, token);
        }
    }

    static async Task AdministratorStartup(string temp)
    {
        string start = Directory.CreateDirectory(Path.Join(temp, "Änderung und Ziel")).FullName;
        var settings = Path.Join(temp, "Rechte.txt");
        File.WriteAllText(settings + ".updates.json", """{"Automatic":false,"Seen":"0.4.0"}""");
        var client = new FakeUpdates();
        int requests = 0;
        Action<ProcessStartInfo> launch = _ => throw new System.ComponentModel.Win32Exception(1223);
        MainWindow Create(bool admin = false) => new(start, client, settings)
        {
            Elevated = admin, ShowActivated = false,
            StartupTimeout = TimeSpan.FromSeconds(4),
            Launch = info =>
            {
                Interlocked.Increment(ref requests);
                Check(info.Verb == "runas" && info.ArgumentList is [var path, "--ready", _] && path == start, "Startziel");
                launch(info);
            }
        };
        async Task Ready(MainWindow window)
        {
            await Until(() => window.AlwaysAdmin.IsEnabled && window.Current?.Scanning == false &&
                window.Body.IsEnabled, "Benutzbarer Start");
            Check(window.Current!.Root.Name == start, "Scanpfad erhalten");
        }
        async Task ReadyAfterCancellation(MainWindow window)
        {
            // Der Abbruchhinweis kann bereits vor dem Ende eines langsamen Scans ablaufen.
            await Until(() => window.IsVisible && window.Body.IsEnabled &&
                window.Status.Text == TextExtension.T("Cancelled"), "Abbruchhinweis im normalen Fenster");
            await Ready(window);
        }
        async Task Set(MainWindow window, bool value)
        {
            Choose(MenuCommand(window, "Settings"));
            window.AlwaysAdmin.IsChecked = value;
            window.AlwaysAdmin.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Until(() => window.AlwaysAdmin.IsEnabled, "Einstellung gespeichert");
            Check(UpdateSettings.Read(settings).AlwaysAdmin == value && requests <= 2, "Administratoroption");
        }
        var normal = Create();
        normal.Show();
        await Ready(normal);
        Check(requests == 0 && normal.WhatsNew.IsVisible && normal.AlwaysAdmin.IsChecked == false, "Altprofil");
        Press(normal.Continue);
        await Set(normal, true);
        Check(requests == 0 && !UpdateSettings.Read(settings).Automatic, "Änderung erst beim Start");
        normal.Close();

        normal = Create();
        normal.Show();
        await ReadyAfterCancellation(normal);
        Check(normal.IsVisible && !normal.AdminProgress.IsVisible && requests == 1 &&
            !normal.Details.IsVisible && normal.AlwaysAdmin.IsChecked == true, "UAC abgelehnt und normal fortgesetzt");
        normal.Close();

        UpdateSettings.Edit(settings, s => s with { Seen = new Version(0, 4, 0) });
        var request = new TaskCompletionSource<ProcessStartInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        launch = info => request.SetResult(info);
        normal = Create();
        normal.Show();
        var command = await request.Task.WaitAsync(Limit);
        KeyDown(normal, Key.F5);
        Check(normal.Current == null && normal.WorkerId == null && !normal.Body.IsEnabled && normal.AdminProgress.IsVisible &&
            UpdateSettings.Read(settings).Seen == new Version(0, 4, 0), "Keine doppelte Arbeit");
        var elevated = Create(true);
        elevated.ConfirmStartup(Guid.ParseExact(command.ArgumentList[2], "N"));
        elevated.Show();
        await Ready(elevated);
        await Until(() => !normal.IsVisible, "Automatische Übergabe");
        Check(elevated.WhatsNew.IsVisible && elevated.AlwaysAdmin.IsChecked == true &&
            requests == 2 && client.Checks == 0, "Erhöht, keine Schleife, Hinweise erst im Zielfenster");
        Press(elevated.Continue);
        await Set(elevated, false);
        elevated.Close();

        launch = _ => throw new System.ComponentModel.Win32Exception(1223);
        var id = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, MainWindow.SignalName(id));
        normal = Create();
        normal.ConfirmStartup(id, update: true, resumeAdmin: true);
        normal.Show();
        await ReadyAfterCancellation(normal);
        Check(ready.WaitOne(0) && requests == 3 && !UpdateSettings.Read(settings).AlwaysAdmin &&
            normal.AlwaysAdmin.IsChecked == false, "Erhöhter Neustart nach Update, Abbruch, keine dauerhafte Änderung");
        normal.Close();
        normal = Create();
        normal.Show();
        await Ready(normal);
        Check(requests == 3 && normal.AlwaysAdmin.IsChecked == false, "Wieder normal");
        normal.Close();

        File.WriteAllText(settings + ".updates.json", "{");
        normal = Create();
        normal.Show();
        await Ready(normal);
        Check(requests == 3 && client.Checks == 0 && normal.AlwaysAdmin.IsChecked == false, "Defektes Profil");
        normal.Close();
        Console.WriteLine("Administratorstart, Altprofil, UAC-Abbruch, Übergabe, Rückkehr und Neustart geprüft.");
    }

    static async Task NewsPreferences(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Versionshinweise")).FullName;
        var settings = Path.Join(temp, "Neuigkeiten.txt");
        var old = new Version(0, 3, 0);
        var client = new FakeUpdates();
        Check(new Preferences(Scheme.Dark, 100, UiLanguage.German).Save(settings), "Profil für Versionshinweise");
        File.WriteAllText(settings + ".updates.json", """{"Seen":"0.3.0","Automatic":false}""");

        async Task<MainWindow> Start()
        {
            var window = new MainWindow(root, client, settings) { ShowActivated = false };
            window.Show();
            await Until(() => window.ShowNews.IsEnabled && window.Current?.Scanning == false, "Neuigkeiten geladen");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            return window;
        }
        static void Space(Control item)
        {
            item.Focus();
            foreach (var key in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item), 0, Key.Space)
                    { RoutedEvent = key });
        }

        var w = await Start();
        Check(w.WhatsNew.IsVisible && w.HideNews.IsChecked == false && w.ShowNews.IsChecked == true,
            "Ältere Profile zeigen nach Updates weiterhin Änderungen");
        Snapshot(w, "NeuDunkel");
        using (File.Open(settings + ".updates.json", FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Space(w.HideNews);
            await Until(() => w.HideNews.IsEnabled && w.Status.Text.Contains("gespeichert"), "Schreibfehler sichtbar");
            Check(!await w.Saving && w.HideNews.IsChecked == false && !UpdateSettings.Read(settings).HideNews,
                "Fehlgeschlagene Änderung zurückgenommen");
        }
        Space(w.HideNews);
        await Until(() => w.HideNews.IsEnabled && w.HideNews.IsChecked == true, "Künftige Neuigkeiten ausgeblendet");
        Check(await w.Saving && UpdateSettings.Read(settings).HideNews, "Auswahl gespeichert");
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        w.Apply(new(Scheme.Dark, 160, UiLanguage.German));
        w.UpdateLayout();
        w.ContinueNews.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var pos = w.ContinueNews.TranslatePoint(new Point(), w.PageScroll);
        Check(pos.X >= 0 && pos.Y >= 0 && pos.X + w.ContinueNews.ActualWidth <= w.PageScroll.ViewportWidth + 1 &&
            pos.Y + w.ContinueNews.ActualHeight <= w.PageScroll.ViewportHeight + 1, "Untere Schaltfläche erreichbar");
        Snapshot(w, "NeuSchmal", 1.6);
        Space(w.ContinueNews);
        Check(w.Browser.IsVisible && !w.Details.IsVisible, "Unten per Leertaste zur Übersicht");
        w.Close();

        Check(UpdateSettings.Edit(settings, s => s with { Seen = old }), "Nächstes Update simulieren");
        w = await Start();
        Check(w.Browser.IsVisible && !w.Details.IsVisible && UpdateSettings.Read(settings).Seen == MainWindow.CurrentVersion,
            "Ausgeblendete Versionshinweise nicht nachholen");
        Choose(MenuCommand(w, "Settings"));
        w.UpdateLayout();
        w.PageScroll.ScrollToBottom();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.ShowNews.IsVisible && w.ShowNews.IsChecked == false && w.AutomaticUpdates.IsChecked == false,
            "Einstellungen für Versionshinweise und Updateprüfung");
        Snapshot(w, "NeuEinstellung");
        Space(w.ShowNews);
        w.Close();
        Check(await w.Saving && UpdateSettings.Read(settings) is { HideNews: false, Automatic: false },
            "Wiedereinschalten beim Schließen gespeichert");
        w = await Start();
        Check(!w.Details.IsVisible, "Keine nachträgliche Anzeige derselben Version");
        w.Close();
        Check(UpdateSettings.Edit(settings, s => s with { Seen = old }), "Weiteres Update simulieren");
        w = await Start();
        Check(w.WhatsNew.IsVisible && client.Checks == 0, "Nächstes Update zeigt Änderungen ohne Updateprüfung");
        Press(w.ContinueNews);
        Check(w.Browser.IsVisible, "Unten per Klick zur Übersicht");
        w.Close();
    }

    static async Task Updates(string temp)
    {
        await NewsPreferences(temp);
        await AdministratorStartup(temp);
        var root = Directory.CreateDirectory(Path.Join(temp, "Aktualisierung")).FullName;
        var path = Directory.CreateDirectory(Path.Join(root, "Neues Ziel")).FullName;
        File.WriteAllBytes(Path.Join(path, "Daten"), [1, 2]);
        var subfolder = Directory.CreateDirectory(Path.Join(path, "Ordner")).FullName;
        File.WriteAllBytes(Path.Join(subfolder, "Notiz"), []);
        var settings = Path.Join(temp, "Start.txt");
        var client = new FakeUpdates();
        var next = new Version(MainWindow.CurrentVersion.Major + 1, 0, 0);
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("Platzblick.releases.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var release = catalog.RootElement.EnumerateArray()
            .Single(r => r.GetProperty("version").GetString() == MainWindow.CurrentVersion.ToString());
        var firstChange = release.GetProperty("changes")[0];
        void CheckHeadings(MainWindow window, string lang, string heading)
        {
            window.UpdateLayout();
            double Top(FrameworkElement element) => element.TranslatePoint(new Point(), window.WhatsNew).Y;
            Check(window.NewsHeading.IsVisible && window.NewsHeading.Text == heading &&
                window.NewsTitle.Text == release.GetProperty("title").GetProperty(lang).GetString() &&
                window.NewsHeading.FontSize > window.NewsTitle.FontSize &&
                Top(window.NewsHeading) + window.NewsHeading.ActualHeight <= Top(window.NewsTitle) &&
                Top(window.NewsTitle) + window.NewsTitle.ActualHeight <= Top(window.NewsChanges),
                "Hauptüberschrift, Versionstitel und Inhalt");
            foreach (var button in new[] { window.Continue, window.ContinueNews })
                Check(button.IsVisible && button.IsTabStop && AutomationProperties.GetName(button) == TextExtension.T("Continue") &&
                    Child<StackPanel>(button, "") is { Children.Count: 2 } content &&
                    content.Children[0] is TextBlock caption && caption.Text == TextExtension.T("Continue") &&
                    content.Children[1] is TextBlock { Text: "\uE72A" }, "Zur Übersicht mit Vorwärtspfeil " + lang);
            Check(Top(window.HideNews) > Top(window.NewsLink) + window.NewsLink.ActualHeight &&
                Top(window.ContinueNews) > Top(window.HideNews) + window.HideNews.ActualHeight &&
                AutomationProperties.GetName(window.HideNews) == TextExtension.T("HideNews") &&
                AutomationProperties.GetName(window.ShowNews) == TextExtension.T("ShowNews"), "Option und Abstand " + lang);
            string[] changes = release.GetProperty("changes").EnumerateArray()
                .Select(change => change.GetProperty(lang == "id" ? "id-ID" : lang).GetString()!).ToArray();
            Check(window.NewsChanges.Text == string.Join("\n\n", changes.Take(3)) && window.NewsLink.IsVisible,
                "Kurzansicht mit bis zu drei Änderungen und Link auf alle Hinweise");
        }
        ProcessStartInfo? launched = null;
        var standard = new FakeUpdates();
        MainWindow Start(bool elevated = false)
        {
            var w = new MainWindow(root, client, settings)
            {
                Elevated = elevated, ShowActivated = false, Launch = command => launched = command,
                InstallAsUser = standard.InstallAsync
            };
            w.Show();
            return w;
        }
        static async Task Ready(MainWindow w) =>
            await Until(() => w.AutomaticUpdates.IsEnabled && w.Current?.Watching == true &&
                !w.Current.Scanning && w.Current.Root.Bytes == 2, "Scan und Startseite");

        var local = Path.Join(temp, "Eigenbau.txt");
        Check(Preferences.DefaultFile(true) != Preferences.DefaultFile(false), "Getrennte Einstellungen");
        Check(UpdateSettings.Edit(local, _ => new(null, true, default, next)), "Vorgemerkte offizielle Version");
        var selfBuilt = new MainWindow(root, null, local) { ShowActivated = false };
        selfBuilt.Show();
        await Until(() => selfBuilt.Welcome.IsVisible && selfBuilt.Current?.Watching == true, "Einführung im Eigenbau");
        Press(selfBuilt.Continue);
        Check(!selfBuilt.UpdateBar.IsVisible, "Kein offizielles Update im Eigenbau");
        Choose(MenuCommand(selfBuilt, "Settings"));
        Check(selfBuilt.Settings.IsVisible && !selfBuilt.AutomaticUpdates.IsVisible, "Update-Einstellung im Eigenbau");
        selfBuilt.Close();
        await selfBuilt.Saving;

        var first = Start();
        var second = Start();
        await Ready(first);
        await Ready(second);
        await Until(() => client.Checks > 0, "Automatische Prüfung");
        Check(client.Checks == 1 && first.Welcome.IsVisible != second.Welcome.IsVisible &&
            !first.WhatsNew.IsVisible && !second.WhatsNew.IsVisible, "Parallelstart");
        var w = first.Welcome.IsVisible ? first : second;
        Snapshot(w, "Willkommen");
        Check(KeyDown(w, Key.Escape) && w.Browser.IsVisible && w.Rows.Items.Count == 1, "Esc nach Einführung");
        Check(AutomationProperties.GetName(w.Restart) == "Aktualisieren" && w.Restart.ToolTip.ToString() == "Aktualisieren (F5)" &&
            w.Restart.Content == w.RestartIcon && w.Restart.ActualWidth < 50, "Symbol und Tooltip");
        w.Start(root);
        Check(AutomationProperties.GetName(w.Restart) == "Anhalten" && w.Restart.ToolTip.ToString() == "Anhalten (Esc)", "Stoppsymbol");
        first.Close();
        second.Close();
        await Task.WhenAll(first.Saving, second.Saving);

        w = Start();
        await Ready(w);
        Check(!w.Details.IsVisible && client.Checks == 1, "Erneuter Start");
        w.Close();
        settings = Path.Join(temp, "Alt.txt");
        Check(new Preferences(Scheme.Dark, 160, UiLanguage.English).Save(settings), "Altbestand");
        w = Start(true);
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await Ready(w);
        await Until(() => client.Checks == 2 && MenuCommand(w, "CheckUpdates").IsEnabled, "Tägliche Suche auch als Administrator");
        Check(w.WhatsNew.IsVisible && !w.Welcome.IsVisible && w.NewsChanges.Text.Contains(firstChange.GetProperty("en").GetString()!) &&
            w.PageTitle.Text.Contains(MainWindow.CurrentVersion.ToString()) && client.Checks == 2, "Bestand und Administratorstart");
        CheckHeadings(w, "en", "What’s new in this version");
        Snapshot(w, "WhatsNewNarrow", 1.5);
        Press(w.NewsLink);
        await Until(() => launched != null, "Versionslink");
        Check(launched!.FileName == "https://platzblick.uwe.co/en/releases/#v" + MainWindow.CurrentVersion, "Englischer Link");
        w.Apply(new(Scheme.Dark, 160, UiLanguage.French));
        w.UpdateLayout();
        CheckHeadings(w, "fr", "Nouveautés de cette version");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("fr").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/fr/versions/#v" + MainWindow.CurrentVersion, "Nouveautés en français");
        Snapshot(w, "WhatsNewFrench", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Spanish));
        w.UpdateLayout();
        CheckHeadings(w, "es", "Novedades de esta versión");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("es").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/es/versiones/#v" + MainWindow.CurrentVersion, "Novedades en español");
        Snapshot(w, "WhatsNewSpanish", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.PortugueseBR));
        w.UpdateLayout();
        CheckHeadings(w, "pt", "Novidades desta versão");
        Check(MainWindow.NotesUrl == "https://platzblick.uwe.co/pt/versoes/#v" + MainWindow.CurrentVersion, "Versões em português");
        Snapshot(w, "WhatsNewPortuguese", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Italian));
        w.UpdateLayout();
        CheckHeadings(w, "it", "Novità di questa versione");
        Check(MainWindow.NotesUrl == "https://platzblick.uwe.co/it/versioni/#v" + MainWindow.CurrentVersion, "Versioni in italiano");
        Snapshot(w, "WhatsNewItalian", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Dutch));
        w.UpdateLayout();
        CheckHeadings(w, "nl", "Nieuw in deze versie");
        Check(MainWindow.NotesUrl == "https://platzblick.uwe.co/nl/versies/#v" + MainWindow.CurrentVersion, "Versies in het Nederlands");
        Snapshot(w, "WhatsNewDutch", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Polish));
        w.UpdateLayout();
        CheckHeadings(w, "pl", "Nowości w tej wersji");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("pl").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/pl/wersje/#v" + MainWindow.CurrentVersion, "Polnische Versionshinweise");
        Snapshot(w, "WhatsNewPolish", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Ukrainian));
        w.UpdateLayout();
        CheckHeadings(w, "uk", "Що нового в цій версії");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("uk").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/uk/versii/#v" + MainWindow.CurrentVersion, "Ukrainische Versionshinweise");
        Snapshot(w, "WhatsNewUkrainian", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Turkish));
        w.UpdateLayout();
        CheckHeadings(w, "tr", "Bu sürümdeki yenilikler");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("tr").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/tr/surumler/#v" + MainWindow.CurrentVersion, "Türkische Versionshinweise");
        Snapshot(w, "WhatsNewTurkish", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Swedish));
        w.UpdateLayout();
        CheckHeadings(w, "sv", "Nyheter i den här versionen");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("sv").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/sv/versioner/#v" + MainWindow.CurrentVersion, "Schwedische Versionshinweise");
        Snapshot(w, "WhatsNewSwedish", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Romanian));
        w.UpdateLayout();
        CheckHeadings(w, "ro", "Noutăți în această versiune");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("ro").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/ro/versiuni/#v" + MainWindow.CurrentVersion, "Rumänische Versionshinweise");
        Snapshot(w, "WhatsNewRomanian", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Czech));
        w.UpdateLayout();
        CheckHeadings(w, "cs", "Novinky v této verzi");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("cs").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/cs/verze/#v" + MainWindow.CurrentVersion, "Tschechische Versionshinweise");
        Snapshot(w, "WhatsNewCzech", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Greek));
        w.UpdateLayout();
        CheckHeadings(w, "el", "Τι νέο υπάρχει σε αυτήν την έκδοση");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("el").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/el/ekdoseis/#v" + MainWindow.CurrentVersion, "Griechische Versionshinweise");
        Snapshot(w, "WhatsNewGreek", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Malay));
        w.UpdateLayout();
        CheckHeadings(w, "ms", "Yang baharu dalam versi ini");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("ms").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/ms/sejarah-versi/#v" + MainWindow.CurrentVersion, "Malaiische Versionshinweise");
        Snapshot(w, "WhatsNewMalay", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Thai));
        w.UpdateLayout();
        CheckHeadings(w, "th", "มีอะไรใหม่ในเวอร์ชันนี้");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("th").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/th/history/#v" + MainWindow.CurrentVersion, "Thailändische Versionshinweise");
        Snapshot(w, "WhatsNewThai", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.SimpChinese));
        w.UpdateLayout();
        CheckHeadings(w, "zh-hans", "此版本的新功能");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("zh-hans").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/zh-hans/history/#v" + MainWindow.CurrentVersion, "Vereinfachte chinesische Versionshinweise");
        Snapshot(w, "WhatsNewSimpChinese", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Korean));
        w.UpdateLayout();
        CheckHeadings(w, "ko", "이 버전의 새로운 기능");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("ko").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/ko/history/#v" + MainWindow.CurrentVersion, "Koreanische Versionshinweise");
        Snapshot(w, "WhatsNewKorean", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.TradChinese));
        w.UpdateLayout();
        CheckHeadings(w, "zh-hant", "此版本的新功能");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("zh-hant").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/zh-hant/history/#v" + MainWindow.CurrentVersion, "Versionshinweise auf traditionellem Chinesisch");
        Snapshot(w, "WhatsNewTradChinese", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Arabic));
        w.UpdateLayout();
        CheckHeadings(w, "ar", "الجديد في هذا الإصدار");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("ar").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/ar/history/#v" + MainWindow.CurrentVersion, "Versionshinweise auf Arabisch");
        Snapshot(w, "WhatsNewArabic", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Hebrew));
        w.UpdateLayout();
        CheckHeadings(w, "he", "מה חדש בגרסה זו");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("he").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/he/history/#v" + MainWindow.CurrentVersion, "Versionshinweise auf Hebräisch");
        Snapshot(w, "WhatsNewHebrew", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Japanese));
        w.UpdateLayout();
        CheckHeadings(w, "ja", "このバージョンの新機能");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("ja").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/ja/history/#v" + MainWindow.CurrentVersion, "Japanische Versionshinweise");
        Snapshot(w, "WhatsNewJapanese", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Vietnamese));
        w.UpdateLayout();
        CheckHeadings(w, "vi", "Điểm mới trong phiên bản này");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("vi").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/vi/lich-su-phien-ban/#v" + MainWindow.CurrentVersion, "Vietnamesische Versionshinweise");
        Snapshot(w, "WhatsNewVietnamese", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Indonesian));
        w.UpdateLayout();
        CheckHeadings(w, "id", "Yang baru di versi ini");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("id-ID").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/id/versi/#v" + MainWindow.CurrentVersion, "Indonesische Versionshinweise");
        Snapshot(w, "WhatsNewIndonesian", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.Russian));
        w.UpdateLayout();
        CheckHeadings(w, "ru", "Что нового в этой версии");
        Check(w.NewsChanges.Text.Contains(firstChange.GetProperty("ru").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/ru/istoriya-versiy/#v" + MainWindow.CurrentVersion, "Russische Versionshinweise");
        Snapshot(w, "WhatsNewRussian", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        Press(w.Continue);
        client.Check = _ => Task.FromResult<Version?>(next);
        Choose(MenuCommand(w, "CheckUpdates"));
        await Until(() => w.InstallUpdate.IsVisible && w.InstallUpdate.ToolTip.ToString()!.Contains("administrator") && w.InstallUpdate.IsEnabled, "Erhöhter Hinweis");
        Check(w.InstallUpdate.IsVisible && client.Installs == 0 && standard.Installs == 0, "Angebot ohne Installation");
        Snapshot(w, "AdminUpdate", 1.5);
        var selectedLanguage = new Preferences(Scheme.Dark, 160, UiLanguage.English);
        foreach (var language in new[] { UiLanguage.German, UiLanguage.Italian, UiLanguage.Dutch, UiLanguage.Polish, UiLanguage.Ukrainian, UiLanguage.Turkish, UiLanguage.Russian, UiLanguage.Swedish, UiLanguage.Czech, UiLanguage.Romanian, UiLanguage.Greek, UiLanguage.Indonesian, UiLanguage.Malay, UiLanguage.Vietnamese, UiLanguage.Thai, UiLanguage.Japanese, UiLanguage.Korean, UiLanguage.SimpChinese, UiLanguage.TradChinese, UiLanguage.Arabic, UiLanguage.Hebrew, UiLanguage.English })
        {
            w.Apply(selectedLanguage with { Language = language });
            w.Body.UpdateLayout();
            Check(w.Search.ActualWidth > 80 && w.Rows.ActualHeight >= 45 &&
                w.UpdateText.Text.Contains(next.ToString()) && w.UpdateText.ToolTip?.ToString() == TextExtension.T("UpdateAvailable", next),
                $"Angebot bei 160 % · {language}, Suche {w.Search.ActualWidth:F0}, Liste {w.Rows.ActualHeight:F0}");
            Snapshot(w, "AdminUpdate" + language, 1.5);
            w.Search.Text = "Ziel";
            w.Body.UpdateLayout();
            Check(w.Rows.ActualHeight > 30 && w.Search.ActualWidth > 100 && w.Kinds.IsVisible,
                $"Filter und Angebot bei 160 % · {language}, Liste {w.Rows.ActualHeight:F0}");
            w.Search.Clear();
        }
        Check(w.Rows.ActualHeight > 30, "Erhöhtes Angebot lässt Platz für die Liste");
        standard.Install = (_, _) => Task.FromException(new IOException());
        Press(w.InstallUpdate);
        await Until(() => w.InstallUpdate.IsEnabled && w.UpdateText.Text.Contains("failed"), "Helfer nicht verfügbar");
        standard.Install = async (progress, token) => { progress.Report(42); await Task.Delay(-1, token); };
        Press(w.InstallUpdate);
        Press(w.InstallUpdate);
        await Until(() => w.UpdateText.Text.Contains("42%"), "Fortschritt vom Helfer");
        Press(w.DismissUpdate);
        await Until(() => w.InstallUpdate.IsEnabled && w.UpdateText.Text.Contains("cancelled"), "Helfer abgebrochen");
        standard.Install = (_, _) => Task.CompletedTask;
        Press(w.InstallUpdate);
        await Until(() => !w.IsVisible, "Übernahme nach erfolgreicher Installation");
        Check(standard.Installs == 3 && client.Installs == 0 && standard.Path == root && standard.Version == next,
            "Installation ausschließlich über normalen Prozess");
        Check(await w.Saving, "Prüfung gespeichert");

        UpdateSettings.Edit(settings, s => s with { Seen = new Version(0, 3, 0) });
        new Preferences(Scheme.Light, 90, UiLanguage.German).Save(settings);
        w = Start();
        await Ready(w);
        Check(w.WhatsNew.IsVisible && w.NewsChanges.Text.Contains(firstChange.GetProperty("de").GetString()!) &&
            MainWindow.NotesUrl == "https://platzblick.uwe.co/de/versionen/#v" + MainWindow.CurrentVersion, "Neue Version");
        CheckHeadings(w, "de", "Neu in dieser Version");
        Snapshot(w, "Neu");
        Press(w.Continue);
        Check(w.InstallUpdate.IsVisible && client.Checks == 3, "Gespeichertes Angebot");
        Choose(MenuCommand(w, "Settings"));
        w.AutomaticUpdates.IsChecked = false;
        w.AutomaticUpdates.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(await w.Saving, "Abschalten gespeichert");
        w.Close();

        UpdateSettings.Edit(settings, s => s with { Seen = next, Checked = default, Available = null });
        w = Start();
        await Ready(w);
        Check(w.AutomaticUpdates.IsChecked == false && w.Browser.IsVisible && client.Checks == 3, "Älterer Build und abgeschaltete Prüfung");
        foreach (var response in new Version?[] { null, new(0, 1, 0), MainWindow.CurrentVersion })
        {
            client.Check = _ => Task.FromResult(response);
            Choose(MenuCommand(w, "CheckUpdates"));
            await Until(() => w.UpdateText.Text == "Platzblick ist aktuell." && MenuCommand(w, "CheckUpdates").IsEnabled, "Kein Update");
            Press(w.DismissUpdate);
            Check(!w.UpdateBar.IsVisible, "Hinweis geschlossen");
        }
        foreach (var error in new Exception[] { new IOException(), new TaskCanceledException(), new InvalidDataException() })
        {
            client.Check = _ => Task.FromException<Version?>(error);
            Choose(MenuCommand(w, "CheckUpdates"));
            Check(w.UpdateText.Text.Contains("nicht geprüft") && !w.InstallUpdate.IsVisible, "Fehlgeschlagene Prüfung");
        }
        var checks = client.Checks;
        client.Check = async token => { await Task.Delay(-1, token); return null; };
        Choose(MenuCommand(w, "CheckUpdates"));
        Choose(MenuCommand(w, "CheckUpdates"));
        Check(client.Checks == checks + 1 && w.UpdateText.Text.Contains("Suche"), "Laufende Prüfung");
        Press(w.DismissUpdate);
        await Until(() => !w.UpdateBar.IsVisible && MenuCommand(w, "CheckUpdates").IsEnabled, "Prüfung abgebrochen");

        client.Check = _ => Task.FromResult<Version?>(next);
        Choose(MenuCommand(w, "CheckUpdates"));
        await Until(() => w.InstallUpdate.IsVisible && w.InstallUpdate.IsEnabled, "Angebot nach Fehler");
        w.Start(path);
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        w.Apply(new(Scheme.Light, 160, UiLanguage.German));
        await Ready(w);
        Check(w.Rows.ActualHeight > 30 && w.UpdateText.ActualWidth > 60, "Deutscher Hinweis bei 160 %");
        Snapshot(w, "UpdateSchmal", 1.5);
        w.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.UpdateText.Text.Contains(next.ToString()) && w.InstallUpdate.IsVisible && client.Installs == 0 &&
            w.Rows.ActualHeight > 30 && w.UpdateText.ActualWidth > 60, "Hinweis nach Zielwechsel");
        Snapshot(w, "UpdateNarrow", 1.5);
        w.Rows.SelectedIndex = 0;
        KeyDown(w.Rows, Key.Delete);
        await Until(() => w.ConfirmRecycle.IsEnabled, "Löschvorschau");
        Press(w.InstallUpdate);
        Check(!w.UpdateBar.IsVisible && client.Installs == 0, "Keine Installation bei Löschvorschau");
        Press(w.CancelRecycle);
        client.Install = async (progress, token) => { progress.Report(42); await Task.Delay(-1, token); };
        Press(w.InstallUpdate);
        Press(w.InstallUpdate);
        await Until(() => w.UpdateText.Text.Contains("42%"), "Fortschritt");
        w.Close();
        w.Start(root);
        KeyDown(w.Rows, Key.Delete);
        Check(w.IsVisible && !w.RecyclePanel.IsVisible && client.Installs == 1 && w.Location.Text == path, "Aktiver Download");
        Check(w.Rows.IsEnabled && w.Search.IsEnabled && !w.Drives.IsEnabled && !w.Choose.IsEnabled &&
            !w.Restart.IsEnabled && !w.Up.IsEnabled && !w.Hamburger.IsEnabled, "Verfügbare Befehle im Download");
        Press(w.ByName);
        await Until(() => w.Rows.Items.Count == 2 && w.ByName.Content.ToString()!.Contains("↑") &&
            ((Platzblick.Core.Row)w.Rows.Items[0]).Name == "Daten", "Sortierung");
        w.Toggle((Platzblick.Core.Row)w.Rows.Items[1]);
        await Until(() => w.Rows.Items.Count == 3, "Aufklappen im Download");
        w.Search.Text = "Notiz";
        await Until(() => w.Rows.Items.Count == 1 && ((Platzblick.Core.Row)w.Rows.Items[0]).Name == "Notiz", "Suche im Download");
        w.Search.Clear();
        await Until(() => w.Rows.Items.Count == 3, "Zurück zur Liste");
        Press(w.DismissUpdate);
        await Until(() => w.UpdateText.Text.Contains("cancelled") && w.InstallUpdate.IsEnabled, "Download abgebrochen");
        client.Install = (_, _) => Task.FromException(new IOException());
        Press(w.InstallUpdate);
        await Until(() => w.UpdateText.Text.Contains("failed") && w.Browser.IsEnabled, "Fehler und Wiederholung");
        w.Apply(new(Scheme.Light, 160, UiLanguage.German));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(w, "UpdateFehlerSchmal", 1.5);
        Check(w.Rows.ActualHeight > 30, "Zeile nach fehlgeschlagenem Update");
        w.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        var restart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Install = (progress, _) => { progress.Report(100); return restart.Task; };
        Press(w.InstallUpdate);
        await Until(() => !w.DismissUpdate.IsEnabled && w.UpdateText.Text.Contains("Installing"), "Installation");
        restart.SetResult();
        await Until(() => !w.IsVisible, "Neustart");
        Check(client.Path == path && client.Version == next && client.Installs == 3 && File.Exists(Path.Join(path, "Daten")),
            "Version, Ziel und Bestand");

        settings = Path.Join(temp, "Automatisch.txt");
        UpdateSettings.Edit(settings, _ => new(MainWindow.CurrentVersion, true, DateTime.UtcNow.AddDays(-2)));
        checks = client.Checks;
        w = Start();
        await Ready(w);
        await Until(() => w.InstallUpdate.IsEnabled && w.InstallUpdate.IsVisible, "Automatische Prüfung nach einem Tag");
        Check(client.Checks == checks + 1 && client.Installs == 3, "Keine automatische Installation");
        w.Close();

        settings = Path.Join(temp, "Blockiert", "Profil.txt");
        File.WriteAllText(Path.GetDirectoryName(settings)!, "X");
        w = Start();
        await Ready(w);
        Check(!await w.Saving && w.Welcome.IsVisible && w.Status.Text.Contains("gespeichert"), "Schreibfehler und weiterlaufender Scan");
        Press(w.Continue);
        Choose(MenuCommand(w, "Settings"));
        w.AlwaysAdmin.IsChecked = true;
        w.AlwaysAdmin.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await Until(() => w.AlwaysAdmin.IsEnabled && w.AlwaysAdmin.IsChecked == false, "Keine falsche Bestätigung bei Schreibfehler");
        w.Close();
        Console.WriteLine("Einführung, Versionshinweise, Prüfung, Abbruch, Neuversuch und simulierte Installation geprüft.");
    }
}
