using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task SpaceMapLayout(string temp)
    {
        const string output = "artifacts/screenshots/map";
        const long mb = 1 << 20;
        var empty = Directory.CreateDirectory(Path.Join(temp, nameof(SpaceMapLayout))).FullName;
        foreach (var (language, theme, zoom, name) in new[]
        {
            (UiLanguage.German, Scheme.Dark, 100, "Deutsch"),
            (UiLanguage.English, Scheme.Light, 100, "English"),
            (UiLanguage.German, Scheme.Light, 160, "Schmal"),
            (UiLanguage.English, Scheme.Dark, 160, "Narrow"),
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
            (UiLanguage.Dutch, Scheme.Dark, 160, "Nederlands"),
            (UiLanguage.German, Scheme.Dark, 90, "Klein")
        })
        {
            bool de = language == UiLanguage.German;
            bool narrow = zoom == 160;
            string settings = Path.Join(temp, "Map-" + name);
            var prefs = new Preferences(theme, zoom, language, ReadOnly: true);
            Check(prefs.Save(settings), "Profil mit Lesemodus");
            var w = new MainWindow(empty, Prepared(settings), settings) { ShowActivated = false, Elevated = narrow };
            w.Width = narrow ? w.MinWidth : 1090;
            w.Height = narrow ? w.MinHeight : 680;
            w.Show();
            await Until(() => w.Current is { Scanning: false, Watching: true } && w.ReadMode.IsEnabled && w.Map.IsEnabled, "Vorschau bereit");
            Check(w.Map.IsVisible && w.Map.ActualWidth > 24 && w.Location.ActualWidth > 55 && w.Rows.ActualHeight > 30 &&
                w.Scale.ScaleX == zoom / 100d && w.ReadMode.IsChecked == true, "Einstieg und Platz für die Liste " + name);

            if (narrow)
            {
                var count = new TextBlock { Text = Display.Files(24_000_000),
                    FontFamily = w.Count.FontFamily, FontSize = w.Count.FontSize };
                count.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                foreach (double height in new[] { 760, w.MinHeight })
                foreach (double width in new[] { w.MinWidth, 798, 802, 878, 880, 882, 958, 960, 962, 1070, 1072, 1074, 1150, 1154, w.MinWidth })
                {
                    w.Height = height;
                    w.Width = width;
                    await Until(() => Math.Abs(w.ActualWidth - width) < 2 && Math.Abs(w.ActualHeight - height) < 2, "Fenstergröße");
                    foreach (var button in new[] { w.Drives, w.Choose, w.Restart, w.BookmarkButton, w.Hamburger, w.Largest, w.Types, w.Map, w.Compare })
                        Fits(button);
                    Fits(w.Search);
                    Check(w.Location.ActualWidth >= count.DesiredSize.Width, $"Dateizahl {name} {width} × {height}");
                }
            }

            // Ausschließlich Beispieldaten im Bild. Beim Aufbau dieses Standes nicht an den Dispatcher zurückgeben.
            Folder Branch(string label, long size) => new(label, [], [new("Beispiel", size * mb)], size * mb, 1, 0);
            var dirs = new[] { Branch(de ? "Videos" : "Video", 45360), Branch(de ? "Fotos" : "Photos", 26880),
                Branch(de ? "Projekte" : "Projects", 17920), Branch(de ? "Dokumente" : "Documents", 10840),
                Branch(de ? "Musik" : "Music", 7040), Branch(de ? "Sonstiges" : "Other", 3020) };
            var files = new[] { new DiskFile(de ? "Archiv.zip" : "Archive.zip", 12420 * mb), new DiskFile("Backup.img", 4120 * mb) };
            var root = new Folder(de ? @"D:\Medien" : @"D:\Media", dirs, files, dirs.Sum(f => f.Bytes) + files.Sum(f => f.Bytes), 8, 0);
            var state = new Platzblick.Core.Snapshot(root, false, true);
            var page = SpaceMap.Build(root, root.Name, default);
            w.ShowFrame(new(1, state, Views.Build(root, [], "", Order.Size, true, default), 0));
            w.Body.UpdateLayout();
            void Fits(FrameworkElement element)
            {
                var point = element.TranslatePoint(new Point(element.ActualWidth, element.ActualHeight), w.Body);
                Check(element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0 &&
                    point.X <= w.Body.ActualWidth + 2 && point.Y <= w.Body.ActualHeight + 2, $"Sichtbar {element.Name} {name} {w.ActualWidth} × {w.ActualHeight}");
            }
            foreach (var entry in new[] { w.Largest, w.Types, w.Map, w.Compare }) Fits(entry);
            Snapshot(w.Body, name + "-Tree", w.Scale.ScaleX, output);
            Press(w.Map);
            w.ShowFrame(new(2, state with { Scanning = true }, new([], 0), 0, Map: page with { Skipped = 1 }));
            w.Body.UpdateLayout();
            Check(w.MapMessage.IsVisible && w.MapMessage.Text.Contains(T("TypeScanning")) &&
                w.MapMessage.Text.Contains(T("TypeSkipped", 1)), "Zwischenstand und Auslassungen");
            w.ShowFrame(new(3, state, new([], 0), 0, Map: page));
            w.Body.UpdateLayout();
            Check(!w.MapMessage.IsVisible && w.MapRows.Items.Count == page.Items.Length && w.MapRows.IsVisible != narrow &&
                w.MapChart.ActualHeight > 60 && w.MapChart.ActualWidth > 160 && w.MapTotal.Text == Display.Size(root.Bytes),
                "Platzverteilung im Fenster " + name);
            foreach (var element in new FrameworkElement[] { w.MapTitle, w.MapBack, w.MapTotal, w.MapOpen, w.MapJump, w.MapChart }) Fits(element);
            foreach (Button tile in w.MapChart.Children)
            {
                Fits(tile);
                var item = (MapItem)tile.Tag;
                Check(AutomationProperties.GetName(tile).Contains(item.Name) && tile.ToolTip.ToString()!.Contains(Display.Size(item.Bytes)),
                    "Sprechender Name und Größe für " + item.Name);
            }
            Snapshot(w.Body, name, w.Scale.ScaleX, output);
            Press((Button)w.MapChart.Children[2]);
            Check(w.MapRows.SelectedIndex == 2 && w.MapSelection.Text.Contains(dirs[2].Name), "Auswahl über Fläche");
            if (narrow)
            {
                Fits(w.MapSwitch);
                Press(w.MapSwitch);
                w.Body.UpdateLayout();
                Check(w.MapRows.IsVisible && w.MapRows.ActualHeight > 60 && !w.MapChart.IsVisible && w.MapRows.SelectedIndex == 2,
                    "Auswahl im schmalen Fenster");
                var selected = (ListBoxItem)w.MapRows.ItemContainerGenerator.ContainerFromIndex(2);
                var y = selected.TranslatePoint(new Point(), w.MapRows).Y;
                Check(y >= -1 && y + selected.ActualHeight <= w.MapRows.ActualHeight + 1, "Ganze Auswahl nach Listenwechsel");
                Snapshot(w.Body, name + "-List", w.Scale.ScaleX, output);
                Press(w.MapSwitch);
                w.Body.UpdateLayout();
                Check(w.MapChart.IsVisible && w.MapRows.SelectedIndex == 2, "Zurück zu den Flächen");
            }
            w.Apply(prefs with { Language = de ? UiLanguage.English : UiLanguage.German });
            w.Body.UpdateLayout();
            Check(w.MapTitle.Text == (de ? "Space map" : "Platzverteilung") && w.MapRows.SelectedIndex == 2 &&
                w.MapSelection.ToolTip?.ToString()?.Contains(T("Folder")) == true, "Sprache bei offener Ansicht wechseln");
            w.Close();
            await w.Saving;
        }

        string profile = Path.Join(temp, "Map-Update");
        Check(new Preferences(Scheme.Dark, 160, UiLanguage.German).Save(profile), "Testprofil");
        var client = Prepared(profile);
        client.Install = (_, token) => Task.Delay(-1, token);
        Check(UpdateSettings.Edit(profile, s => s with { Available = new Version(100, 0, 0) }), "Testupdate");
        File.WriteAllBytes(Path.Join(empty, "test.bin"), [7]);
        var window = new MainWindow(empty, client, profile) { ShowActivated = false, Elevated = false };
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.Show();
        await Until(() => window.InstallUpdate.IsVisible && window.Current?.Scanning == false && window.Map.IsEnabled, "Updateangebot");
        Press(window.Map);
        await Until(() => window.MapJump.IsEnabled && window.MapChart.ActualHeight > 32, "Platz neben dem Update");
        Check(KeyDown(window.MapBack, Key.F1), "Hilfe aus der Platzverteilung");
        await Until(() => window.About.IsVisible && !window.MapDetails.IsVisible, "Hilfe über den Flächen");
        Press(window.Back);
        await Until(() => window.MapDetails.IsVisible && window.MapRows.SelectedIndex == 0 && window.MapJump.IsEnabled,
            "Auswahl nach Rückkehr");
        Press(window.InstallUpdate);
        await Until(() => client.Installs == 1 && !window.MapJump.IsEnabled, "Sprung während Installation gesperrt");
        Press(window.DismissUpdate);
        await Until(() => window.MapJump.IsEnabled && window.MapDetails.IsVisible && window.MapRows.Items.Count == 1, "Zurück nach Abbruch");
        window.Close();
        await window.Saving;
        Console.WriteLine("Flächen, Texte, Auswahl, Rückkehr, Lesemodus, Updateabbruch und Zoom geprüft.");
    }
}
