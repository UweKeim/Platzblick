using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task BookmarkLimit(string temp)
    {
        const int max = BookmarkReport.Limit;
        var root = Directory.CreateDirectory(Path.Join(temp, nameof(BookmarkLimit))).FullName;
        var profile = root + ".txt";
        Check(new Preferences(Language: UiLanguage.German).Save(profile), "Testprofil für Speichergrenze");
        var paths = Enumerable.Range(0, max + 1).Select(i => Path.Join(root, $"Foto {i:D3}.jpg")).ToArray();
        foreach (var path in paths) File.WriteAllBytes(path, [1]);
        bool low = false;
        string? copied = null;
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            ShowActivated = false, Elevated = true, MemoryLimit = _ => Volatile.Read(ref low),
            SetClipboardText = text => copied = text
        };
        w.Show();
        var rows = w.Rows;
        var list = w.BookmarkRows;
        await Until(() => w.Current is { Scanning: false, Watching: true }, "Start mit vielen Merkzielen");
        w.Search.Text = "Foto";
        await Until(() => rows.Tag is "Search" && rows.Items.Count == paths.Length, "Alle Merkziele gefunden");
        var found = rows.Items.Cast<Row>().ToDictionary(r => r.FullPath);
        void Mark(int i)
        {
            rows.SelectedItem = found[paths[i]];
            ModifiedKey(w, ModifierKeys.Control, Key.M);
        }
        for (int i = 0; i < max; i++)
        {
            Mark(i);
            Check(w.BookmarkCount.Text == (i + 1).ToString(), $"Merkliste bis zum Limit {i + 1}");
        }
        Mark(max);
        Check(w.Status.Text == T("BookmarkFull", max), "Obergrenze sichtbar");
        ModifiedKey(w, ModifierKeys.Control | ModifierKeys.Shift, Key.M);
        Press(w.BookmarkCopy);
        Check(copied == null && !w.BookmarkCopy.IsEnabled, "Auf die erste Auswertung warten");
        await Until(() => list.Items.Count == max && w.BookmarkTotal.Text == Display.Size(max), "Volle Liste");
        Press(w.BookmarkCopy);
        Check(copied!.Split("\r\n").Skip(1).SequenceEqual(paths.Take(max).Select(p => p + "\tDatei\t1\t1\t")),
            "Alle 200 Zeilen einschließlich der nicht sichtbaren in der angezeigten Reihenfolge");
        Check(KeyDown(list, Key.F1), "Hilfe in der Merkliste");
        await Until(() => w.About.IsVisible && !w.BookmarkDetails.IsVisible, "Hilfe überdeckt die Liste");
        copied = null;
        Press(w.BookmarkCopy);
        Check(copied == null, "Keine Kopie bei verdeckter Merkliste");
        Press(w.Back);
        await Until(() => w.BookmarkDetails.IsVisible && list.Items.Count == max, "Merkliste nach Hilfe");
        Check(w.BookmarkJump.IsEnabled && w.BookmarkRemove.IsEnabled, "Bedienung nach Hilfe");
        Check(list.Items.Cast<BookmarkRow>().Select(r => r.Target.Path).SequenceEqual(paths.Take(max)),
            "Reihenfolge und Ablehnung ohne Verdrängung");
        list.SelectedIndex = max - 1;
        list.ScrollIntoView(list.SelectedItem);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        File.WriteAllBytes(paths[^2], [1, 2]);
        await Until(() => w.BookmarkTotal.Text == Display.Size(max + 1), "Live-Änderung trotz voller Liste");
        ModifiedKey(w, ModifierKeys.Control, Key.C);
        Check(copied!.EndsWith(paths[^2] + "\tDatei\t2\t2\t", StringComparison.Ordinal), "Neuer Wert vor dem Kopieren");
        Check(list.SelectedIndex == max - 1 && list.ItemContainerGenerator.ContainerFromIndex(max - 1) is ListBoxItem { IsVisible: true },
            "Auswahl und sichtbares Ende der langen Liste");
        var last = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(max - 1);
        var y = last.TranslatePoint(new Point(), list).Y;
        Check(y >= -1 && y + last.ActualHeight <= list.ActualHeight + 1, "Letzte Zeile nach Live-Änderung im Sichtbereich");
        Press(w.BookmarkRemove);
        Press(w.BookmarkRemove);
        await Until(() => list.Items.Count == max - 1 && w.BookmarkTotal.Text == Display.Size(max - 1), "Einmal entfernt");
        Press(w.BookmarkBack);
        await Until(() => rows.IsVisible && rows.Tag is "Search" && rows.Items.Count == paths.Length, "Suchansicht nach Merkliste");
        Mark(max);
        Press(w.BookmarkButton);
        await Until(() => list.Items.Count == max && w.BookmarkTotal.Text == Display.Size(max), "Freien Platz wieder belegt");
        Check(list.Items.Cast<BookmarkRow>().Last().Target.Path == paths[^1], "Neues Merkziel am Ende");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze in der Merkliste");
        Check(!w.BookmarkDetails.IsVisible && !w.BookmarkButton.IsEnabled && w.BookmarkRows.Items.Count == 0,
            "Alte Ergebnisse bei Speicherabbruch gesperrt");
        copied = null;
        Press(w.BookmarkCopy);
        Check(copied == null, "Keine veraltete Tabelle nach Speicherabbruch");
        Volatile.Write(ref low, false);
        Press(w.Restart);
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.BookmarkButton.IsEnabled, "Neustart");
        Press(w.BookmarkButton);
        await Until(() => list.Items.Count == max && w.BookmarkTotal.Text == Display.Size(max), "Selbes Ziel neu geprüft");
        w.Close();
        await w.Saving;
        Check(paths.All(File.Exists) && !File.ReadAllText(profile).Contains(root), "Testdaten erhalten und Profil ohne Pfade");
        Console.WriteLine("Grenze der Merkliste, Reihenfolge, Live-Auswahl, neuer Platz und Speicherabbruch geprüft.");
    }

    static async Task BookmarkScreenshots(string temp)
    {
        const string output = "artifacts/screenshots/bookmarks";
        const long mb = 1 << 20;
        var empty = Directory.CreateDirectory(Path.Join(temp, nameof(BookmarkScreenshots))).FullName;
        foreach (var (language, theme, zoom, name) in new[]
        {
            (UiLanguage.German, Scheme.Dark, 100, "Deutsch"),
            (UiLanguage.English, Scheme.Light, 100, "English"),
            (UiLanguage.German, Scheme.Light, 160, "Schmal"),
            (UiLanguage.English, Scheme.Dark, 160, "Narrow"),
            (UiLanguage.French, Scheme.Light, 160, "Français"),
            (UiLanguage.Spanish, Scheme.Dark, 160, "Español"),
            (UiLanguage.PortugueseBR, Scheme.Light, 160, "Português"),
            (UiLanguage.Italian, Scheme.Dark, 160, "Italiano"),
            (UiLanguage.Polish, Scheme.Dark, 160, "Polski"),
            (UiLanguage.Ukrainian, Scheme.Dark, 160, "Ukrainian"),
            (UiLanguage.Turkish, Scheme.Dark, 160, "Turkish"),
            (UiLanguage.Russian, Scheme.Dark, 160, "Russian"),
            (UiLanguage.Swedish, Scheme.Dark, 160, "Swedish"),
            (UiLanguage.Romanian, Scheme.Dark, 160, "Romanian"),
            (UiLanguage.Greek, Scheme.Dark, 160, "Greek"),
            (UiLanguage.Malay, Scheme.Dark, 160, "Malay"),
            (UiLanguage.Thai, Scheme.Dark, 160, "Thai"),
            (UiLanguage.Korean, Scheme.Dark, 160, "Korean"),
            (UiLanguage.SimpChinese, Scheme.Dark, 160, "SimpChinese"),
            (UiLanguage.TradChinese, Scheme.Dark, 160, "TradChinese"),
            (UiLanguage.Arabic, Scheme.Dark, 160, "Arabic"),
            (UiLanguage.Hebrew, Scheme.Dark, 160, "Hebrew"),
            (UiLanguage.Japanese, Scheme.Dark, 160, "Japanese"),
            (UiLanguage.Vietnamese, Scheme.Dark, 160, "Vietnamese"),
            (UiLanguage.Indonesian, Scheme.Dark, 160, "Indonesian"),
            (UiLanguage.Czech, Scheme.Dark, 160, "Czech"),
            (UiLanguage.Dutch, Scheme.Dark, 160, "Nederlands")
        })
        {
            bool de = language == UiLanguage.German;
            string? table = null;
            var settings = Path.Join(temp, "Bookmarks-" + name + ".txt");
            var w = new MainWindow(empty, Prepared(settings), settings)
            {
                ShowActivated = false, SetClipboardText = text => table = text
            };
            w.Show();
            w.Width = zoom == 100 ? 900 : w.MinWidth;
            w.Height = zoom == 100 ? 560 : w.MinHeight;
            w.Apply(new(theme, zoom, language));
            await Until(() => w.Current is { Scanning: false, Watching: true } && w.ReadMode.IsEnabled, "Vorschaufenster");
            Press(w.BookmarkButton);
            await Until(() => w.BookmarkTotal.Text == Display.Size(0) && w.BookmarkEmpty.IsVisible, "Einführung");
            Snapshot(w.Body, name + "-Empty", w.Scale.ScaleX, output);
            Press(w.BookmarkBack);
            await Until(() => w.Rows.IsVisible && w.Rows.Items.Count == 0, "Rückkehr zur Vorschau");

            var summer = new Folder(de ? "Sommerurlaub" : "Summer", [], [new("Island.mp4", 893 * mb),
                new("IMG_0918.jpg", 7 * mb)], 900 * mb, 2, 0);
            var project = new Folder(de ? "Ausstellung" : "Exhibition", [], [new("Trailer 4K.mp4", 1568 * mb),
                new("Poster.tif", 450 * mb)], 2018 * mb, 2, 0);
            var root = new Folder(de ? @"D:\Projekte" : @"D:\Projects", [summer, project],
                [new(de ? "Archiv.zip" : "Archive.zip", 380 * mb)], 3298 * mb, 5, 0);
            var state = new Platzblick.Core.Snapshot(root, false, true);
            var view = Views.Build(root, [Path.Join(root.Name, summer.Name), Path.Join(root.Name, project.Name)],
                "", Order.Size, true, default);
            w.ShowFrame(new(1, state, view, 0));
            var items = new[] { "Trailer 4K.mp4", summer.Name, "Island.mp4", root.Files[0].Name };
            foreach (var item in items)
            {
                w.Rows.SelectedItem = view.Rows.Single(r => r.Name == item);
                ModifiedKey(w, ModifierKeys.Control, Key.M);
            }
            w.Body.UpdateLayout();
            Check(w.BookmarkCount.Text == "4" && w.Search.ActualWidth > 80 && w.Rows.ActualHeight > 30,
                $"Suche und Tabelle bei {name} mit vier Merkzielen · {w.Search.ActualWidth} / {w.Rows.ActualHeight}");
            if (zoom == 100)
            {
                foreach (var r in view.Rows)
                {
                    var item = (ListBoxItem)w.Rows.ItemContainerGenerator.ContainerFromItem(r);
                    Check(Child<FrameworkElement>(item, "BookmarkFlag")?.IsVisible == items.Contains(r.Name),
                        "Lesezeichen nur für gemerkte Zeilen " + r.Name);
                }
            }
            Snapshot(w.Body, name + "-Tree", w.Scale.ScaleX, output);
            var targets = items.Select(n => view.Rows.Single(r => r.Name == n)).Select(r => new TreeTarget(r.FullPath, r.IsFolder)).ToArray();
            Press(w.BookmarkButton);
            w.ShowFrame(new(2, state, new([], 0), 0, Bookmarks: BookmarkReport.Build(root, targets, default)));
            w.BookmarkRows.SelectedIndex = 0;
            w.Body.UpdateLayout();
            Check(w.BookmarkJump.IsEnabled && w.BookmarkRemove.IsEnabled && w.BookmarkRows.ActualHeight > 65 &&
                w.BookmarkRows.Items.Count == 4 && w.BookmarkTotal.Text == Display.Size(2848 * mb) &&
                w.BookmarkRows.Items.Cast<BookmarkRow>().All(row => row.Target.Path.StartsWith(root.Name, StringComparison.Ordinal)),
                "Vorschau ausschließlich mit Beispieldaten und korrekter Summe");
            foreach (FrameworkElement b in new[] { w.BookmarkJump, w.BookmarkRemove, w.BookmarkBack, w.BookmarkCopy })
            {
                var point = b.TranslatePoint(new Point(b.ActualWidth, b.ActualHeight), w.Body);
                Check(b.IsVisible && point.X <= w.Body.ActualWidth + 2 && point.Y <= w.Body.ActualHeight + 2, "Sichtbar " + b.Name);
            }
            Check(w.BookmarkCopy.Focus() && w.BookmarkCopy.IsFocused &&
                System.Windows.Automation.AutomationProperties.GetName(w.BookmarkCopy) == T("BookmarkCopy") &&
                System.Windows.Automation.AutomationProperties.GetHelpText(w.BookmarkCopy) == T("BookmarkCopyHint") &&
                w.BookmarkCopyLabel.IsVisible == (zoom == 100), "Fokus, Beschriftung und kompakte Darstellung");
            Press(w.BookmarkCopy);
            var lines = table!.Split("\r\n");
            Check(lines.Length == 5 && lines[0] == string.Join('\t', T("BookmarkPath"), T("BookmarkKind"), T("BookmarkBytes"),
                T("BookmarkCounted"), T("BookmarkNote")) && lines[3].EndsWith("\t0\t" + T("BookmarkIncluded"), StringComparison.Ordinal) &&
                lines.Skip(1).Sum(s => long.Parse(s.Split('\t')[3])) == 2848 * mb && w.Status.Text == T("BookmarkCopied"),
                "Übersetzte Tabelle, korrekte Summe und Bestätigung " + name);
            w.Body.UpdateLayout();
            Snapshot(w.Body, name, w.Scale.ScaleX, output);
            w.Close();
            await w.Saving;
        }
    }
}
