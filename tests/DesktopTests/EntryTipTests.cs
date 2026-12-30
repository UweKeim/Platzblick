using System.IO;
using System.Windows.Documents;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task EntryTipTests(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, nameof(EntryTipTests))).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Pläne")).FullName;
        var file = Path.Join(root, "Entwurf.zip");
        var nested = Directory.CreateDirectory(Path.Join(folder, new string('a', 100), new string('b', 100))).FullName;
        var deep = Path.Join(nested, "Dokument mit langem Pfad.pdf");
        File.WriteAllBytes(file, new byte[12345]);
        File.WriteAllBytes(Path.Join(root, "Leer.txt"), []);
        File.WriteAllBytes(deep, new byte[4321]);
        var winter = new DateTime(2024, 1, 21, 14, 35, 18, DateTimeKind.Utc);
        var summer = new DateTime(2024, 7, 17, 7, 26, 40, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, winter);
        File.SetLastWriteTimeUtc(deep, summer);
        Directory.SetLastWriteTimeUtc(folder, summer);

        static IEnumerable<string> VisibleText(DependencyObject visual)
        {
            if (visual is TextBlock { IsVisible: true } block) yield return block.Text;
            else
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
                    foreach (var text in VisibleText(VisualTreeHelper.GetChild(visual, i))) yield return text;
        }

        foreach (bool elevated in new[] { false, true })
        {
            var profile = Path.Join(temp, $"Hinweise-{elevated}.txt");
            var w = new MainWindow(root, Prepared(profile), profile) { ShowActivated = false, Elevated = elevated };
            w.Show();
            var list = w.Rows;
            IEnumerable<Row> Rows() => list.Items.Cast<Row>();
            Row Find(string path) => Rows().Single(r => r.FullPath == path);
            string Date(DateTime utc) => utc.ToLocalTime().ToString("G", Display.Culture);

            ToolTip OpenTip(Row row)
            {
                list.ScrollIntoView(row);
                w.UpdateLayout();
                var container = list.ItemContainerGenerator.ContainerFromItem(row);
                var host = Child<FrameworkElement>(container, "EntryHost");
                if (host?.ToolTip is not ToolTip tip || !host.IsVisible || !ReferenceEquals(host.DataContext, row))
                    throw new Exception("Eintrag mit Tooltip fehlt: " + row.Name);
                tip.PlacementTarget = host;
                tip.IsOpen = true;
                return tip;
            }

            async Task Inspect(Row row, DateTime? modified)
            {
                var tip = OpenTip(row);
                try
                {
                    string Text() => string.Join("\n", VisibleText(tip));
                    await Until(() => tip.IsVisible && Text().Length > 0 && !Text().Contains(T("TipReading")),
                        $"Tooltip für {row.Name} in {Display.Culture.Name}");
                    var content = Text();
                    if (row.IsFolder && !row.IsGroup && modified != null) Snapshot(tip, elevated ? "RTL" : "Original", 1, "artifacts/screenshots/entry-tips");
                    if (row.IsGroup)
                    {
                        Check(content.Contains(row.Name) && !content.Contains(T("TipUnavailable")) &&
                            !content.Contains(T("TipModified")), "Gruppe ohne Datumsabfrage");
                        return;
                    }

                    Check(content.Contains(Display.FileLabel(row.FullPath)) && content.Contains(Display.Size(row.Bytes)) &&
                        content.Contains(T("TipBytes", row.Bytes)), "Vollständiger Pfad, Größe und Bytezahl: " + content);
                    if (row.IsFolder) Check(content.Contains(Display.Files(row.FileCount)), "Dateianzahl im Ordner: " + content);
                    if (row.Skipped > 0) Check(content.Contains(T("Ignored", row.Skipped)), "Auslassungen sichtbar");
                    if (modified == null)
                        Check(content.Contains(T("TipUnavailable")) && !content.Contains(Date(winter)) && !content.Contains(Date(summer)),
                            "Fehlendes Ziel ohne alte Zeitangaben: " + content);
                    else
                        Check(content.Contains(T("TipCreated")) && content.Contains(T("TipAccessed")) &&
                            content.Contains(T("TipModified")) && content.Contains(Date(modified.Value)) &&
                            !content.Contains(T("TipUnavailable")), "Datumsangaben in Ortszeit: " + content);
                }
                finally { tip.IsOpen = false; }
            }

            await Until(() => w.Current is { Scanning: false, Watching: true } && list.Items.Count == 3, "Dateien für Tooltips");
            var worker = w.WorkerId;
            if (elevated)
            {
                w.Apply(new(Scheme.Dark, 160, UiLanguage.English, ReadOnly: true));
                w.FlowDirection = FlowDirection.RightToLeft;
                await Inspect(Find(folder), summer);
                w.Close();
                await w.Saving;
                continue;
            }

            int n = 0;
            foreach (var language in LanguageCatalog.Current.Options)
            {
                bool light = n++ % 2 == 0;
                w.Apply(new(light ? Scheme.Light : Scheme.Dark, light ? 100 : 160, language.Profile));
                await Inspect(Find(file), winter);
            }
            w.Apply(new(Scheme.Dark, 130, UiLanguage.German));
            var partial = new Grid();
            w.ShowTimes(partial, new EntryTimes(null, winter, null));
            Check(partial.Children.OfType<TextBlock>().Count(t => t.Text == "—") == 2 &&
                partial.Children.OfType<TextBlock>().Any(t => t.Text == Date(winter)), "Fehlende Einzelzeiten bleiben leer");
            OpenTip(Find(file)).IsOpen = false;
            await Inspect(Find(folder), summer);
            w.Search.Text = "Dokument";
            await Until(() => list.Items.Count == 1 && Rows().Single().FullPath == deep, "Suche nach langem Pfad");
            await Inspect(Find(deep), summer);
            Press(w.Clear);
            await Until(() => list.Items.Count == 3, "Zurück zum Baum");
            Press(w.Largest);
            await Until(() => Equals(list.Tag, "Largest") && Rows().Any(r => r.FullPath == deep), "Größte Dateien");
            await Inspect(Find(deep), summer);
            Press(w.FileBack);
            await Until(() => Equals(list.Tag, "") && list.Items.Count == 3, "Zurück aus den größten Dateien");
            var absent = Find(folder) with { Name = "Entfernt", FullPath = Path.Join(root, "Entfernt"), Skipped = 3 };
            var prior = OpenTip(Find(folder));
            await Until(() => prior.IsVisible && prior.Content is Border, "Öffnen vor Zeilenwechsel");
            w.ShowFrame(new(1, w.Current!, new([absent], 1), 0));
            w.UpdateLayout();
            await Until(() => !prior.IsOpen && prior.Content == null, "Keine alten Zeiten nach Zeilenwechsel");
            await Inspect(absent, null);
            w.Apply(new(Scheme.Light, 100, UiLanguage.German, GroupBelow: 1 << 20));
            await Until(() => Rows().Any(r => r.IsGroup), "Gruppierung für Tooltip");
            await Inspect(Rows().Single(r => r.IsGroup), null);
            Check(worker == w.WorkerId && w.Current?.Watching == true, "Gleicher Scanprozess mit aktiver Überwachung");
            void Preview(string name, bool directory)
            {
                const long mb = 1 << 20;
                var photos = new Folder("Fotos", [], [], 9374 * mb, 20914, 0);
                var film = new DiskFile("Ausstellung.mp4", 2024 * mb);
                var demo = new Folder(@"D:\Archiv", [photos], [film], photos.Bytes + film.Bytes, photos.FileCount + 1, 0);
                w.Width = 985;
                w.Height = 552;
                w.Location.Text = demo.Name;
                w.Free.Text = "";
                w.ShowFrame(new(1, new(demo, false, true), Views.Build(demo, [], "", Order.Size, true, default), 0));
                var selected = Rows().Single(r => r.IsFolder == directory);
                list.SelectedItem = selected;
                w.UpdateLayout();
                var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(selected);
                var scene = new Canvas { Background = new VisualBrush(w.Body) };
                TextElement.SetFontFamily(scene, w.FontFamily);
                TextElement.SetFontSize(scene, 14);
                var card = w.EntryCard(selected, out var dates);
                w.ShowTimes(dates, new(winter, summer, summer.AddDays(21)));
                Canvas.SetLeft(card, 145);
                Canvas.SetTop(card, container.TranslatePoint(new(0, container.ActualHeight + 3), w.Body).Y);
                scene.Children.Add(card);
                scene.Measure(w.Body.RenderSize);
                scene.Arrange(new Rect(w.Body.RenderSize));
                scene.UpdateLayout();
                Check(card.ActualHeight > 90 && Canvas.GetTop(card) + card.ActualHeight <= scene.ActualHeight, "Tooltip sichtbar");
                Snapshot(scene, name, 1, "artifacts/screenshots/entry-tips");
            }
            w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
            Preview("Ordner", true);
            w.Apply(new(Scheme.Light, 100, UiLanguage.German));
            Preview("Datei", false);
            w.Close();
            await w.Saving;
        }
        Console.WriteLine("Tooltips für Ordner, Dateien, Suche, größte Dateien, fehlende Ziele und Gruppen geprüft.");
    }
}
