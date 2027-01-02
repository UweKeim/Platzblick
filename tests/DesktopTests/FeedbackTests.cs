using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task FeedbackTests(string temp)
    {
        const string issues = "https://github.com/UweKeim/Platzblick/issues";
        var root = Directory.CreateDirectory(Path.Join(temp, "Nicht senden")).FullName;
        var path = Path.Join(root, "Privat & #1.txt");
        File.WriteAllText(path, "Geheim");
        var settings = Path.Join(temp, "Feedback.txt");
        ProcessStartInfo? launched = null;
        bool fail = false;
        var w = new MainWindow(root, Prepared(settings), settings)
        {
            ShowActivated = false,
            Launch = info =>
            {
                if (fail) throw new Win32Exception(2);
                launched = info;
            }
        };
        async Task OpenLink(Button button, string expected)
        {
            launched = null;
            Press(button);
            await Until(() => launched != null && !w.Launching, "Browserstart abgeschlossen");
            Check(launched!.UseShellExecute && launched.FileName == expected && launched.Arguments == "", "Feedbackadresse");
        }

        w.Show();
        await Until(() => w.Current?.Watching == true, "Scan für Feedback");
        var feedbackMenu = MenuCommand(w, "FeedbackMenu");
        w.Start(root);
        Choose(feedbackMenu);
        Check(w.Feedback.Visibility == Visibility.Visible && w.Current == null, $"Feedback während des Scans {w.Feedback.Visibility} {w.Current?.Scanning}");
        await Until(() => w.Current?.Watching == true, "Scan bei offener Feedbackseite");
        Check(w.Feedback.IsVisible && w.FeedbackOptions.Children.Count <= 4 && KeyDown(w, Key.Escape) && w.Browser.IsVisible, "Unvollständige Angaben");
        var worker = w.WorkerId!.Value;
        w.Search.Text = "Privat &";
        await Until(() => w.Count.Text == "1 Treffer", "Suchbegriff vor Feedback");
        w.Rows.SelectedIndex = 0;
        foreach (var (profile, language, menuText, heading, drive, account, visibility) in new[]
        {
            (UiLanguage.German, "de", "Feedback geben …", "Feedback geben", "Laufwerk", "GitHub-Konto", "öffentlich"),
            (UiLanguage.English, "en", "Give feedback…", "Give feedback", "Drive", "GitHub account", "public"),
            (UiLanguage.French, "fr", "Donner votre avis…", "Donner votre avis", "Lecteur", "compte GitHub", "public"),
            (UiLanguage.Spanish, "es", "Enviar comentarios…", "Enviar comentarios", "Unidad", "cuenta de GitHub", "pública"),
            (UiLanguage.PortugueseBR, "pt", "Enviar feedback…", "Enviar feedback", "Unidade", "conta do GitHub", "público"),
            (UiLanguage.Italian, "it", "Invia feedback…", "Invia feedback", "Unità", "account GitHub", "pubblica"),
            (UiLanguage.Dutch, "nl", "Feedback geven…", "Feedback geven", "Station", "GitHub-account", "openbaar"),
            (UiLanguage.Polish, "pl", "Przekaż opinię…", "Przekaż opinię", "Dysk", "potrzebujesz konta GitHub", "zgłoszenie będzie publiczne"),
            (UiLanguage.Ukrainian, "uk", "Залишити відгук…", "Залишити відгук", "Диск", "обліковий запис GitHub", "звернення стане загальнодоступним"),
            (UiLanguage.Turkish, "tr", "Geri bildirim gönder…", "Geri bildirim gönder", "Sürücü", "GitHub hesabı", "herkese açık"),
            (UiLanguage.Romanian, "ro", "Trimite feedback…", "Trimite feedback", "Unitate", "cont GitHub", "sesizarea este publică"),
            (UiLanguage.Indonesian, "id", "Kirim umpan balik…", "Kirim umpan balik", "Drive", "akun GitHub", "dapat dilihat publik"),
            (UiLanguage.Greek, "el", "Αποστολή σχολίων…", "Αποστολή σχολίων", "Μονάδα δίσκου", "λογαριασμό στο GitHub", "γίνεται δημόσια"),
            (UiLanguage.Arabic, "ar", "إرسال ملاحظات…", "إرسال ملاحظات", "المحرك", "حساب GitHub", "يظهر بلاغك للعامة"),
            (UiLanguage.Hebrew, "he", "שליחת משוב…", "שליחת משוב", "כונן", "חשבון GitHub", "גלוי לציבור"),
            (UiLanguage.TradChinese, "zh-hant", "提供意見…", "提供意見", "磁碟機", "GitHub 帳號", "所有人都能查看您的議題"),
            (UiLanguage.Japanese, "ja", "フィードバックを送信…", "フィードバックを送信", "ドライブ", "GitHub アカウント", "投稿内容は公開されます"),
            (UiLanguage.SimpChinese, "zh-hans", "提供反馈…", "提供反馈", "驱动器", "GitHub 账号", "公开显示"),
            (UiLanguage.Korean, "ko", "의견 보내기…", "의견 보내기", "드라이브", "GitHub 계정", "공개됩니다"),
            (UiLanguage.Thai, "th", "ส่งความคิดเห็น…", "ส่งความคิดเห็น", "ไดรฟ์", "บัญชี GitHub", "แสดงต่อสาธารณะ"),
            (UiLanguage.Malay, "ms", "Beri maklum balas…", "Beri maklum balas", "Pemacu", "akaun GitHub", "dipaparkan kepada umum"),
            (UiLanguage.Vietnamese, "vi", "Gửi phản hồi…", "Gửi phản hồi", "Ổ đĩa", "tài khoản GitHub", "công khai"),
            (UiLanguage.Czech, "cs", "Odeslat zpětnou vazbu…", "Odeslat zpětnou vazbu", "Jednotka", "účet na GitHubu", "bude hlášení veřejné"),
            (UiLanguage.Swedish, "sv", "Ge feedback …", "Ge feedback", "Enhet", "GitHub-konto", "blir det offentligt"),
            (UiLanguage.Russian, "ru", "Оставить отзыв…", "Оставить отзыв", "Диск", "учётная запись GitHub", "задача будет общедоступна")
        })
        foreach (bool narrow in new[] { false, true })
        {
            w.Width = narrow ? 580 : 1050;
            w.Height = narrow ? 510 : 760;
            w.Apply(new(narrow ? Scheme.Dark : Scheme.Light, narrow ? 160 : 100, profile));
            var item = MenuCommand(w, "FeedbackMenu");
            Check((string)item.Header == menuText, "Feedbackmenü");
            Choose(item);
            Press(w.PublicMode);
            await Until(() => w.FeedbackOptions.Children.Count >= 5 &&
                ((string)((CheckBox)w.FeedbackOptions.Children[^1]).Content).StartsWith(drive), "Laufwerkstyp");
            Check(w.Feedback.IsVisible && !w.Browser.IsVisible && w.PageTitle.Text == heading &&
                w.FeedbackNotice.Text.Contains(account) &&
                w.FeedbackNotice.Text.Contains(visibility), "Hinweise auf Konto und Öffentlichkeit");
            var boxes = w.FeedbackOptions.Children.Cast<CheckBox>().ToArray();
            var buttons = w.FeedbackCategories.Children.Cast<Button>().ToArray();
            Check(boxes.All(b => b.IsChecked == false) && buttons.Length == 4, "Keine Vorauswahl");
            var seconds = language switch { "uk" or "ru" => " с", "tr" => " sn", "el" => " δευτ.", "ar" => " ث", "he" => " שנ׳", "id" => " dtk", "ko" => "초", "th" => " วินาที", "ja" or "zh-hans" or "zh-hant" => " 秒", _ => " s" };
            Check((string)boxes[0].Content == "Platzblick " + MainWindow.CurrentVersion &&
                (string)boxes[1].Content == "Windows " + Environment.OSVersion.Version &&
                ((string)boxes[^3].Content).EndsWith("1") && ((string)boxes[^2].Content).EndsWith(seconds), "Scanwerte " + language);
            foreach (var control in boxes.Cast<Control>().Concat(buttons).Append(w.ExistingIssues))
            {
                var right = control.TranslatePoint(new Point(control.ActualWidth, 0), w.PageContent).X;
                Check(control.IsVisible && control.IsTabStop && right <= w.PageContent.ActualWidth + 1, "Bedienung bei Zoom");
            }
            Snapshot(w, "Feedback-" + language + (narrow ? "-narrow" : ""));
            Check(w.ExistingIssues.MoveFocus(new(FocusNavigationDirection.Next)) && boxes[0].IsFocused, "Tab zu technischen Angaben");
            Check(boxes[^1].MoveFocus(new(FocusNavigationDirection.Next)) && buttons[0].IsFocused, "Tab zum Formular");
            if (narrow)
            {
                buttons[^1].BringIntoView();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(w.PageScroll.VerticalOffset > 0, "Scrollen zum letzten Formular");
                Snapshot(w, "Feedback-" + language + "-end");
            }
            string Form(string kind) => $"{issues}/new?template={kind}-{language}.yml";
            string[] kinds = ["bug", "feature", "performance", "other"];
            for (int i = 0; i < buttons.Length; i++) await OpenLink(buttons[i], Form(kinds[i]));
            boxes[0].IsChecked = true;
            await OpenLink(buttons[0], Form("bug") + "&environment=Platzblick%20" + MainWindow.CurrentVersion);
            foreach (var box in boxes) box.IsChecked = true;
            var details = string.Join("\n", boxes.Select(b => (string)b.Content));
            Check(!details.Contains('\\') && !details.Contains("Privat") && !details.Contains("Nicht senden"), "Keine Pfade oder Dateinamen");
            await OpenLink(w.ExistingIssues, issues);
            fail = true;
            Press(buttons[2]);
            await Until(() => w.Status.Text == TextExtension.T("ProjectError"), "Browserfehler");
            fail = false;
            await OpenLink(buttons[2], Form("performance") + "&environment=" + Uri.EscapeDataString(details));
            Check(w.Status.Text != TextExtension.T("ProjectError"), "Browserfehler nach erfolgreichem Start");
            if (narrow) Check(KeyDown(w, Key.Escape), "Escape");
            else Press(w.Back);
            Check(w.Browser.IsVisible && w.WorkerId == worker && w.Search.Text == "Privat &" &&
                (w.Rows.SelectedItem as Row)?.FullPath == path, "Scan, Filter und Auswahl nach Feedback");
        }
        w.Close();
        var local = new MainWindow(root, null, settings) { ShowActivated = false };
        local.Show();
        Check(MenuCommand(local, "FeedbackMenu").IsEnabled && MenuCommand(local, "NewWindow").IsEnabled,
            "Feedback auch ohne Updateprüfung");
        local.Close();
        await local.Saving;
        Console.WriteLine("Feedback in allen aktivierten Sprachen, Formulare, Datenschutz, Browserfehler, Zoom, Tab und laufender Scan geprüft.");
    }
}
