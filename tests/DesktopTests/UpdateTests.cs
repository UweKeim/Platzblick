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

    static async Task Updates(string temp)
    {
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
            double Top(FrameworkElement element) => element.TranslatePoint(new Point(), window.WhatsNew).Y;
            Check(window.NewsHeading.IsVisible && window.NewsHeading.Text == heading &&
                window.NewsTitle.Text == release.GetProperty("title").GetProperty(lang).GetString() &&
                window.NewsHeading.FontSize > window.NewsTitle.FontSize &&
                Top(window.NewsHeading) + window.NewsHeading.ActualHeight <= Top(window.NewsTitle) &&
                Top(window.NewsTitle) + window.NewsTitle.ActualHeight <= Top(window.NewsChanges),
                "Hauptüberschrift, Versionstitel und Inhalt");
        }
        ProcessStartInfo? launched = null;
        MainWindow Start(bool elevated = false)
        {
            var w = new MainWindow(root, client, settings)
            {
                Elevated = elevated, ShowActivated = false, Launch = command => launched = command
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
        Press(selfBuilt.Hamburger);
        var menu = selfBuilt.Hamburger.ContextMenu!;
        Check(!menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, TextExtension.T("CheckUpdates"))) &&
            !selfBuilt.UpdateBar.IsVisible, "Kein offizielles Update im Eigenbau");
        var settingsItem = (MenuItem)menu.Items[0];
        menu.IsOpen = false;
        Choose(settingsItem);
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
        Check(w.WhatsNew.IsVisible && !w.Welcome.IsVisible && w.NewsChanges.Text.Contains(firstChange.GetProperty("en").GetString()!) &&
            w.PageTitle.Text.Contains(MainWindow.CurrentVersion.ToString()) && client.Checks == 1, "Bestand und Administratorstart");
        CheckHeadings(w, "en", "What’s new in this version");
        Snapshot(w, "WhatsNewNarrow", 1.5);
        Press(w.NewsLink);
        await Until(() => launched != null, "Versionslink");
        Check(launched!.FileName == "https://platzblick.uwe.co/en/releases/#v" + MainWindow.CurrentVersion, "Englischer Link");
        Press(w.Continue);
        client.Check = _ => Task.FromResult<Version?>(next);
        Choose(MenuItemAt(w, 3));
        await Until(() => w.UpdateText.Text.Contains("administrator"), "Erhöhter Hinweis");
        Press(w.InstallUpdate);
        Check(!w.InstallUpdate.IsVisible && client.Installs == 0, "Keine erhöhte Installation");
        w.Close();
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
        Check(w.InstallUpdate.IsVisible && client.Checks == 2, "Gespeichertes Angebot");
        Choose(MenuItemAt(w, 0));
        w.AutomaticUpdates.IsChecked = false;
        w.AutomaticUpdates.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(await w.Saving, "Abschalten gespeichert");
        w.Close();

        UpdateSettings.Edit(settings, s => s with { Seen = next, Checked = default, Available = null });
        w = Start();
        await Ready(w);
        Check(w.AutomaticUpdates.IsChecked == false && w.Browser.IsVisible && client.Checks == 2, "Älterer Build und abgeschaltete Prüfung");
        foreach (var response in new Version?[] { null, new(0, 1, 0), MainWindow.CurrentVersion })
        {
            client.Check = _ => Task.FromResult(response);
            Choose(MenuItemAt(w, 3));
            await Until(() => w.UpdateText.Text == "Platzblick ist aktuell." && MenuItemAt(w, 3).IsEnabled, "Kein Update");
            Press(w.DismissUpdate);
            Check(!w.UpdateBar.IsVisible, "Hinweis geschlossen");
        }
        foreach (var error in new Exception[] { new IOException(), new TaskCanceledException(), new InvalidDataException() })
        {
            client.Check = _ => Task.FromException<Version?>(error);
            Choose(MenuItemAt(w, 3));
            Check(w.UpdateText.Text.Contains("nicht geprüft") && !w.InstallUpdate.IsVisible, "Fehlgeschlagene Prüfung");
        }
        var checks = client.Checks;
        client.Check = async token => { await Task.Delay(-1, token); return null; };
        Choose(MenuItemAt(w, 3));
        Choose(MenuItemAt(w, 3));
        Check(client.Checks == checks + 1 && w.UpdateText.Text.Contains("Suche"), "Laufende Prüfung");
        Press(w.DismissUpdate);
        await Until(() => !w.UpdateBar.IsVisible && MenuItemAt(w, 3).IsEnabled, "Prüfung abgebrochen");

        client.Check = _ => Task.FromResult<Version?>(next);
        Choose(MenuItemAt(w, 3));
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
        w.Close();
        Console.WriteLine("Einführung, Versionshinweise, Prüfung, Abbruch, Neuversuch und simulierte Installation geprüft.");
    }
}
