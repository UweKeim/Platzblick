using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static void CheckButtonLabels(MainWindow w)
    {
        void Label(Button button, TextBlock label, string key, string? name = null)
        {
            string context = $"{Display.Language.Code} · {button.Name} · {w.ActualWidth:F0} · {w.Scale.ScaleX:P0}";
            Check(button.IsVisible && button.ActualWidth > 0 && button.ActualHeight > 0 &&
                AutomationProperties.GetName(button) == TextExtension.T(name ?? key),
                "Schaltfläche mit zugänglichem Namen " + context);
            if (!label.IsVisible)
            {
                Check(w.ActualWidth / w.Scale.ScaleX < 1050 && label.Visibility == Visibility.Collapsed,
                    "Beschriftung trotz ausreichender Breite ausgeblendet " + context);
                return;
            }

            // Bei englischem Erststart war der Text gesetzt, aber außerhalb der Schaltfläche angeordnet.
            var origin = label.TranslatePoint(new(), button);
            Check(label.Text == TextExtension.T(key) && label.ActualWidth > 0 && label.ActualHeight > 0 &&
                origin.X >= -1 && origin.X + label.ActualWidth <= button.ActualWidth + 1 &&
                origin.Y >= -1 && origin.Y + label.ActualHeight <= button.ActualHeight + 1,
                "Unvollständige Beschriftung " + context);
        }

        Label(w.Drives, w.DriveLabel, "Drive", "DriveHint");
        Label(w.Choose, w.FolderLabel, "Folder", "Choose");
        Check(w.AnalysisGroup.IsVisible && w.AnalysisGroup.ActualWidth is > 0 and < 170,
            "Kompakte Gruppe für alle vier Auswertungen");
        foreach (var button in new[] { w.Largest, w.Types, w.Map, w.Compare })
        {
            var name = TextExtension.T(button.Name);
            var hint = TextExtension.T(button.Name + "Hint");
            Check(button is { IsVisible: true, ActualWidth: >= 28, ActualHeight: >= 26, IsTabStop: true } &&
                button.Content is System.Windows.Shapes.Path { Stroke: not null, Data: not null } &&
                AutomationProperties.GetName(button) == name && AutomationProperties.GetHelpText(button) == hint &&
                ToolTipService.GetShowOnDisabled(button) && (string)button.ToolTip == $"{name}\n{hint}",
                $"Symbol, Tastatur und zugängliche Texte · {Display.Language.Code} · {button.Name}");
        }
        Label(w.ChooseColumns, w.ColumnLabel, "Columns", "ConfigureColumns");
    }

    static async Task StartupTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Fensterstart")).FullName;
        var settings = Path.Join(temp, "Fensterstart.txt");
        var client = Prepared(settings);
        Check(new Preferences(Scheme.Light, 90, UiLanguage.English).Save(settings), "Englisches Testprofil");
        // Das Layout darf länger als die Wartefrist der Dateisperre dauern.
        var delayed = new TaskCompletionSource<Preferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        var w = new MainWindow(root, client, settings, delayed.Task) { ShowActivated = false };
        w.Show();
        await Until(() => w.IsLoaded, "Fenster trotz ausstehendem Profil geladen");
        Check(!w.ReadMode.IsEnabled && w.WorkerId == null && w.Current == null && w.Location.Text != root,
            "Kein vorzeitiger Scan beim Warten auf das Profil");
        delayed.SetResult(Preferences.Read(settings));
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.AutomaticUpdates.IsEnabled,
            "Leeres Ziel nach Freigabe des Profils");
        CheckButtonLabels(w);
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
            CheckButtonLabels(w);
            Check(w.DriveLabel.Text == (english ? "Drive" : "Laufwerk") &&
                AutomationProperties.GetName(w.Hamburger) == (english ? "Menu" : "Menü") &&
                w.Resources.MergedDictionaries.Count == resources && w.WorkerId == worker &&
                w.Count.Text == (english ? "160 files" : "160 Dateien"), "Sprachwechsel ohne alte Texte oder weitere Scanner");
        }
        Check(w.Largest.Focus(), "Tastaturfokus auf größte Dateien");
        foreach (var next in new[] { w.Types, w.Map, w.Compare })
        {
            var current = (Button)Keyboard.FocusedElement;
            Check(current.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) && next.IsKeyboardFocused,
                "Tab-Reihenfolge der Auswertungen " + next.Name);
        }
        w.AnalysisGroup.Tag = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.AnalysisGroup.Background == SystemColors.ControlBrush &&
            ((System.Windows.Shapes.Path)w.Largest.Content).Stroke == SystemColors.ControlTextBrush, "Windows-Kontrastfarben");
        w.AnalysisGroup.SetResourceReference(FrameworkElement.TagProperty, SystemParameters.HighContrastKey);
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
            (UiLanguage.German, Scheme.Dark, "Start"), (UiLanguage.English, Scheme.Light, "English"),
            (UiLanguage.Italian, Scheme.Light, "Italiano"), (UiLanguage.Dutch, Scheme.Light, "Nederlands"),
            (UiLanguage.Polish, Scheme.Light, "Polski"), (UiLanguage.Polish, Scheme.Dark, "Polski-Dark"),
            (UiLanguage.Ukrainian, Scheme.Light, "Ukrainian"), (UiLanguage.Ukrainian, Scheme.Dark, "Ukrainian-Dark"),
            (UiLanguage.Turkish, Scheme.Light, "Turkish"), (UiLanguage.Turkish, Scheme.Dark, "Turkish-Dark"),
            (UiLanguage.Swedish, Scheme.Light, "Swedish"), (UiLanguage.Swedish, Scheme.Dark, "Swedish-Dark"),
            (UiLanguage.Romanian, Scheme.Light, "Romanian"), (UiLanguage.Romanian, Scheme.Dark, "Romanian-Dark"),
            (UiLanguage.Greek, Scheme.Light, "Greek"), (UiLanguage.Greek, Scheme.Dark, "Greek-Dark"),
            (UiLanguage.Malay, Scheme.Light, "Malay"), (UiLanguage.Malay, Scheme.Dark, "Malay-Dark"),
            (UiLanguage.Thai, Scheme.Light, "Thai"), (UiLanguage.Thai, Scheme.Dark, "Thai-Dark"),
            (UiLanguage.SimpChinese, Scheme.Light, "SimpChinese"), (UiLanguage.SimpChinese, Scheme.Dark, "SimpChinese-Dark"),
            (UiLanguage.TradChinese, Scheme.Light, "TradChinese"), (UiLanguage.TradChinese, Scheme.Dark, "TradChinese-Dark"),
            (UiLanguage.Arabic, Scheme.Light, "Arabic"), (UiLanguage.Arabic, Scheme.Dark, "Arabic-Dark"),
            (UiLanguage.Hebrew, Scheme.Light, "Hebrew"), (UiLanguage.Hebrew, Scheme.Dark, "Hebrew-Dark"),
            (UiLanguage.Korean, Scheme.Light, "Korean"), (UiLanguage.Korean, Scheme.Dark, "Korean-Dark"),
            (UiLanguage.Japanese, Scheme.Light, "Japanese"), (UiLanguage.Japanese, Scheme.Dark, "Japanese-Dark"),
            (UiLanguage.Vietnamese, Scheme.Light, "Vietnamese"), (UiLanguage.Vietnamese, Scheme.Dark, "Vietnamese-Dark"),
            (UiLanguage.Indonesian, Scheme.Light, "Indonesian"), (UiLanguage.Indonesian, Scheme.Dark, "Indonesian-Dark"),
            (UiLanguage.Czech, Scheme.Light, "Czech"), (UiLanguage.Czech, Scheme.Dark, "Czech-Dark"),
            (UiLanguage.Russian, Scheme.Light, "Russian"), (UiLanguage.Russian, Scheme.Dark, "Russian-Dark") })
        {
            w.Apply(new(theme, 100, language));
            w.ShowFrame(new(1, new(demo, false, true), Views.Build(demo, [], "", Order.Size, true, default), 0));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.Rows.Items.Count == folders.Length && w.Location.Text == demo.Name, "Vorschau enthält nur Beispieldaten");
            CheckButtonLabels(w);
            Check(w.Location.ActualWidth > w.Summary.ActualWidth / 2, "Mehr als die halbe Kopfzeile für den Pfad");
            Snapshot(w.Body, name, 1, "artifacts/screenshots/start");
        }
        w.Close();
        await w.Saving;
        Console.WriteLine("Verzögertes Profil, leeres Ziel, volle Seite, wartende Updateprüfung und wiederholter Sprachwechsel geprüft.");
    }

    static Button LanguageButton(MainWindow window, UiLanguage choice) =>
        window.LanguageOptions.Children.OfType<Button>().Single(button => (string)button.Tag == choice.ToString());

    static void SelectLanguage(MainWindow window, UiLanguage choice)
    {
        window.UpdateLayout();
        if (!window.LanguageList.IsVisible) Press(window.ChooseLanguage);
        var button = LanguageButton(window, choice);
        Check(button.IsVisible, $"Sprache sichtbar · {choice}");
        Press(button);
        Check(!window.LanguageList.IsVisible && window.LanguageFilter.Text == "", "Auswahl schließt und setzt die Suche zurück");
    }

    static async Task LanguagePickerTest(MainWindow w, string settings)
    {
        var before = File.ReadAllText(settings);
        var width = w.Width;
        var height = w.Height;
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        foreach (bool rtl in new[] { false, true })
        {
            w.Apply(new(rtl ? Scheme.Dark : Scheme.Light, 160, UiLanguage.PortugueseBR));
            w.PageContent.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.ChooseLanguage.Focus() && KeyDown(w.ChooseLanguage, Key.Down), "Öffnen bei Mindestbreite");
            w.LanguageFilter.Text = "portugues";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var match = LanguageButton(w, UiLanguage.PortugueseBR);
            Check(match.IsVisible && match.FlowDirection == FlowDirection.LeftToRight &&
                w.LanguagePicker.FlowDirection == w.PageContent.FlowDirection &&
                w.LanguageLabel.FlowDirection == match.FlowDirection && w.LanguagePicker.ActualWidth <= w.PageScroll.ViewportWidth &&
                w.LanguageLabel.ActualWidth + 32 <= w.ChooseLanguage.ActualWidth, "Schmale Ansicht und Leserichtung");
            var bottom = match.TranslatePoint(new Point(0, match.ActualHeight), w.PageScroll);
            Snapshot(w, rtl ? "LanguageRTL" : "LanguageNarrow", 2);
            Check(bottom.Y <= w.PageScroll.ViewportHeight + 1 &&
                w.LanguageFilter.TranslatePoint(new Point(), w.PageScroll).Y >= -1,
                $"Suchfeld und Treffer vor der ersten Pfeiltaste sichtbar · {bottom.Y}/{w.PageScroll.ViewportHeight}");
            Check(KeyDown(w.LanguageFilter, Key.Down) && match.IsKeyboardFocused, "Pfeil zum Treffer");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var point = match.TranslatePoint(new Point(), w.PageScroll);
            Check(point.Y >= -1 && point.Y + match.ActualHeight <= w.PageScroll.ViewportHeight + 1 &&
                KeyDown(match, Key.Escape) && w.ChooseLanguage.IsKeyboardFocused, "Treffer erreichbar und Abbruch per Esc");
        }
        w.PageContent.ClearValue(FrameworkElement.FlowDirectionProperty);
        w.Width = width;
        w.Height = height;
        w.Apply(new(Scheme.Dark, 110));
        w.PageScroll.ScrollToHome();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!w.LanguageList.IsVisible && w.LanguageLabel.Text == "System · Deutsch" &&
            AutomationProperties.GetName(w.ChooseLanguage) == "Sprache · System · Deutsch", "Windows-Vorgabe in einer Zeile");
        Snapshot(w, "LanguageClosed");
        Press(w.ChooseLanguage);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var filter = w.LanguageFilter;
        Check(w.LanguageList.IsVisible && filter.IsKeyboardFocused, "Suchfeld beim Aufklappen fokussiert");
        Snapshot(w, "LanguageOpen");
        filter.Text = " xyz ";
        Check(w.NoLanguage.IsVisible && !w.LanguageOptions.Children.OfType<Button>().Any(b => b.IsVisible) &&
            KeyDown(filter, Key.Enter) && KeyDown(filter, Key.Down) && filter.IsKeyboardFocused, "Kein Treffer, kein Wechsel");
        filter.Text = "  frANc  ";
        var french = LanguageButton(w, UiLanguage.French);
        Check(!w.NoLanguage.IsVisible && w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == french &&
            KeyDown(filter, Key.Down) && french.IsKeyboardFocused && KeyDown(french, Key.Down) && french.IsKeyboardFocused &&
            KeyDown(french, Key.Up) && filter.IsKeyboardFocused, "Teilsuche und Tastatur bis zu beiden Grenzen");
        filter.Text = "УкРаЇн";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Ukrainian),
            "Kyrillische Teilsuche");
        filter.Text = "INDONES";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Indonesian),
            "Indonesische Teilsuche");
        filter.Text = "ΕΛΛΗΝΙΚ";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Greek),
            "Griechische Teilsuche");
        filter.Text = "MeLaYu";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Malay),
            "Malaiische Teilsuche");
        filter.Text = "ไท";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Thai),
            "Thailändische Teilsuche");
        filter.Text = "简体";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.SimpChinese),
            "Chinesische Teilsuche");
        filter.Text = "繁體";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.TradChinese),
            "Teilsuche in traditionellem Chinesisch");
        filter.Text = "한국";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Korean),
            "Koreanische Teilsuche");
        filter.Text = "日本";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Japanese),
            "Japanische Teilsuche");
        filter.Text = "ViỆt";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Vietnamese),
            "Vietnamesische Teilsuche");
        filter.Text = "ČEŠT";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Czech),
            "Tschechische Teilsuche");
        foreach (var query in new[] { "RoMÂN", "romana" })
        {
            filter.Text = query;
            Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Romanian),
                "Rumänische Teilsuche · " + query);
        }
        filter.Text = "SvEnS";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Swedish),
            "Schwedische Teilsuche");
        filter.Text = "РуСсК";
        Check(w.LanguageOptions.Children.OfType<Button>().Single(b => b.IsVisible) == LanguageButton(w, UiLanguage.Russian),
            "Russische Teilsuche");
        foreach (var query in new[] { "tr", "TÜRKÇE", "turkce" })
        {
            filter.Text = query;
            Check(LanguageButton(w, UiLanguage.Turkish).IsVisible, "Türkische Sprachwahl · " + query);
        }
        foreach (var query in new[] { "ITAL", "İtal", "ıtal", "ital" })
        {
            filter.Text = query;
            Check(LanguageButton(w, UiLanguage.Italian).IsVisible, "Türkische Tastatur · " + query);
        }
        filter.Text = "PT";
        Check(LanguageButton(w, UiLanguage.PortugueseBR).IsVisible, "Sprachkennung");
        Check(KeyDown(filter, Key.Escape) && !w.LanguageList.IsVisible && w.Settings.IsVisible &&
            w.ChooseLanguage.IsKeyboardFocused && filter.Text == "" && File.ReadAllText(settings) == before,
            "Escape verwirft die Suche ohne Profiländerung");
        Check(KeyDown(w.ChooseLanguage, Key.Down) && filter.IsKeyboardFocused &&
            w.LanguageOptions.Children.OfType<Button>().All(b => b.IsVisible), "Pfeil öffnet die vollständige Auswahl");
        filter.Text = "ital";
        w.Smaller.Focus();
        Check(!w.LanguageList.IsVisible && w.Smaller.IsKeyboardFocused && filter.Text == "", "Fokuswechsel schließt ohne Übernahme");
        Press(w.ChooseLanguage);
        Check(KeyDown(filter, Key.Enter) && w.LanguageList.IsVisible, "Eingabe ohne Suchtext ändert nichts");
    }

    static void CheckLanguageCatalog()
    {
        var languages = LanguageCatalog.Current;
        Check(languages.Options.Select(o => o.Code).SequenceEqual(["de", "en", "fr", "es", "pt", "it", "nl", "pl", "uk", "tr", "ru", "sv", "cs", "ro", "el", "id", "ms", "vi", "th", "ja", "ko", "zh-hans", "zh-hant", "ar", "he"]), "Alle Sprachdateien geladen");
        foreach (var culture in new[] { "de-DE", "de-AT", "de-CH", "en-GB", "en-US", "fr-FR", "fr-CA", "es-ES", "es-AR", "es-MX", "pt-BR", "pt-PT", "pt", "it-IT", "it-CH", "it", "nl-NL", "nl-BE", "nl", "pl-PL", "pl", "uk-UA", "uk", "tr-TR", "tr", "ru-RU", "ru", "sv-SE", "sv-FI", "sv", "cs-CZ", "cs", "ro-RO", "ro-MD", "ro", "el-GR", "el-CY", "el", "id-ID", "id", "ms-MY", "ms-BN", "ms", "ko-KR", "ko", "th-TH", "th", "vi-VN", "vi", "ja-JP", "ja", "ar", "ar-EG", "ar-SA", "ar-MA", "he", "he-IL", "fi-FI", "" })
        {
            var system = CultureInfo.GetCultureInfo(culture);
            Check(languages.Resolve(UiLanguage.Auto, system).Culture.Name ==
                (system.TwoLetterISOLanguageName switch { "de" => "de-DE", "fr" => "fr-FR", "es" => "es-ES", "pt" => "pt-BR", "it" => "it-IT", "nl" => "nl-NL", "pl" => "pl-PL", "uk" => "uk-UA", "tr" => "tr-TR", "ru" => "ru-RU", "sv" => "sv-SE", "cs" => "cs-CZ", "ro" => "ro-RO", "el" => "el-GR", "id" => "id-ID", "ms" => "ms-MY", "ko" => "ko-KR", "th" => "th-TH", "ja" => "ja-JP", "vi" => "vi-VN", "ar" => "ar-EG", "he" => "he-IL", _ => "en-US" }), "Windows-Sprache " + culture);
            Check(languages.Resolve(UiLanguage.German, system).Code == "de" &&
                languages.Resolve(UiLanguage.English, system).Code == "en" &&
                languages.Resolve(UiLanguage.Italian, system).Code == "it" &&
                languages.Resolve(UiLanguage.Dutch, system).Code == "nl" &&
                languages.Resolve(UiLanguage.Polish, system).Code == "pl" &&
                languages.Resolve(UiLanguage.Ukrainian, system).Code == "uk" &&
                languages.Resolve(UiLanguage.Turkish, system).Code == "tr" &&
                languages.Resolve(UiLanguage.Indonesian, system).Code == "id" &&
                languages.Resolve(UiLanguage.Greek, system).Code == "el" &&
                languages.Resolve(UiLanguage.Malay, system).Code == "ms" &&
                languages.Resolve(UiLanguage.Thai, system).Code == "th" &&
                languages.Resolve(UiLanguage.SimpChinese, system).Code == "zh-hans" &&
                languages.Resolve(UiLanguage.Arabic, system).Code == "ar" &&
                languages.Resolve(UiLanguage.Hebrew, system).Code == "he" &&
                languages.Resolve(UiLanguage.TradChinese, system).Code == "zh-hant" &&
                languages.Resolve(UiLanguage.Korean, system).Code == "ko" &&
                languages.Resolve(UiLanguage.Japanese, system).Code == "ja" &&
                languages.Resolve(UiLanguage.Vietnamese, system).Code == "vi" &&
                languages.Resolve(UiLanguage.Czech, system).Code == "cs" &&
                languages.Resolve(UiLanguage.Romanian, system).Code == "ro" &&
                languages.Resolve(UiLanguage.Swedish, system).Code == "sv" &&
                languages.Resolve(UiLanguage.Russian, system).Code == "ru", "Manuelle Wahl " + culture);
        }

        using var sample = JsonDocument.Parse("""{"en":"Fallback","de":"Übersetzung"}""");
        using var old = JsonDocument.Parse("""{"en":"Fallback"}""");
        var german = languages.Resolve(UiLanguage.German, CultureInfo.InvariantCulture);
        var italian = languages.Resolve(UiLanguage.Italian, CultureInfo.InvariantCulture);
        Check(italian.Name == "Italiano" && italian.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, italian) == "Fallback", "Italienisch und englische ältere Hinweise");
        var dutch = languages.Resolve(UiLanguage.Dutch, CultureInfo.InvariantCulture);
        Check(dutch.Name == "Nederlands" && dutch.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, dutch) == "Fallback", "Niederländisch und englische ältere Hinweise");
        Check(languages.ReleaseText(sample.RootElement, german) == "Übersetzung" &&
            languages.ReleaseText(old.RootElement, german) == "Fallback", "Ersatzsprache bei älterem Versionshinweis");

        var polish = languages.Resolve(UiLanguage.Polish, CultureInfo.InvariantCulture);
        Check(polish.Name == "Polski" && polish.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, polish) == "Fallback", "Polnisch und englische ältere Hinweise");
        var ukrainian = languages.Resolve(UiLanguage.Ukrainian, CultureInfo.InvariantCulture);
        Check(ukrainian.Name == "Українська" && ukrainian.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, ukrainian) == "Fallback", "Ukrainisch und englische ältere Hinweise");
        var turkish = languages.Resolve(UiLanguage.Turkish, CultureInfo.InvariantCulture);
        Check(turkish.Name == "Türkçe" && turkish.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, turkish) == "Fallback", "Türkisch und englische ältere Hinweise");
        var indonesian = languages.Resolve(UiLanguage.Indonesian, CultureInfo.InvariantCulture);
        using var oldChange = JsonDocument.Parse("""{"id":"scan","category":"scan","en":"Fallback"}""");
        Check(indonesian.Name == "Bahasa Indonesia" && indonesian.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(oldChange.RootElement, indonesian) == "Fallback", "Indonesisch zeigt bei älteren Änderungen den englischen Text statt der ID");
        var greek = languages.Resolve(UiLanguage.Greek, CultureInfo.InvariantCulture);
        Check(greek.Name == "Ελληνικά" && greek.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, greek) == "Fallback", "Griechisch und englische ältere Hinweise");
        var malay = languages.Resolve(UiLanguage.Malay, CultureInfo.InvariantCulture);
        Check(malay.Name == "Bahasa Melayu" && malay.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, malay) == "Fallback", "Malaiisch und englische ältere Hinweise");
        var thai = languages.Resolve(UiLanguage.Thai, CultureInfo.InvariantCulture);
        Check(thai.Name == "ไทย" && thai.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, thai) == "Fallback", "Thai und englische ältere Hinweise");
        foreach (var tag in new[] { "zh", "zh-CN", "zh-SG", "zh-Hans", "zh-Hans-TW" })
            Check(languages.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo(tag)).Code == "zh-hans", "Windows-Sprache " + tag);
        foreach (var tag in new[] { "zh-TW", "zh-HK", "zh-MO", "zh-Hant", "zh-Hant-CN" })
            Check(languages.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo(tag)).Code == "zh-hant", "Windows-Sprache " + tag);
        var simplified = languages.Resolve(UiLanguage.SimpChinese, CultureInfo.InvariantCulture);
        Check(simplified.Name == "简体中文" && simplified.Culture.Name == "zh-CN" &&
            languages.ReleaseText(old.RootElement, simplified) == "Fallback", "Vereinfachtes Chinesisch und englische ältere Hinweise");
        var korean = languages.Resolve(UiLanguage.Korean, CultureInfo.InvariantCulture);
        Check(korean.Name == "한국어" && korean.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, korean) == "Fallback", "Koreanisch und englische ältere Hinweise");
        var arabic = languages.Resolve(UiLanguage.Arabic, CultureInfo.InvariantCulture);
        Check(arabic.Name == "العربية" && arabic.Direction == FlowDirection.RightToLeft &&
            arabic.Home == "/ar/" && arabic.History == "/ar/history/", "Arabischer Sprachkatalog");
        var hebrew = languages.Resolve(UiLanguage.Hebrew, CultureInfo.InvariantCulture);
        Check(hebrew.Name == "עברית" && hebrew.Direction == FlowDirection.RightToLeft &&
            hebrew.Home == "/he/" && hebrew.History == "/he/history/", "Hebräischer Sprachkatalog");
        var traditional = languages.Resolve(UiLanguage.TradChinese, CultureInfo.InvariantCulture);
        Check(traditional.Name == "繁體中文" && traditional.Culture.Name == "zh-TW" && traditional.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, traditional) == "Fallback", "Traditionelles Chinesisch und englische ältere Hinweise");
        var japanese = languages.Resolve(UiLanguage.Japanese, CultureInfo.InvariantCulture);
        Check(japanese.Name == "日本語" && japanese.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, japanese) == "Fallback", "Japanisch und englische ältere Hinweise");
        var vietnamese = languages.Resolve(UiLanguage.Vietnamese, CultureInfo.InvariantCulture);
        Check(vietnamese.Name == "Tiếng Việt" && vietnamese.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, vietnamese) == "Fallback", "Vietnamesisch und englische ältere Hinweise");
        var czech = languages.Resolve(UiLanguage.Czech, CultureInfo.InvariantCulture);
        Check(czech.Name == "Čeština" && czech.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, czech) == "Fallback", "Tschechisch und englische ältere Hinweise");
        var romanian = languages.Resolve(UiLanguage.Romanian, CultureInfo.InvariantCulture);
        Check(romanian.Name == "Română" && romanian.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, romanian) == "Fallback", "Rumänisch und englische ältere Hinweise");
        var swedish = languages.Resolve(UiLanguage.Swedish, CultureInfo.InvariantCulture);
        Check(swedish.Name == "Svenska" && swedish.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, swedish) == "Fallback", "Schwedisch und englische ältere Hinweise");
        var russian = languages.Resolve(UiLanguage.Russian, CultureInfo.InvariantCulture);
        Check(russian.Name == "Русский" && russian.Direction == FlowDirection.LeftToRight &&
            languages.ReleaseText(old.RootElement, russian) == "Fallback", "Russisch und englische ältere Hinweise");

        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("Platzblick.languages.json")!;
        var source = System.Text.Json.Nodes.JsonNode.Parse(stream)!;
        var options = source["languages"]!.AsArray();
        var hidden = options.Single(item => item!["code"]!.GetValue<string>() == "de")!;
        hidden["enabled"] = false;
        options.Add(new System.Text.Json.Nodes.JsonObject { ["enabled"] = false, ["profile"] = "Unfinished" });
        using var modified = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(source));
        var limited = new LanguageCatalog(modified);
        Check(limited.Options.All(o => o.Profile != UiLanguage.German) &&
            limited.ReadProfile("German") == UiLanguage.Auto && limited.ReadProfile("Unfinished") == UiLanguage.Auto &&
            limited.Resolve(UiLanguage.Auto, CultureInfo.GetCultureInfo("de-CH")).Code == "en", "Deaktivierte Sprachen überspringen");
    }

    static async Task LanguageTests(string temp)
    {
        CheckLanguageCatalog();
        foreach (var name in new[] { "Platzblick.Strings", "Platzblick.Actions" })
        {
            var resources = new ResourceManager(name, typeof(MainWindow).Assembly);
            foreach (var language in LanguageCatalog.Current.Options.Where(o => o.Profile != UiLanguage.German))
            {
                var translations = resources.GetResourceSet(CultureInfo.GetCultureInfo(language.Code), true, false);
                foreach (DictionaryEntry item in resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!)
                    Check(!string.IsNullOrWhiteSpace(translations?.GetString((string)item.Key)), $"{language.Code} fehlt · {item.Key}");
            }
        }

        foreach (var language in LanguageCatalog.Current.Options.Where(o => o.Profile is not (UiLanguage.German or UiLanguage.English)))
            await LocalizedFolder(temp, language);
        await MissingLanguageTests(temp);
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
        foreach (var invalid in new[] { "", "German,English", "1", "999", "Future" })
        {
            File.WriteAllLines(settings, ["Dark", "110", invalid, "", "Group1M", "1"]);
            var read = Preferences.Read(settings);
            Check(read.Language == UiLanguage.Auto && read.GroupBelow == 1 << 20 && read.ReadOnly,
                "Unbekannte Sprache erhält Lesemodus und Gruppierung");
        }
        foreach (var choice in LanguageCatalog.Current.Options.Select(o => o.Profile).Append(UiLanguage.Auto))
        {
            File.WriteAllLines(settings, ["Dark", "110", choice.ToString()]);
            var read = Preferences.Read(settings);
            Check(read.Language == choice && read.Save(settings) && File.ReadLines(settings).ElementAt(2) == choice.ToString(),
                "Bestehender Sprachwert " + choice);
        }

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
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await LanguagePickerTest(window, settings);
        var catalog = LanguageCatalog.Current.Options;
        Check(window.LanguageOptions.Children.Count == catalog.Length + 1 &&
            window.LanguageOptions.Children.OfType<Button>().Skip(1).Select(button => button.Content)
                .SequenceEqual(catalog.Select(o => o.Name)), "Freigegebene Sprachen in Katalogreihenfolge");
        foreach (var option in catalog)
        {
            var button = LanguageButton(window, option.Profile);
            Check(button.IsVisible && AutomationProperties.GetName(button) == option.Name &&
                button.FlowDirection == option.Direction,
                $"Sprachwahl {option.Name} · {button.IsVisible} · {AutomationProperties.GetName(button)} · {button.FlowDirection}");
        }
        window.LanguageFilter.Text = "english";
        Check(KeyDown(window.LanguageFilter, Key.Enter) && window.ChooseLanguage.IsKeyboardFocused &&
            !window.LanguageList.IsVisible && window.LanguageLabel.Text == "English", "Eingabe übernimmt Treffer");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.PageTitle.Text == "Settings" && window.DriveLabel.Text == "Drive" &&
            AutomationProperties.GetName(window.Hamburger) == "Menu" &&
            AutomationProperties.GetItemStatus(LanguageButton(window, UiLanguage.English)) == "Selected" &&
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
        CheckButtonLabels(window);
        Check(!window.FolderLabel.IsVisible && window.AnalysisGroup.IsVisible && !window.ColumnLabel.IsVisible,
            "Schmales Fenster bei 160 % zeigt Symbole");
        Snapshot(window, "EnglishNarrow", 2);
        window.Close();

        window = Open(Path.Join(root, "Missing"), settings);
        await Until(() => window.Status.Text.StartsWith("Folder unavailable") && window.EmptyMessage.Text == "Could not read the folder.", "Neustart Englisch");
        CheckButtonLabels(window);
        Check(window.EmptyMessage.ToolTip?.ToString() == window.Status.Text, "Fehlerhinweis");
        window.Start(path);
        await Until(() => window.Status.Text == "Choose a folder or drive.", "Datei als Scanziel");
        Choose(MenuCommand(window, "Settings"));
        SelectLanguage(window, UiLanguage.German);
        Check(window.PageTitle.Text == "Einstellungen" && window.Status.Text == "Bitte einen Ordner oder ein Laufwerk auswählen." &&
            Share() == "< 0,1 %" && TextExtension.T("FileCount", 1234) == "1.234 Dateien", "Zurück zu Deutsch");
        SelectLanguage(window, UiLanguage.English);
        SelectLanguage(window, UiLanguage.Auto);
        window.Close();
        Check(await window.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 110), "Schnelle Wechsel und Schließen");
        var system = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            window = Open(root, Path.Join(temp, "EnglishFirstRun.txt"));
            await Until(() => window.Count.Text == "1 file" && window.Current?.Watching == true, "Windows-Vorgabe Englisch");
            CheckButtonLabels(window);
            Choose(MenuCommand(window, "Settings"));
            SelectLanguage(window, UiLanguage.German);
            Check(window.PageTitle.Text == "Einstellungen", "Deutsch auf englischem System");
            SelectLanguage(window, UiLanguage.Auto);
            Check(window.PageTitle.Text == "Settings", "Systemvorgabe wiederherstellen");
            window.Close();
            Check(await window.Saving, "Systemvorgabe gespeichert");
        }
        finally { CultureInfo.CurrentUICulture = system; }
        Console.WriteLine("Sprachen, Einstellungen, Neustart, Suche, Auswahl, Zahlen und Fehlermeldungen geprüft.");
    }

    static async Task MissingLanguageTests(string temp)
    {
        var bin = AppContext.BaseDirectory;
        foreach (var fallback in new[] { "en", "de" })
        {
            var copy = Directory.CreateDirectory(Path.Join(temp, "Fallback-" + fallback)).FullName;
            foreach (var file in Directory.EnumerateFiles(bin))
                File.Copy(file, Path.Join(copy, Path.GetFileName(file)));
            if (fallback == "en")
            {
                Directory.CreateDirectory(Path.Join(copy, "en"));
                File.Copy(Path.Join(bin, "en", "Platzblick.resources.dll"), Path.Join(copy, "en", "Platzblick.resources.dll"));
            }
            var start = new System.Diagnostics.ProcessStartInfo(Path.Join(copy, "DesktopTests.exe"))
                { UseShellExecute = false, ArgumentList = { "--missing-language", fallback } };
            using var test = System.Diagnostics.Process.Start(start)!;
            try { await test.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35)); }
            finally { if (!test.HasExited) test.Kill(entireProcessTree: true); }
            Check(test.ExitCode == 0, "Fehlende Übersetzung, Rückfall auf " + fallback);
        }
    }

    static async Task MissingLanguage(string temp, string expected)
    {
        await VerifyFallback(temp, expected, "fr-FR", "French");
        await VerifyFallback(temp, expected, "es-AR", "Spanish");
        await VerifyFallback(temp, expected, "pt-BR", "PortugueseBR");
        await VerifyFallback(temp, expected, "it-IT", "Italian");
        await VerifyFallback(temp, expected, "nl-BE", "Dutch");
        await VerifyFallback(temp, expected, "pl-PL", "Polish");
        await VerifyFallback(temp, expected, "uk-UA", "Ukrainian");
        await VerifyFallback(temp, expected, "tr-TR", "Turkish");
        await VerifyFallback(temp, expected, "ru-RU", "Russian");
        await VerifyFallback(temp, expected, "sv-FI", "Swedish");
        await VerifyFallback(temp, expected, "id-ID", "Indonesian");
        await VerifyFallback(temp, expected, "el-GR", "Greek");
        await VerifyFallback(temp, expected, "ms-MY", "Malay");
        await VerifyFallback(temp, expected, "th-TH", "Thai");
        await VerifyFallback(temp, expected, "zh-CN", "SimpChinese");
        await VerifyFallback(temp, expected, "ar-SA", "Arabic");
        await VerifyFallback(temp, expected, "he-IL", "Hebrew");
        await VerifyFallback(temp, expected, "zh-TW", "TradChinese");
        await VerifyFallback(temp, expected, "ko-KR", "Korean");
        await VerifyFallback(temp, expected, "ja-JP", "Japanese");
        await VerifyFallback(temp, expected, "vi-VN", "Vietnamese");
        await VerifyFallback(temp, expected, "cs-CZ", "Czech");
        await VerifyFallback(temp, expected, "ro-RO", "Romanian");
    }

    static async Task VerifyFallback(string temp, string expected, string culture, string profile)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        var settings = Path.Join(temp, profile + ".txt");
        File.WriteAllLines(settings, ["Dark", "110", profile, "", "Group1M", "1"]);
        var root = Directory.CreateDirectory(Path.Join(temp, "Empty")).FullName;
        var window = Open(root, settings);
        await Until(() => window.Current?.Watching == true, "Start ohne Sprachdatei " + profile);
        CheckButtonLabels(window);
        Choose(MenuCommand(window, "Settings"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var english = expected == "en";
        Check(Display.Language.Code == expected && window.PageTitle.Text == (english ? "Settings" : "Einstellungen") &&
            window.DriveLabel.Text == (english ? "Drive" : "Laufwerk") && MainWindow.ProjectUrl.EndsWith($"/{expected}/"),
            $"Einheitliche Ersatzsprache erwartet {expected} · {Display.Language.Code} · {window.PageTitle.Text} · {MainWindow.ProjectUrl}");
        Check(window.LanguageOptions.Children.OfType<Button>().All(button => (string)button.Tag != profile) &&
            window.ReadMode.IsChecked == true && window.Scale.ScaleX == 1.1, "Verfügbare Sprachen und Lesemodus");
        window.Close();
        Check(await window.Saving && Preferences.Read(settings) is { ReadOnly: true, GroupBelow: 1 << 20 },
            "Lesemodus und Gruppierung bleiben ohne Sprachdatei erhalten");
    }

    sealed record LanguageSample(string Region, string Empty, string One, string Files, string Byte, string MB, string KB,
        string NoMatch, string Match, string Settings, string Escape, string Selected, string Cancel, string Recycle,
        string Delete, string Home, string History);

    static async Task LocalizedFolder(string temp, AppLanguage language)
    {
        var profile = language.Profile;
        var sample = profile switch
        {
            UiLanguage.French => new LanguageSample("fr-CA", "0 fichier", "1 fichier", " fichiers", "1 octet", "Mo", "Ko",
                "0 résultat", "1 résultat", "Paramètres", "Échap", "Sélectionné", "Annuler",
                "Mettre à la Corbeille", "Supprimer définitivement", "/fr/", "/fr/versions/"),
            UiLanguage.Spanish => new LanguageSample("es-MX", "0 archivos", "1 archivo", " archivos", "1 byte", "MB", "KB",
                "0 resultados", "1 resultado", "Configuración", "Esc", "Seleccionado", "Cancelar",
                "Mover a la Papelera", "Eliminar definitivamente", "/es/", "/es/versiones/"),
            UiLanguage.PortugueseBR => new LanguageSample("pt-PT", "0 arquivos", "1 arquivo", " arquivos", "1 byte", "MB", "KB",
                "0 resultados", "1 resultado", "Configurações", "Esc", "Selecionado", "Cancelar",
                "Mover para a Lixeira", "Excluir para sempre", "/pt/", "/pt/versoes/"),
            UiLanguage.Italian => new LanguageSample("it-CH", "0 file", "1 file", " file", "1 byte", "MB", "KB",
                "0 risultati", "1 risultato", "Impostazioni", "Esc", "Selezionato", "Annulla",
                "Sposta nel Cestino", "Elimina definitivamente", "/it/", "/it/versioni/"),
            UiLanguage.Dutch => new LanguageSample("nl-BE", "0 bestanden", "1 bestand", " bestanden", "1 byte", "MB", "KB",
                "0 resultaten", "1 resultaat", "Instellingen", "Esc", "Geselecteerd", "Annuleren",
                "Naar de Prullenbak", "Definitief verwijderen", "/nl/", "/nl/versies/"),
            UiLanguage.Polish => new LanguageSample("pl-PL", "0 plików", "1 plik", " plików", "1 B", "MB", "KB",
                "Wyniki: 0", "Wyniki: 1", "Ustawienia", "Esc", "Wybrano", "Anuluj",
                "Przenieś do Kosza", "Usuń trwale", "/pl/", "/pl/wersje/"),
            UiLanguage.Ukrainian => new LanguageSample("uk-UA", "0 файлів", "1 файл", " файлів", "1 Б", "МБ", "КБ",
                "Знайдено: 0", "Знайдено: 1", "Параметри", "Esc", "Вибрано", "Скасувати",
                "До кошика", "Видалити назавжди", "/uk/", "/uk/versii/"),
            UiLanguage.Turkish => new LanguageSample("tr-TR", "0 dosya", "1 dosya", " dosya", "1 bayt", "MB", "KB",
                "0 eşleşme", "1 eşleşme", "Ayarlar", "Esc", "Seçili", "İptal",
                "Geri Dönüşüm Kutusu’na taşı", "Kalıcı olarak sil", "/tr/", "/tr/surumler/"),
            UiLanguage.Romanian => new LanguageSample("ro-MD", "0 fișiere", "1 fișier", " de fișiere", "1 octet", "MB", "KB",
                "0 rezultate", "1 rezultat", "Setări", "Esc", "Selectat", "Anulează",
                "Mută în Coșul de reciclare", "Șterge definitiv", "/ro/", "/ro/versiuni/"),
            UiLanguage.Indonesian => new LanguageSample("id-ID", "0 file", "1 file", " file", "1 byte", "MB", "KB",
                "0 hasil", "1 hasil", "Pengaturan", "Esc", "Dipilih", "Batal",
                "Ke Keranjang Sampah", "Hapus permanen", "/id/", "/id/versi/"),
            UiLanguage.Arabic => new LanguageSample("ar-SA", "لا ملفات", "ملف واحد", "ملف", "بايت واحد", "م.ب", "ك.ب",
                "لا نتائج", "نتيجة واحدة", "الإعدادات", "Esc", "محدد", "إلغاء",
                "نقل إلى سلة المحذوفات", "حذف نهائي", "/ar/", "/ar/history/"),
            UiLanguage.Hebrew => new LanguageSample("he-IL", "0 קבצים", "קובץ אחד", " קבצים", "בית אחד", "MB", "KB",
                "0 תוצאות", "תוצאה אחת", "הגדרות", "Esc", "נבחר", "ביטול",
                "העברה לסל המיחזור", "מחיקה לצמיתות", "/he/", "/he/history/"),
            UiLanguage.TradChinese => new LanguageSample("zh-TW", "0 個檔案", "1 個檔案", " 個檔案", "1 位元組", "MB", "KB",
                "0 筆結果", "1 筆結果", "設定", "Esc", "已選取", "取消",
                "移至資源回收筒", "永久刪除", "/zh-hant/", "/zh-hant/history/"),
            UiLanguage.Japanese => new LanguageSample("ja-JP", "0 ファイル", "1 ファイル", " ファイル", "1 バイト", "MB", "KB",
                "0 件一致", "1 件一致", "設定", "Esc", "選択中", "キャンセル",
                "ごみ箱に移動", "完全に削除", "/ja/", "/ja/history/"),
            UiLanguage.SimpChinese => new LanguageSample("zh-CN", "0 个文件", "1 个文件", " 个文件", "1 字节", "MB", "KB",
                "0 个匹配项", "1 个匹配项", "设置", "Esc", "已选中", "取消",
                "移到回收站", "永久删除", "/zh-hans/", "/zh-hans/history/"),
            UiLanguage.Korean => new LanguageSample("ko-KR", "0개 파일", "1개 파일", "개 파일", "1 바이트", "MB", "KB",
                "검색 결과 0개", "검색 결과 1개", "설정", "Esc", "선택됨", "취소",
                "휴지통으로 이동", "영구 삭제", "/ko/", "/ko/history/"),
            UiLanguage.Thai => new LanguageSample("th-TH", "0 ไฟล์", "1 ไฟล์", " ไฟล์", "1 ไบต์", "MB", "KB",
                "พบ 0 รายการ", "พบ 1 รายการ", "การตั้งค่า", "Esc", "เลือกแล้ว", "ยกเลิก",
                "ย้ายไปถังรีไซเคิล", "ลบถาวร", "/th/", "/th/history/"),
            UiLanguage.Malay => new LanguageSample("ms-MY", "0 fail", "1 fail", " fail", "1 bait", "MB", "KB",
                "0 padanan", "1 padanan", "Tetapan", "Esc", "Dipilih", "Batal",
                "Alih ke Tong Kitar Semula", "Padam secara kekal", "/ms/", "/ms/sejarah-versi/"),
            UiLanguage.Vietnamese => new LanguageSample("vi-VN", "0 tệp", "1 tệp", " tệp", "1 byte", "MB", "KB",
                "0 kết quả", "1 kết quả", "Cài đặt", "Esc", "Đã chọn", "Hủy",
                "Đưa vào Thùng rác", "Xóa vĩnh viễn", "/vi/", "/vi/lich-su-phien-ban/"),
            UiLanguage.Greek => new LanguageSample("el-GR", "0 αρχεία", "1 αρχείο", " αρχεία", "1 byte", "MB", "KB",
                "0 αποτελέσματα", "1 αποτέλεσμα", "Ρυθμίσεις", "Esc", "Επιλεγμένο", "Ακύρωση",
                "Στον Κάδο", "Οριστική διαγραφή", "/el/", "/el/ekdoseis/"),
            UiLanguage.Czech => new LanguageSample("cs-CZ", "0 souborů", "1 soubor", " souborů", "1 bajt", "MB", "kB",
                "0 výsledků", "1 výsledek", "Nastavení", "Esc", "Vybráno", "Zrušit",
                "Přesunout do koše", "Trvale odstranit", "/cs/", "/cs/verze/"),
            UiLanguage.Swedish => new LanguageSample("sv-FI", "0 filer", "1 fil", " filer", "1 byte", "MB", "KB",
                "0 träffar", "1 träff", "Inställningar", "Esc", "Markerat", "Avbryt",
                "Flytta till Papperskorgen", "Ta bort permanent", "/sv/", "/sv/versioner/"),
            UiLanguage.Russian => new LanguageSample("ru-RU", "0 файлов", "1 файл", " файлов", "1 байт", "МБ", "КБ",
                "Найдено: 0", "Найдено: 1", "Настройки", "Esc", "Выбрано", "Отмена",
                "В корзину", "Удалить навсегда", "/ru/", "/ru/istoriya-versiy/"),
            _ => throw new ArgumentOutOfRangeException(nameof(language))
        };
        var settings = Path.Join(temp, language.Code + ".txt");
        var root = Directory.CreateDirectory(Path.Join(temp, language.Code + "-Änderungen")).FullName;
        var prefix = profile == UiLanguage.Arabic ? "صور · " : profile == UiLanguage.Hebrew ? "תמונות · " : "";
        var path = Path.Join(root, prefix + "臺北相片 · 北京照片 · 서울 사진 · Ảnh Hà Nội · Φωτογραφίες · Příliš · Fișier_înregistrat · ÅÄÖ · Орёл · İstanbul Iğdır · Київ і Кам’янець · Łódź 2026 – été 資料 " + new string('W', 98 - prefix.Length) + ".dat");
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(sample.Region);
            var window = Open(root, settings);
            await Until(() => window.Current?.Watching == true && window.Count.Text == sample.Empty, "Leerer Ordner " + profile);
            CheckButtonLabels(window);
            Check(Display.Size(1) == sample.Byte && Display.Size(1024 * 1024) == 1.0.ToString("N1", Display.Culture) + " " + sample.MB &&
                Display.Files(12345) == (profile == UiLanguage.Arabic ? "الملفات: " + 12345.ToString("N0", Display.Culture) : 12345.ToString("N0", Display.Culture) + sample.Files), "Einheiten und Zahlen");
            if (profile == UiLanguage.Czech)
            {
                foreach (int n in new[] { 2, 3, 4 })
                    Check(Display.Files(n) == n + " soubory", "Tschechische Mehrzahl 2–4");
                foreach (int n in new[] { 5, 11, 12, 21, 22, 104 })
                    Check(Display.Files(n) == n + " souborů", "Tschechische Mehrzahl ab fünf");
            }
            if (profile == UiLanguage.Romanian)
            {
                foreach (long n in new long[] { 2, 19, 101, 102, 119, 1011 })
                    Check(Display.Files(n) == n.ToString("N0", Display.Culture) + " fișiere", "Rumänische Dateizahl · " + n);
                foreach (long n in new long[] { 20, 99, 100, 120, 200, 1_000_000 })
                    Check(Display.Files(n) == n.ToString("N0", Display.Culture) + " de fișiere", "Rumänische Dateizahl mit de · " + n);
                var group = new Row(TextExtension.T("GroupName", "1 MB"), "", true, 600, 22, 0, 1, .2, true, true, GroupParent: root);
                foreach (var column in new[] { "name", "path", "range" })
                    Check(Equals(new Display().Convert(group, typeof(string), column, Display.Culture), "Fișiere sub 1 MB: 22"),
                        "Rumänische Dateigruppe · " + column);
            }
            if (profile == UiLanguage.Polish)
            {
                foreach (int n in new[] { 2, 3, 4, 22, 23, 24, 102, 124 })
                    Check(Display.Files(n) == $"{n} pliki", "Polnische Dateizahl · " + n);
                foreach (int n in new[] { 0, 5, 11, 12, 13, 14, 15, 21, 25, 101, 112, 114, 115 })
                    Check(Display.Files(n) == $"{n} plików", "Polnische Dateizahl · " + n);
                var group = new Row(TextExtension.T("GroupName", "1 MB"), "", true, 600, 12, 0, 1, .2, true, true, GroupParent: root);
                foreach (var column in new[] { "name", "path", "range" })
                    Check(Equals(new Display().Convert(group, typeof(string), column, Display.Culture), "Pliki poniżej 1 MB: 12"),
                        "Polnische Dateigruppe · " + column);
            }
            if (profile is UiLanguage.Ukrainian or UiLanguage.Russian)
            {
                bool russian = profile == UiLanguage.Russian;
                foreach (int n in new[] { 1, 21, 31, 101, 121, 1001, 1021 })
                    Check(Display.Files(n) == n.ToString("N0", Display.Culture) + " файл", profile + " · Einzahl · " + n);
                foreach (int n in new[] { 2, 3, 4, 22, 23, 24, 102, 124, 1003 })
                    Check(Display.Files(n) == n.ToString("N0", Display.Culture) + (russian ? " файла" : " файли"), profile + " · Dateizahl · " + n);
                foreach (int n in new[] { 0, 5, 10, 11, 12, 13, 14, 15, 25, 100, 111, 112, 113, 114, 1011 })
                    Check(Display.Files(n) == n.ToString("N0", Display.Culture) + sample.Files, profile + " · Mehrzahl · " + n);
                var group = new Row(TextExtension.T("GroupName", "1 МБ"), "", true, 600, 12, 0, 1, .2, true, true, GroupParent: root);
                foreach (var column in new[] { "name", "path", "range" })
                    Check(Equals(new Display().Convert(group, typeof(string), column, Display.Culture),
                        russian ? "Файлы меньше 1 МБ: 12" : "Файли менші за 1 МБ: 12"),
                        profile + " · Dateigruppe · " + column);
            }
            if (profile == UiLanguage.Turkish)
            {
                Check(Display.Files(23_992_367) == "23.992.367 dosya", "Türkischer Dateizähler");
                var group = new Row(TextExtension.T("GroupName", "1 MB"), "", true, 600, 12, 0, 1, .2, true, true, GroupParent: root);
                Check(Equals(new Display().Convert(group, typeof(string), "name", Display.Culture), "12 dosya (< 1 MB)"),
                    "Türkische Dateigruppe");
            }
            File.WriteAllBytes(path, new byte[1536]);
            await Until(() => window.Rows.Items.Count == 1 && window.Count.Text == sample.One, "Neue Datei nach dem Start");
            window.Search.Text = "absent";
            await Until(() => window.Count.Text == sample.NoMatch, "Suche ohne Treffer");
            window.Search.Text = profile switch
            {
                UiLanguage.SimpChinese => "北京照片",
                UiLanguage.Arabic => "صور",
                UiLanguage.Hebrew => "תמונות",
                UiLanguage.TradChinese => "臺北相片",
                UiLanguage.Korean => "서울 사진",
                UiLanguage.Vietnamese => "ảnh hà nội",
                UiLanguage.Polish => "łódź",
                UiLanguage.Ukrainian => "кам’янець",
                UiLanguage.Turkish => "Iğdır",
                UiLanguage.Swedish => "åäö",
                UiLanguage.Greek => "φωτογραφίες",
                UiLanguage.Czech => "příliš",
                UiLanguage.Romanian => "fișier_înregistrat",
                UiLanguage.Russian => "оРёЛ",
                _ => "été"
            };
            await Until(() => window.Count.Text == sample.Match && window.Rows.Items.Count == 1, "Akzente in der Suche");
            window.Rows.SelectedIndex = 0;
            var worker = window.WorkerId;
            Choose(MenuCommand(window, "Settings"));
            SelectLanguage(window, UiLanguage.German);
            Check(window.PageTitle.Text == "Einstellungen", "Manuell Deutsch wählen");
            SelectLanguage(window, profile);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(window.PageTitle.Text == sample.Settings &&
                (string)window.Back.ToolTip == sample.Escape &&
                AutomationProperties.GetItemStatus(LanguageButton(window, profile)) == sample.Selected &&
                await window.Saving && Preferences.Read(settings).Language == profile, "Sprachprofil " + profile);
            if (profile == UiLanguage.Italian)
                Check((string)window.SystemLanguage.Content == "Sistema", "Italienische Windows-Vorgabe");
            if (profile == UiLanguage.Dutch)
                Check((string)window.SystemLanguage.Content == "Systeem", "Niederländische Windows-Vorgabe");
            if (profile == UiLanguage.Polish)
                Check((string)window.SystemLanguage.Content == "Systemowy", "Polnische Windows-Vorgabe");
            if (profile == UiLanguage.Ukrainian)
                Check((string)window.SystemLanguage.Content == "Як у системі", "Ukrainische Windows-Vorgabe");
            if (profile == UiLanguage.Thai)
                Check((string)window.SystemLanguage.Content == "ระบบ", "Windows-Vorgabe Thai");
            if (profile == UiLanguage.SimpChinese)
                Check((string)window.SystemLanguage.Content == "系统", "Windows-Vorgabe SimpChinese");
            if (profile == UiLanguage.Korean)
                Check((string)window.SystemLanguage.Content == "시스템", "Windows-Vorgabe Korean");
            if (profile == UiLanguage.Arabic)
                Check((string)window.SystemLanguage.Content == "النظام" && window.FlowDirection == FlowDirection.RightToLeft &&
                    window.RecyclePath.FlowDirection == FlowDirection.LeftToRight, "Arabische Oberfläche mit LTR-Pfad");
            if (profile == UiLanguage.Hebrew)
                Check((string)window.SystemLanguage.Content == "מערכת" && window.FlowDirection == FlowDirection.RightToLeft &&
                    window.RecyclePath.FlowDirection == FlowDirection.LeftToRight, "Hebräische Oberfläche mit LTR-Pfad");
            if (profile == UiLanguage.TradChinese)
                Check((string)window.SystemLanguage.Content == "系統", "Traditionelles Chinesisch als Windows-Vorgabe");
            if (profile == UiLanguage.Japanese)
                Check((string)window.SystemLanguage.Content == "システム", "Windows-Vorgabe Japanisch");
            if (profile is UiLanguage.Turkish or UiLanguage.Indonesian or UiLanguage.Malay)
                Check((string)window.SystemLanguage.Content == "Sistem", "Windows-Vorgabe " + profile);
            if (profile == UiLanguage.Vietnamese)
                Check((string)window.SystemLanguage.Content == "Hệ thống", "Vietnamesische Windows-Vorgabe");
            if (profile == UiLanguage.Greek)
                Check((string)window.SystemLanguage.Content == "Σύστημα", "Griechische Windows-Vorgabe");
            if (profile == UiLanguage.Czech)
                Check((string)window.SystemLanguage.Content == "Systém", "Tschechische Windows-Vorgabe");
            if (profile == UiLanguage.Romanian)
                Check((string)window.SystemLanguage.Content == "Sistem", "Rumänische Windows-Vorgabe");
            if (profile == UiLanguage.Swedish)
                Check((string)window.SystemLanguage.Content == "System", "Schwedische Windows-Vorgabe");
            if (profile == UiLanguage.Russian)
                Check((string)window.SystemLanguage.Content == "Как в Windows", "Russische Windows-Vorgabe");
            Snapshot(window, "Settings" + profile);
            Press(window.Back);
            Check(window.WorkerId == worker && window.Bytes.Text == 1.5.ToString("N1", Display.Culture) + " " + sample.KB &&
                (window.Rows.SelectedItem as Row)?.FullPath == path, "Aktive Ansicht beibehalten");
            // Auch am schmalsten Rand müssen Aktion und Abbrechen nebeneinander passen.
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Apply(new(Scheme.Dark, 160, profile));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            foreach (var permanent in new[] { false, true })
            {
                Check(window.PrepareRowMenu(), "Kontextmenü " + profile);
                var items = window.Rows.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                Choose(items[permanent ? ^1 : ^2]);
                await Until(() => window.ConfirmRecycle.IsEnabled, "Löschvorschau " + profile);
                Check(window.RecyclePath.Text.Replace("\u200e", "") == path && (string)window.CancelRecycle.Content == sample.Cancel &&
                    (string)window.ConfirmRecycle.Content == (permanent ? sample.Delete : sample.Recycle),
                    "Bestätigung und vollständiges Ziel " + profile);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var cancel = window.CancelRecycle;
                var confirm = window.ConfirmRecycle;
                Check(cancel.IsFocused && cancel.MoveFocus(new(FocusNavigationDirection.Previous)) && confirm.IsFocused &&
                    confirm.MoveFocus(new(FocusNavigationDirection.Previous)) && cancel.IsFocused, "Rückwärts zwischen beiden Schaltflächen");
                if (profile is UiLanguage.Arabic or UiLanguage.Hebrew or UiLanguage.Japanese or UiLanguage.Korean or UiLanguage.SimpChinese or UiLanguage.TradChinese or UiLanguage.Thai or UiLanguage.Italian or UiLanguage.Dutch or UiLanguage.Polish or UiLanguage.Ukrainian or UiLanguage.Turkish or UiLanguage.Russian or UiLanguage.Swedish or UiLanguage.Czech or UiLanguage.Romanian or UiLanguage.Greek or UiLanguage.Indonesian or UiLanguage.Malay or UiLanguage.Vietnamese)
                    Snapshot(window.ActionCard, (permanent ? "Delete" : "Recycle") + profile, 1.5);
                var info = window.RecycleInfo;
                Check(info.ScrollableHeight > 0 && info.VerticalOffset == 0, "Langer Zielpfad beginnt oben");
                Check(KeyDown(cancel, Key.PageDown), "Bild ab im Dialog");
                await Until(() => info.VerticalOffset > 0, "Pfad lesen");
                Check(KeyDown(cancel, Key.Home), "Anfang im Dialog");
                await Until(() => info.VerticalOffset == 0, "Zurück zum Dateinamen");
                Check(KeyDown(cancel, Key.End), "Ende im Dialog");
                await Until(() => info.VerticalOffset >= info.ScrollableHeight - 1, "Pfadende sichtbar");
                Check(cancel.IsFocused, "Blättern erhält den Fokus");
                CheckCancellation(window, permanent ? Key.Enter : Key.Space);
                Check(File.ReadAllBytes(path).SequenceEqual(new byte[1536]), "Testdatei unverändert");
            }
            window.Close();
            Check(await window.Saving, "Profil gespeichert " + profile);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            window = Open(root, settings);
            await Until(() => window.Current?.Watching == true && window.Count.Text == sample.One, "Neustart mit manueller Sprache");
            Check(MainWindow.ProjectUrl.EndsWith(sample.Home) &&
                MainWindow.NotesUrl.Contains(sample.History + "#v"), "Links " + profile);
            window.Width = 580;
            window.Height = 510;
            window.Apply(new(Scheme.Dark, 160, profile));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            CheckButtonLabels(window);
            Snapshot(window, profile + "Narrow", 2);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Choose(MenuCommand(window, "Settings"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(window.LanguageLabel.Text == language.Name &&
                window.LanguageLabel.ActualWidth + 32 <= window.ChooseLanguage.ActualWidth,
                "Sprachname in einer Zeile bei 160 % · " + profile);
            Press(window.ChooseLanguage);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var previous = window.SystemLanguage;
            Check(window.LanguageFilter.MoveFocus(new(FocusNavigationDirection.Next)) && previous.IsKeyboardFocused, "Tab auf System");
            foreach (var button in window.LanguageOptions.Children.OfType<Button>().Skip(1))
            {
                Check(previous.MoveFocus(new(FocusNavigationDirection.Next)) && button.IsKeyboardFocused,
                    "Tab zur Sprache " + button.Tag);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var position = button.TranslatePoint(new Point(button.FlowDirection == window.PageScroll.FlowDirection ? 0 : button.ActualWidth, 0), window.PageScroll);
                Check(position.X >= 0 && position.Y >= 0 &&
                    position.X + button.ActualWidth <= window.PageScroll.ViewportWidth + 1 &&
                    position.Y + button.ActualHeight <= window.PageScroll.ViewportHeight + 1,
                    "Sprachwahl im sichtbaren Bereich " + button.Tag);
                previous = button;
            }
            SelectLanguage(window, UiLanguage.Auto);
            Check(window.PageTitle.Text == "Settings", "Automatik wiederhergestellt");
            window.Close();
            Check(await window.Saving && Preferences.Read(settings).Language == UiLanguage.Auto, "Automatik gespeichert");
        }
        finally { CultureInfo.CurrentUICulture = original; }
        Console.WriteLine($"{profile}, Zahlen, Suche, Links und beide Löschabbrüche geprüft.");
    }

    static async Task ReadModeStorage(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, "Schutz")).FullName;
        var file = Path.Join(root, "Probe.txt");
        File.WriteAllText(file, "Test");
        var profile = Path.Join(temp, "Schutz.txt");
        Check(!Preferences.Read(profile).ReadOnly, "Ohne Profil normal starten");
        File.WriteAllLines(profile, ["Dark", "110", "German", "", "Group1M"]);
        Check(Preferences.Read(profile) == new Preferences(Scheme.Dark, 110, UiLanguage.German, GroupBelow: 1 << 20),
            "Altprofil ohne Sperre lesen");
        File.WriteAllLines(profile, ["Dark", "110", "German", "", "Group1M", "Unknown"]);
        Check(Preferences.Read(profile).ReadOnly, "Unbekannte Sperre nicht übergehen");
        File.WriteAllLines(profile, ["?", "-10", "", "", "", "ReadOnly"]);
        Check(Preferences.Read(profile) == new Preferences(ReadOnly: true), "Defekte Anzeigeeinstellungen heben Lesemodus nicht auf");
        foreach (var size in Preferences.GroupSizes.Values)
        {
            var saved = new Preferences(Scheme.Light, 120, UiLanguage.English, GroupBelow: size, ReadOnly: true);
            Check(saved.Save(profile) && Preferences.Read(profile) == saved, "Lesemodus mit jeder Gruppierungsgröße");
            var edits = await Task.WhenAll(Task.Run(() => Preferences.Edit(profile, p => p with { Zoom = 130 })),
                Task.Run(() => Preferences.Edit(profile, p => p with { ReadOnly = false })));
            Check(edits.All(ok => ok) && Preferences.Read(profile) == (saved with { Zoom = 130, ReadOnly = false }),
                "Paralleler Zoom und Entsperrung");
        }

        static void SetMode(MainWindow window, bool enabled)
        {
            window.ReadMode.IsChecked = enabled;
            window.ReadMode.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent));
        }

        Check(new Preferences().Save(profile), "Entsperrtes Profil");
        using (File.Open(profile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var guarded = Open(root, profile);
            await Until(() => guarded.AutomaticUpdates.IsEnabled && guarded.Rows.Items.Count == 1, "Gesperrtes Profil beim Start");
            guarded.Rows.SelectedIndex = 0;
            Check(guarded.ReadMode.IsChecked == true && guarded.Title.EndsWith(" · Lesemodus") &&
                KeyDown(guarded.Rows, System.Windows.Input.Key.Delete) && !guarded.RecyclePanel.IsVisible && File.Exists(file),
                "Bei Lesefehler keine Löschung anbieten");
            guarded.Close();
            await guarded.Saving;
        }
        Check(!Preferences.Read(profile).ReadOnly, "Lesefehler verändert kein Profil");
        var launch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false,
            Launch = info =>
            {
                if (info.ArgumentList.Contains("--new-window"))
                    launch.TrySetResult(Preferences.Read(profile).ReadOnly);
            }
        };
        w.Show();
        await Until(() => w.AutomaticUpdates.IsEnabled && w.Rows.Items.Count == 1, "Speichertest bereit");
        Choose(MenuCommand(w, "Settings"));
        await Until(() => w.ReadMode.IsVisible, "Lesemodus in Einstellungen");
        using (File.Open(profile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            SetMode(w, true);
            Check(!await w.Saving && !Preferences.Read(profile).ReadOnly, "Gesperrter Austausch erhält das alte Profil");
            await Until(() => w.ReadModeWarning.IsVisible && w.Status.Text == TextExtension.T("SaveError"), "Nur lokal wirksame Sperre melden");
            Check(w.ReadMode.IsChecked == true && w.Title.EndsWith(" · Lesemodus"), "Schutz im aktuellen Fenster bleibt aktiv");
            Press(w.Back);
            w.Rows.SelectedIndex = 0;
            ShiftDelete(w);
            Check(!w.RecyclePanel.IsVisible && File.ReadAllText(file) == "Test", "Schutz auch nach Speicherfehler");
        }
        Choose(MenuCommand(w, "Settings"));
        await Until(() => w.ReadModeWarning.IsVisible, "Speicherhinweis beim Wiederöffnen");
        SetMode(w, false);
        Check(await w.Saving, "Nach Freigabe speichern");
        await Until(() => !w.ReadModeWarning.IsVisible, "Warnung zurückgesetzt");
        using (File.Open(profile + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            SetMode(w, true);
            SetMode(w, false);
            SetMode(w, true);
            Press(w.Back);
            Choose(MenuCommand(w, "NewWindow"));
            await Task.Delay(150);
            Check(!launch.Task.IsCompleted && !w.Saving.IsCompleted, "Neues Fenster wartet auf das Profil");
        }
        await Until(() => launch.Task.IsCompleted, "Neues Fenster nach Speicherung");
        Check(await launch.Task && await w.Saving && Preferences.Read(profile).ReadOnly && w.ReadMode.IsChecked == true,
            "Neues Fenster liest die letzte Wahl");
        w.Close();
        var reopened = Open(root, profile);
        await Until(() => reopened.AutomaticUpdates.IsEnabled && reopened.Rows.Items.Count == 1, "Erneuter Start nach Speicherung");
        Check(reopened.ReadMode.IsChecked == true && reopened.Title.EndsWith(" · Lesemodus") &&
            File.ReadAllText(file) == "Test", "Gespeicherte Wahl und Daten nach Neustart");
        reopened.Close();
        await reopened.Saving;
        Console.WriteLine("Lesemodus mit Altprofil, Sperre, Schreibfehler, konkurrierenden Einstellungen und Neustart geprüft.");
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
            var blocked = Task.Run(() => Preferences.Read(file));
            Check(dark.Save(other) && Preferences.Read(other) == dark, "Unabhängiges Profil trotz Sperre speichern");
            Check(!await waiting, "Belegte Schreibsperre begrenzt abwarten");
            Check(await blocked == new Preferences(ReadOnly: true), "Lesemodus nach Ablauf der Sperrfrist");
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
        SelectLanguage(first, UiLanguage.English);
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
            SelectLanguage(first, UiLanguage.German);
            Check(!await first.Saving && first.PageTitle.Text == "Einstellungen", "Sprachwechsel trotz gesperrtem Profil");
            await Until(() => first.Status.Text == TextExtension.T("SaveError"), "Sichtbarer Speicherfehler");
        }
        Check(File.ReadAllText(settings) == original, "Gesperrtes Profil bleibt erhalten");

        Press(second.Larger);
        Check(await second.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 130, UiLanguage.English, GroupBelow: 10 << 20),
            "Anderes Fenster nach Freigabe speichern");
        SelectLanguage(first, UiLanguage.German);
        first.Close();
        second.Close();
        Check(await first.Saving && Preferences.Read(settings) == new Preferences(Scheme.Dark, 130, UiLanguage.German, GroupBelow: 10 << 20),
            "Gleiche Auswahl nach Speicherfehler wiederholen und sofort schließen");

        var reopened = Open(root, settings);
        await Until(() => reopened.Current?.Watching == true, "Gemeinsames Profil nach Neustart");
        Check(reopened.LanguageOptions.Children.Count == 1, "Start nur mit der Systemoption");
        Choose(MenuCommand(reopened, "Settings"));
        Check(reopened.LanguageOptions.Children.Count == 1 + LanguageCatalog.Current.Options.Length &&
            reopened.PageTitle.Text == "Einstellungen" &&
            AutomationProperties.GetItemStatus(LanguageButton(reopened, UiLanguage.German)) == TextExtension.T("Selected") &&
            AutomationProperties.GetItemStatus(reopened.Group10M) == TextExtension.T("Selected") &&
            reopened.DarkMode.Background == reopened.Resources["Primary"] && (string)reopened.Zoom.Content == "130 %",
            "Neustart übernimmt alle gespeicherten Felder");
        reopened.Close();
    }
}
