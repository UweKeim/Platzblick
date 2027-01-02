using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Platzblick;

static partial class Program
{
    sealed class FeedbackHandler : HttpMessageHandler
    {
        const string endpoint = "https://platzblick.uwe.co/api/feedback";
        internal const string Receipt = """{"ok":true,"reference":"PB-012345ABCDEF"}""";
        internal string? Catalog = """
            {"issues":[{"number":12,"title":"Suchfilter search filter","state":"open","fixedIn":null},
              {"number":15,"title":"Suchfilter search filter","state":"closed","fixedIn":"0.5.0"},
              {"number":0,"title":"Suchfilter search filter","state":"open"},
              {"number":16,"title":"Suchfilter search filter","state":"closed","fixedIn":"1.0.0?evil=1"}]}
            """;
        internal readonly List<byte[]> Posts = [];
        internal int Gets;
        internal bool BadRequest;
        internal bool Block;
        internal string Reply = Receipt;
        internal int Code = 200;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.OriginalString == endpoint + "/issues" && request.Content == null)
            {
                Interlocked.Increment(ref Gets);
                return new(HttpStatusCode.OK) { Content = new StringContent(Catalog ?? throw new HttpRequestException()) };
            }
            if (request.Method != HttpMethod.Post || request.RequestUri!.OriginalString != endpoint ||
                request.Content?.Headers.ContentType?.MediaType != "application/json")
            {
                BadRequest = true;
                throw new HttpRequestException();
            }
            Posts.Add(await request.Content.ReadAsByteArrayAsync(token));
            if (Block) await Task.Delay(Timeout.Infinite, token);
            if (Code == 0) throw new HttpRequestException();
            var response = new HttpResponseMessage((HttpStatusCode)Code) { Content = new StringContent(Reply) };
            if (Code == 429) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(27));
            return response;
        }
    }

    static BitmapSource Pixels(int width, int height, bool noise = false)
    {
        var pixels = new byte[width * height * 4];
        if (noise) new Random(21).NextBytes(pixels);
        else Array.Fill(pixels, (byte)255);
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    static void WriteImage(string path, BitmapSource source, BitmapEncoder encoder)
    {
        using var file = File.Create(path);
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(file);
    }

    static BitmapSource Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return new FormatConvertedBitmap(decoder.Frames.Single(), PixelFormats.Bgra32, null, 0);
    }

    static void CheckMask(BitmapSource image)
    {
        int Pixel(int x, int y)
        {
            int[] color = new int[1];
            image.CopyPixels(new Int32Rect(x, y, 1, 1), color, 4, 0);
            return color[0];
        }
        Check(Pixel(5, 5) == -1 && Pixel(301, 201) == unchecked((int)0xff000000) &&
            Pixel(499, 299) == unchecked((int)0xff000000), "Undurchsichtige Schwärzung im Bild");
    }

    static async Task DiagnosticTests(string temp, string root, string image, UiLanguage language)
    {
        bool de = language == UiLanguage.German;
        var settings = Path.Join(temp, "Diagnostics-" + language);
        var file = settings + ".updates.json";
        File.WriteAllText(file, JsonSerializer.Serialize(new { Seen = MainWindow.CurrentVersion, Automatic = false }));
        var handler = new FeedbackHandler();
        using var http = new HttpClient(handler);
        string? link = null;
        async Task<MainWindow> Start()
        {
            var window = new MainWindow(root, new FakeUpdates(), settings)
            {
                FeedbackApi = new FeedbackClient { Http = http }, Launch = info => link = info.FileName, ShowActivated = false
            };
            window.Show();
            await Until(() => window.AutomaticUpdates.IsEnabled && window.Current?.Watching == true &&
                !window.Current.Scanning, "Protokolleinstellung geladen");
            window.Apply(new(de ? Scheme.Dark : Scheme.Light, de ? 160 : 100, language));
            if (de) { window.Width = 580; window.Height = 510; }
            return window;
        }
        var w = await Start();
        var deletion = TextExtension.T("LogDelete");
        async Task Toggle(bool enabled, bool saved = true)
        {
            w.Diagnostics.IsChecked = enabled;
            w.Diagnostics.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            if (!enabled) Check(w.LogPreview.Text == "" && w.AttachLog.IsChecked == false, "Sofort geleert");
            Check(await w.Saving == saved, "Speicherstatus");
            await Until(() => w.Diagnostics.IsEnabled, "Protokollschalter");
            Check(w.Diagnostics.IsChecked == (enabled && saved), "Wirksame Einstellung");
        }

        Choose(MenuCommand(w, "Settings"));
        Check(w.Diagnostics.IsChecked == false, "Alte Profile ohne Protokollierung");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) await Toggle(true, false);
        w.RecordError(ErrorArea.Scan);
        await Toggle(true);
        Check(UpdateSettings.Read(settings).Diagnostics && w.ShowLog.Visibility == Visibility.Collapsed, "Erst ab Zustimmung");
        w.RecordError(ErrorArea.Start);
        w.Close();
        w = await Start();
        Check(w.Diagnostics.IsChecked == true && w.ShowLog.Visibility == Visibility.Collapsed, "Nur Einstellung bleibt");
        w.Rows.SelectedIndex = 0;
        var row = (Platzblick.Core.Row)w.Rows.SelectedItem;
        using (File.Open(row.FullPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            w.BeginRecycle(row, true);
            await Until(() => w.RecyclePanel.IsVisible && !w.ConfirmRecycle.IsVisible, "Gesperrte Testdatei");
            Press(w.CancelRecycle);
        }
        Check(File.Exists(row.FullPath) && w.ShowLog.Visibility == Visibility.Visible, "Löschfehler ohne Datenverlust");
        Choose(MenuCommand(w, "FeedbackMenu"));
        await Until(() => w.PrivateOptions.Children.Count >= 5, "Zusätzliche Angaben");
        await w.LoadImage(Path.Join(temp, "Geheim.png"));
        Check(w.ShowLog.IsVisible && !w.LogOptions.IsVisible, "Bildfehler protokolliert");
        Press(w.ShowLog);
        Check(w.LogPreview.Text.Contains(TextExtension.T("LogImage")) && w.LogPreview.Text.Contains(deletion) &&
            !w.LogPreview.Text.Contains("Geheim") && !w.LogPreview.Text.Contains(row.Name), "Keine Dateinamen");
        w.AttachLog.IsChecked = true;
        Press(w.ShowLog);
        Check(w.AttachLog.IsChecked == false && w.LogPreview.Text == "", "Zuklappen widerruft die Auswahl");
        for (int i = 0; i < 10; i++) w.RecordError(ErrorArea.Delete, new IOException("Geheim", i + 1));
        Press(w.ShowLog);
        var preview = w.LogPreview.Text;
        Check(preview.Split('\n').Length == 8 && preview.Contains("0x00000003") && preview.EndsWith("0x0000000A") &&
            preview.Contains(deletion) && !preview.Contains("Geheim") &&
            !preview.Contains("0x00000002") && w.AttachLog.IsChecked == false, "Begrenzte Vorschau ohne Freitext");
        w.FeedbackMessage.Text = "Beispiel für einen Fehler";
        handler.Code = 503;
        Press(w.SendFeedback);
        await Until(() => handler.Posts.Count == 1 && w.SendFeedback.IsVisible, "Vorschau alleine sendet nichts mit");
        using (var plain = JsonDocument.Parse(handler.Posts[0]))
            Check(!plain.RootElement.TryGetProperty("environment", out _), "Kein automatischer Versand");
        w.AttachLog.IsChecked = true;
        Press(w.PublicMode);
        Press((Button)w.FeedbackCategories.Children[0]);
        await Until(() => link != null, "GitHub-Formular");
        Check(!link!.Contains("environment") && !w.AttachLog.IsVisible, "Keine Diagnose in GitHub");
        Press(w.PrivateMode);
        Press(w.ShowLog);
        Check(w.AttachLog.IsChecked == false && w.LogPreview.Text.EndsWith(TextExtension.T("LogFeedback")), "Wechsel und Fehlversuch");
        await w.LoadImage(image);
        Press(w.MoreDetails);
        foreach (CheckBox item in w.PrivateOptions.Children) item.IsChecked = true;
        var selected = string.Join("\n", w.PrivateOptions.Children.Cast<CheckBox>().Select(x => (string)x.Content));
        w.AttachLog.IsChecked = true;
        preview = w.LogPreview.Text;
        w.RecordError(ErrorArea.Update, new IOException("Später", 123));
        w.AttachLog.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(w, "Log-" + language, 1.5);
        handler.Block = true;
        Press(w.SendFeedback);
        await Until(() => handler.Posts.Count == 2 && w.CancelFeedback.IsVisible, "Senden mit Protokoll");
        Press(w.CancelFeedback);
        await Until(() => w.SendFeedback.IsVisible, "Abbruch mit Protokoll");
        Check(w.AttachLog.IsChecked == true && w.LogPreview.Text == preview, "Ausschnitt nach Abbruch unverändert");
        Press(w.Back);
        Choose(MenuCommand(w, "FeedbackMenu"));
        Check(w.AttachLog.IsChecked == true && w.LogPreview.Text == preview, "Dieselbe private Meldung wieder geöffnet");
        handler.Block = false;
        Press(w.SendFeedback);
        await Until(() => handler.Posts.Count == 3 && w.SendFeedback.IsVisible, "Fehlversuch mit Protokoll");
        handler.Code = 200;
        Press(w.SendFeedback);
        await Until(() => w.NewFeedback.IsVisible, "Bestätigung mit Protokoll");
        using var report = JsonDocument.Parse(handler.Posts[1]);
        var details = report.RootElement.GetProperty("environment").GetString()!;
        Check(details == selected + "\n" + preview && details.Length <= 600 &&
            report.RootElement.TryGetProperty("image", out _) && handler.Posts.Skip(2).All(body => body.SequenceEqual(handler.Posts[1])),
            "Exakte Vorschau, alle Angaben, Bild und identischer Wiederholungsversuch");
        Press(w.NewFeedback);
        Check(w.AttachLog.IsChecked == false && !w.LogOptions.IsVisible, "Keine Übernahme in die nächste Meldung");
        Press(w.ShowLog);
        w.AttachLog.IsChecked = true;
        Press(w.Back);
        Choose(MenuCommand(w, "Settings"));
        await Toggle(false);
        Check(!UpdateSettings.Read(settings).Diagnostics && w.ShowLog.Visibility == Visibility.Collapsed, "Deaktivierung gespeichert");
        w.Close();
    }

    static async Task PrivateFeedbackTests(string temp)
    {
        PublicIssue[] examples = [new(1, "Esta opción para comparar", "open", null), new(2, "Análisis lento", "open", null)];
        Check(FeedbackClient.Similar(examples, "Para esta función de análisis", "es").Single().Number == 2,
            "Spanische Füllwörter erzeugen keine Vorschläge");
        PublicIssue[] pt = [new(1, "Esta opção para comparar", "open", null), new(2, "Análise lenta", "open", null)];
        Check(FeedbackClient.Similar(pt, "Para esta função de análise", "pt").Single().Number == 2,
            "Portugiesische Füllwörter erzeugen keine Vorschläge");
        PublicIssue[] it = [new(1, "Questa opzione nella ricerca", "open", null), new(2, "Analisi lenta", "open", null)];
        Check(FeedbackClient.Similar(it, "Questa modifica nella funzione di analisi", "it").Single().Number == 2,
            "Italienische Füllwörter erzeugen keine Vorschläge");
        PublicIssue[] nl = [new(1, "Deze optie wordt niet getoond", "open", null), new(2, "De scan is traag", "open", null)];
        Check(FeedbackClient.Similar(nl, "Deze scan wordt niet gestart", "nl").Single().Number == 2,
            "Niederländische Füllwörter erzeugen keine Vorschläge");
        PublicIssue[] pl = [new(1, "Które opcje działają jeszcze", "open", null), new(2, "Błąd skanowania", "open", null)];
        Check(FeedbackClient.Similar(pl, "Które czynności powodują jeszcze błąd?", "pl").Single().Number == 2,
            "Polnische Füllwörter erzeugen keine Vorschläge");
        PublicIssue[] uk = [new(1, "Коли можна змінити мову?", "open", null), new(2, "Помилка сканування", "open", null)];
        Check(FeedbackClient.Similar(uk, "Коли можна почати сканування?", "uk").Single().Number == 2,
            "Ukrainische Füllwörter erzeugen keine Vorschläge");
        PublicIssue[] apostrophe = [new(1, "Об’єкт не знайдено", "open", null)];
        foreach (var word in new[] { "Об’єкт", "ОБ'ЄКТ", "обʼєкт" })
            Check(FeedbackClient.Similar(apostrophe, word, "uk").Single().Number == 1, "Ukrainischer Apostroph");
        PublicIssue[] tr = [new(1, "PLATZBLICK NASIL kaydedilir?", "open", null), new(2, "IŞIK ayarı", "open", null),
            new(3, "İZİN hatası", "open", null)];
        Check(FeedbackClient.Similar(tr, "Nasıl ışık kullanılır?", "tr").Single().Number == 2 &&
            FeedbackClient.Similar(tr, "Nasıl izin verilir?", "tr").Single().Number == 3 &&
            !FeedbackClient.Similar(tr, "PLATZBLICK NASIL işik ızın", "tr").Any(), "Türkische Groß- und Kleinschreibung und Füllwörter");
        PublicIssue[] ru = [new(1, "Когда уже можно открыть настройки?", "open", null), new(2, "Учёт занятого места", "open", null),
            new(3, "Черный экран", "open", null)];
        Check(FeedbackClient.Similar(ru, "Когда нужен УЧЕТ?", "ru").Single().Number == 2 &&
            FeedbackClient.Similar(ru, "Можно ли включить ЧЁРНЫЙ?", "ru").Single().Number == 3 &&
            FeedbackClient.Similar(ru, "Когда нужен УЧЕ\u0308Т?", "ru").Single().Number == 2 &&
            !FeedbackClient.Similar(ru, "Когда уже можно?", "ru").Any(), "Russische Groß- und Kleinschreibung, ё/е und Füllwörter");
        PublicIssue[] id = [new(1, "Saya sudah", "open", null), new(2, "Pemindaian", "open", null)];
        Check(FeedbackClient.Similar(id, "Saya sudah PEMINDAIAN", "id").Single().Number == 2 &&
            !FeedbackClient.Similar(id, "SAYA sudah", "id").Any(), "Indonesische Füllwörter");
        PublicIssue[] zhHant = [new(1, "搜尋結果", "open", null), new(2, "掃描", "open", null)];
        Check(FeedbackClient.Similar(zhHant, "無法搜尋檔案", "zh-hant").Single().Number == 1 &&
            FeedbackClient.Similar(zhHant, "掃描時停止", "zh-hant").Single().Number == 2 &&
            !FeedbackClient.Similar(zhHant, "搜", "zh-hant").Any(), "Traditionelles Chinesisch ohne Wortabstand");
        PublicIssue[] ja = [new(1, "検索結果", "open", null), new(2, "スキャン", "open", null)];
        Check(FeedbackClient.Similar(ja, "検索できません", "ja").Single().Number == 1 &&
            FeedbackClient.Similar(ja, "再ｽｷｬﾝ中に停止", "ja").Single().Number == 2 &&
            !FeedbackClient.Similar(ja, "検", "ja").Any(), "Japanisch ohne Wortabstand und mit halber Zeichenbreite");
        PublicIssue[] hans = [new(1, "磁盘", "open", null), new(2, "磁铁", "open", null)];
        Check(FeedbackClient.Similar(hans, "更新后无法扫描磁盘空间", "zh-hans").Single().Number == 1 &&
            !FeedbackClient.Similar(hans, "磁", "zh-hans").Any(), "Vereinfachtes Chinesisch ohne Wortgrenzen");
        PublicIssue[] ko = [new(1, "폴더", "open", null), new(2, "폴드", "open", null)];
        Check(FeedbackClient.Similar(ko, "사진폴더를 열 수 없습니다".Normalize(System.Text.NormalizationForm.FormD), "ko").Single().Number == 1 &&
            !FeedbackClient.Similar(ko, "폴", "ko").Any(), "Koreanische Silben und angehängte Partikel");
        PublicIssue[] th = [new(1, "ข้อมูล", "open", null), new(2, "ขอมูล", "open", null)];
        Check(FeedbackClient.Similar(th, "เปิดข้อมูลไม่ได้", "th").Single().Number == 1 &&
            !FeedbackClient.Similar(th, "ขอ", "th").Any(), "Thai mit Tonzeichen und ohne Wortabstand");
        PublicIssue[] ms = [new(1, "Saya tidak", "open", null), new(2, "Imbasan", "open", null)];
        Check(FeedbackClient.Similar(ms, "Saya tidak dapat memulakan IMBASAN", "ms").Single().Number == 2 &&
            !FeedbackClient.Similar(ms, "SAYA tidak", "ms").Any(), "Malaiische Suche und Füllwörter");
        PublicIssue[] vi = [new(1, "Tôi không", "open", null), new(2, "Quét", "open", null)];
        Check(FeedbackClient.Similar(vi, "Tôi không thể QUÉT".Normalize(System.Text.NormalizationForm.FormD), "vi").Single().Number == 2 &&
            !FeedbackClient.Similar(vi, "TÔI không", "vi").Any(), "Vietnamesische Suche und Füllwörter");
        PublicIssue[] el = [new(1, "Γιατί τώρα", "open", null), new(2, "Φάκελος", "open", null)];
        Check(FeedbackClient.Similar(el, "Γιατί ΦΑΚΕΛΟΣ;", "el").Single().Number == 2 &&
            FeedbackClient.Similar(el, "φα\u0301κελοσ", "el").Single().Number == 2 &&
            !FeedbackClient.Similar(el, "\ud800", "el").Any() &&
            !FeedbackClient.Similar(el, "ΓΙΑΤΙ τώρα", "el").Any(), "Griechische Akzente, Sigma und Füllwörter");
        PublicIssue[] cs = [new(1, "Proč není", "open", null), new(2, "Složka", "open", null)];
        PublicIssue[] ro = [new(2, "Fișier", "open", null)];
        Check(FeedbackClient.Similar(ro, "Când este FIS\u0326IER?", "ro").Single().Number == 2 &&
            FeedbackClient.Similar(ro, "Fişier", "ro").Single().Number == 2 &&
            !FeedbackClient.Similar(ro, "\ud800", "ro").Any() &&
            !FeedbackClient.Similar(ro, "Când este", "ro").Any(), "Rumänische Diakritika und Füllwörter");
        Check(FeedbackClient.Similar(cs, "Proč není SLOZ\u030CKA?", "cs").Single().Number == 2 &&
            !FeedbackClient.Similar(cs, "\ud800", "cs").Any() &&
            !FeedbackClient.Similar(cs, "Proč není", "cs").Any(), "Tschechische Akzente und Füllwörter");
        PublicIssue[] sv = [new(1, "Varför går det inte?", "open", null), new(2, "Återställ vyn", "open", null),
            new(3, "Ändra språk", "open", null), new(4, "Öppna mappen", "open", null)];
        Check(FeedbackClient.Similar(sv, "Varför inte ÅTERSTÄLL?", "sv").Single().Number == 2 &&
            FeedbackClient.Similar(sv, "A\u0308NDRA", "sv").Single().Number == 3 &&
            FeedbackClient.Similar(sv, "ÖPPNA", "sv").Single().Number == 4 &&
            !FeedbackClient.Similar(sv, "Varför går det inte?", "sv").Any() &&
            !FeedbackClient.Similar(sv, "Oppna", "sv").Any(), "Schwedische Buchstaben und Füllwörter");
        var root = Directory.CreateDirectory(Path.Join(temp, "Eigene Daten")).FullName;
        var path = Path.Join(root, "Lokales Bild.png");
        File.WriteAllText(path, "kein Bild");
        var large = Path.Join(root, "Groß.jpg");
        WriteImage(large, Pixels(5000, 1700), new JpegBitmapEncoder());
        var resized = FeedbackImage.Load(large);
        Check(resized.PixelWidth <= 4096 && resized.PixelHeight * resized.PixelWidth <= 8_000_000, "Große JPEG-Datei");
        var compressed = FeedbackImage.Encode(Pixels(1300, 1000, true));
        Check(compressed.Length <= 2 * 1024 * 1024 && Decode(compressed).PixelWidth < 1300, "PNG-Größenlimit");
        string email = "test" + (char)64 + "example.invalid";
        Check(FeedbackClient.ValidEmail(email) && !FeedbackClient.ValidEmail("Name <" + email + ">") &&
            !FeedbackClient.ValidEmail(email + "\n") && !FeedbackClient.ValidEmail("ä" + email) &&
            !FeedbackClient.ValidEmail(new string('a', 255) + email), "Kontaktadresse");
        foreach (var language in LanguageCatalog.Current.Options)
        {
            var lang = language.Profile;
            var languageCode = language.Code;
            var history = language.History;
            var handler = new FeedbackHandler();
            using var http = new HttpClient(handler);
            var api = new FeedbackClient { Http = http };
            var settings = Path.Join(temp, "Privat-" + languageCode);
            string? link = null;
            var w = new MainWindow(root, Prepared(settings), settings)
            {
                FeedbackApi = api, Launch = info => link = info.FileName, ShowActivated = false
            };
            w.Show();
            await Until(() => w.Current?.Watching == true, "Privater Entwurf");
            w.Apply(new(Scheme.Light, 100, lang));
            Choose(MenuCommand(w, "FeedbackMenu"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.PrivateForm.IsVisible && !w.PublicForm.IsVisible && handler.Gets == 0, "Privat und ohne Netz starten");
            Check(w.FeedbackMessage.MoveFocus(new(FocusNavigationDirection.Next)) && w.FeedbackEmail.IsFocused, "Eingaben per Tab");
            Snapshot(w, "Private-" + lang);
            foreach (var value in new[] { "", "123456789 ", new string('a', 4001) })
            {
                w.FeedbackMessage.Text = value;
                Press(w.SendFeedback);
                Check(w.FeedbackStatus.Text == TextExtension.T("FeedbackLength"), "Nachrichtenlänge");
            }
            async Task CheckTranslation(string key, string argument = "")
            {
                if (lang != UiLanguage.German) return;
                int sent = handler.Posts.Count;
                foreach (var target in new[] { UiLanguage.Italian, UiLanguage.Dutch, UiLanguage.Polish, UiLanguage.Ukrainian, UiLanguage.Turkish, UiLanguage.Russian, UiLanguage.Swedish, UiLanguage.Czech, UiLanguage.Romanian, UiLanguage.Greek, UiLanguage.Indonesian, UiLanguage.Malay, UiLanguage.Vietnamese, UiLanguage.Thai, UiLanguage.Japanese, UiLanguage.Korean, UiLanguage.SimpChinese, UiLanguage.TradChinese, UiLanguage.Arabic, UiLanguage.Hebrew })
                {
                    Press(w.Back);
                    w.Apply(new(Scheme.Light, 100, target));
                    Choose(MenuCommand(w, "FeedbackMenu"));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Check(w.FeedbackStatus.IsVisible && w.FeedbackStatus.Text == TextExtension.T(key, argument),
                        $"Rückmeldung nach Rückkehr · {target} · {key} · {w.FeedbackStatus.Text}");
                }
                w.Apply(new(Scheme.Light, 100, lang));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(w.FeedbackStatus.Text == TextExtension.T(key, argument) && handler.Posts.Count == sent,
                    "Rückmeldung neu übersetzt, kein neuer Versand · " + key);
            }
            w.FeedbackMessage.Clear();
            Press(w.SendFeedback);
            await CheckTranslation("FeedbackLength");
            w.FeedbackMessage.Text = lang == UiLanguage.Indonesian ? "  Suchfilter search filter – pemindaian  " : lang == UiLanguage.Greek ? "  Suchfilter search filter – φάκελος  " : lang == UiLanguage.Swedish ? "  Suchfilter search filter – ÅÄÖ  " : lang == UiLanguage.Russian ? "  Suchfilter search filter – отчёт  " : "  Suchfilter search filter – приват  ";
            w.FeedbackEmail.Text = "ungültig";
            Press(w.SendFeedback);
            Check(handler.Posts.Count == 0 && w.FeedbackStatus.Text == TextExtension.T("FeedbackBadEmail"), "Keine ungültigen Daten senden");
            w.FeedbackEmail.Text = email;
            await Until(() => w.IssueMatches.Children.Count == 4, "Lokale Vorschläge und gültige Version");
            if (lang is not (UiLanguage.German or UiLanguage.English))
            {
                var draft = w.FeedbackMessage.Text;
                w.Apply(new(Scheme.Light, 100, UiLanguage.German));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var fixedLink = (Button)w.IssueMatches.Children[2];
                Check((string)fixedLink.ToolTip == "https://platzblick.uwe.co/de/versionen/#v0.5.0" &&
                    w.FeedbackMessage.Text == draft && w.FeedbackEmail.Text == email && handler.Gets == 1 &&
                    handler.Posts.Count == 0, "Sprachwechsel im Entwurf · " + fixedLink.ToolTip);
                w.Apply(new(Scheme.Light, 100, lang));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            var matches = w.IssueMatches.Children.Cast<Button>().ToArray();
            Press(matches[0]);
            await Until(() => link == "https://github.com/UweKeim/Platzblick/issues/12", "Öffentliche Meldung");
            Press(matches[2]);
            await Until(() => link == "https://platzblick.uwe.co" + history + "#v0.5.0", "Freigegebene Version");
            if (lang == UiLanguage.German)
            {
                await w.LoadImage(path);
                Check(w.Preview.Source == null && w.FeedbackStatus.Text == TextExtension.T("ImageError"), "Defektes Bild");
                WriteImage(path, Pixels(800, 400), new PngBitmapEncoder());
            }
            await w.LoadImage(path);
            Press(w.RemoveImage);
            Check(!w.ImageEditor.IsVisible && w.Preview.Source == null, "Bild entfernt");
            await w.LoadImage(path);
            w.Width = 580;
            w.Height = 510;
            w.Apply(new(Scheme.Dark, 160, lang));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.Preview.RenderSize == w.MaskCanvas.RenderSize && w.MaskCanvas.ActualWidth > 0, "Bildmaße bei Zoom");
            w.SimilarIssues.BringIntoView();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Snapshot(w, "Similar-" + lang, 1.5);
            var size = w.MaskCanvas.RenderSize;
            w.Redact(new Rect(.375 * size.Width, .5 * size.Height, .25 * size.Width, .25 * size.Height));
            CheckMask((WriteableBitmap)w.Preview.Source!);
            w.Preview.BringIntoView();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Snapshot(w, "PrivateMask-" + lang, 1.5);
            Press(w.MoreDetails);
            ((CheckBox)w.PrivateOptions.Children[0]).IsChecked = true;
            Press(w.PublicMode);
            Press((Button)w.FeedbackCategories.Children[0]);
            await Until(() => link == "https://github.com/UweKeim/Platzblick/issues/new?template=bug-" + languageCode + ".yml",
                "Privater Entwurf bleibt lokal");
            Press(w.PrivateMode);
            Check(handler.Gets == 1 && handler.Posts.Count == 0 && !handler.BadRequest, "Katalog ohne Eingaben");
            ((RadioButton)w.PrivateKinds.Children[2]).IsChecked = true;
            handler.Block = true;
            Press(w.SendFeedback);
            Press(w.SendFeedback);
            await Until(() => handler.Posts.Count == 1 && w.CancelFeedback.IsVisible, "Doppelklick");
            if (lang == UiLanguage.English) Press(w.CancelFeedback);
            else Check(KeyDown(w, Key.Escape), "Abbruch per Escape");
            await Until(() => w.SendFeedback.IsVisible && w.FeedbackStatus.Text == TextExtension.T("FeedbackCancelled"), "Abbruchstatus");
            handler.Block = false;
            Check(handler.Posts.Count == 1 && w.Preview.Source != null && w.FeedbackEmail.Text == email, "Entwurf erhalten");
            Press(w.Back);
            Choose(MenuCommand(w, "FeedbackMenu"));
            async Task Submit(int code, string key, string body = FeedbackHandler.Receipt)
            {
                handler.Code = code;
                handler.Reply = body;
                int count = handler.Posts.Count;
                Press(w.SendFeedback);
                await Until(() => handler.Posts.Count > count && !w.CancelFeedback.IsVisible, "Antwort " + code);
                Check(w.FeedbackStatus.Text == TextExtension.T(key, code == 429 ? "27" : "PB-012345ABCDEF"), "Rückmeldung " + code);
            }
            foreach (int code in new[] { 400, 413, 415, 422 }) await Submit(code, "FeedbackInvalid");
            foreach (int code in new[] { 0, 302, 409 }) await Submit(code, "FeedbackUncertain");
            await Submit(200, "FeedbackUncertain", """{"ok":true,"reference":"fake"}""");
            await Submit(200, "FeedbackUncertain", """{"ok":false,"reference":"PB-012345ABCDEF"}""");
            await Submit(200, "FeedbackUncertain", "oops");
            await Submit(429, "FeedbackWait");
            await Submit(503, "FeedbackFailed");
            Check(handler.Posts.All(p => p.SequenceEqual(handler.Posts[0])), "Identische Wiederholungen");
            using var data = JsonDocument.Parse(handler.Posts[0]);
            var report = data.RootElement;
            Check(report.GetProperty("message").GetString() == w.FeedbackMessage.Text.Trim() &&
                report.GetProperty("kind").GetString() == "performance" && report.GetProperty("email").GetString() == email &&
                report.GetProperty("lang").GetString() == languageCode &&
                report.GetProperty("environment").GetString() == "Platzblick " + MainWindow.CurrentVersion &&
                report.GetProperty("id").GetGuid().Version == 4 && report.EnumerateObject().Count() == 7, "Übermittelte Felder");
            CheckMask(Decode(report.GetProperty("image").GetBytesFromBase64()));
            var original = w.FeedbackMessage.Text;
            w.FeedbackMessage.Text = original + " Änderung";
            await Submit(409, "FeedbackUncertain");
            using var changed = JsonDocument.Parse(handler.Posts.Last());
            Check(changed.RootElement.GetProperty("id").GetGuid() != report.GetProperty("id").GetGuid(), "Geänderter Entwurf");
            w.FeedbackMessage.Text = original;
            await Submit(200, "FeedbackSent");
            Check(handler.Posts.Last().SequenceEqual(handler.Posts.First()) && w.NewFeedback.IsVisible &&
                w.Preview.Source == null && w.FeedbackEmail.Text == "" && w.FeedbackMessage.Text == "" &&
                !w.FeedbackMessage.CanUndo && !w.FeedbackEmail.CanUndo && !handler.BadRequest, "Eingang und Löschung");
            Snapshot(w, "Receipt-" + lang, 1.5);
            await CheckTranslation("FeedbackSent", "PB-012345ABCDEF");
            Press(w.NewFeedback);
            Check(!w.FeedbackStatus.IsVisible && w.FeedbackStatus.Text == "" && w.FeedbackMessage.Text == "",
                "Neue Nachricht enthält keinen alten Beleg");
            foreach (var kind in w.PrivateKinds.Children.Cast<RadioButton>())
            {
                kind.IsChecked = true;
                w.FeedbackMessage.Text = string.Concat(Enumerable.Repeat("😀", kind.Tag.ToString() == "bug" ? 4000 : 10));
                if (lang == UiLanguage.German && kind.Tag.ToString() == "bug")
                {
                    await Submit(429, "FeedbackWait");
                    await CheckTranslation("FeedbackWait", "27");
                }
                await Submit(200, "FeedbackSent");
                using var minimal = JsonDocument.Parse(handler.Posts.Last());
                Check(minimal.RootElement.EnumerateObject().Count() == 4 &&
                    minimal.RootElement.GetProperty("kind").GetString() == (string)kind.Tag, "Minimale Nachricht");
                Press(w.NewFeedback);
            }
            w.Close();
            await DiagnosticTests(temp, root, path, lang);
        }
        foreach (var catalog in new[] { null, "{}", """{"issues":[]}""", "invalid" })
        {
            var handler = new FeedbackHandler { Catalog = catalog };
            using var http = new HttpClient(handler);
            var settings = Path.Join(temp, "OhneKatalog");
            var window = new MainWindow(root, Prepared(settings), settings)
            {
                FeedbackApi = new FeedbackClient { Http = http }, ShowActivated = false
            };
            window.Show();
            await Until(() => window.Current?.Watching == true, "Ohne Katalog");
            Choose(MenuCommand(window, "FeedbackMenu"));
            window.FeedbackMessage.Text = "Suchfilter search filter";
            await Until(() => handler.Gets == 1, "Katalog angefragt");
            Press(window.SendFeedback);
            await Until(() => window.NewFeedback.IsVisible, "Versand ohne Katalog");
            Check(!window.SimilarIssues.IsVisible && handler.Posts.Count == 1 && !handler.BadRequest, "Katalog optional");
            window.Close();
        }
        Console.WriteLine("Privates Feedback, Fehlerprotokoll, lokale Vergleiche, Bildschwärzung, Abbruch, Doppelklick, Wiederholung und Referenz offline geprüft.");
    }
}
