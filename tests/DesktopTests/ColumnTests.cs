using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Platzblick;
using Platzblick.Core;

static partial class Program
{
    static async Task ColumnTests(string temp)
    {
        CheckColumnProfiles(temp);
        var path = Directory.CreateDirectory(Path.Join(temp, "Spaltentest")).FullName;
        var settings = Path.Join(temp, "Columns.txt");
        var w = Open(path, settings);
        await Until(() => w.Current is { Scanning: false, Watching: true }, "Leerer Ordner");
        void Option(int index, string name)
        {
            var button = Child<ButtonBase>(w.ColumnOptions.ItemContainerGenerator.ContainerFromIndex(index), name);
            Check(button is { IsVisible: true, IsEnabled: true }, $"Feld {index}, {name}");
            button!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        // Synthetic results keep file paths and sizes in the screenshots reproducible.
        void Sample(Order order = Order.Size)
        {
            const long gb = 1024L * 1024 * 1024;
            static Folder Branch(string name, long size, int count, int skipped = 0) =>
                new(name, [], [new("Beispiel", size * gb)], size * gb, count, skipped);
            var media = new Folder("Medien", [Branch("Filmprojekte", 62, 1341, 3), Branch("Fotos", 35, 18312), Branch("Audio", 6, 584)],
                [], 103 * gb, 20237, 3);
            var root = new Folder(@"D:\Archiv", [media, Branch("Sicherungen", 48, 3206, 17), Branch("Projekte", 12, 11862),
                Branch("Downloads", 5, 374), Branch("Dokumente", 3, 2958), Branch("Vorlagen", 1, 416)], [new("Export.zip", gb / 2)],
                172 * gb + gb / 2, 39054, 20);
            var view = Views.Build(root, [Path.Join(root.Name, media.Name)], "", order, true, default);
            w.ShowFrame(new(1, new(root, false, true), view, 0));
        }

        w.Width = 1080;
        w.Height = 665;
        w.Apply(new(Scheme.Dark, 100, UiLanguage.German));
        Sample();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Press(w.ChooseColumns);
        Option(3, "ShowField");
        Option(2, "MoveLeft");
        Option(1, "Wider");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(w, "SpaltenAuswahl");
        Press(w.ApplyColumns);
        Check(await w.Saving, "Spalten speichern");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(w, "SpaltenBaum");
        w.Apply(Preferences.Read(settings) with { Theme = Scheme.Light });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(w, "SpaltenHell");
        CheckColumnEdges(w, 0);
        Check(Child<TextBlock>(w.Rows.ItemContainerGenerator.ContainerFromIndex(0), "RowSkipped")!.Text == "3" &&
            Child<TextBlock>(w.Rows.ItemContainerGenerator.ContainerFromIndex(9), "RowSkipped")!.Text == "—", "Ordner und Datei");
        foreach (var zoom in new[] { 90, 100, 130, 160 })
        {
            foreach (var width in new[] { w.MinWidth, 705, 920, 1080 })
            {
                w.Width = width;
                w.Apply(Preferences.Read(settings) with { Zoom = zoom, Theme = Scheme.Light });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                CheckColumnEdges(w, 0);
                Check(w.BySize.IsVisible, "Größe als erste Spalte");
            }
        }
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        w.Apply(Preferences.Read(settings) with { Zoom = 160, Theme = Scheme.Light });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Press(w.ChooseColumns);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Snapshot(w, "SpaltenKlein", 1.5);
        Press(w.CancelColumns);
        foreach (var lang in new[] { UiLanguage.German, UiLanguage.English })
        {
            w.Apply(Preferences.Read(settings) with { Zoom = 160, Theme = Scheme.Light, Language = lang });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Press(w.ChooseColumns);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var last = Child<CheckBox>(w.ColumnOptions.ItemContainerGenerator.ContainerFromIndex(3), "ShowField")!;
            Check(last.TranslatePoint(new Point(0, last.ActualHeight), w.ColumnScroll).Y <= w.ColumnScroll.ActualHeight &&
                w.ApplyColumns.IsVisible && w.CancelColumns.IsVisible, "Vier Optionen und Aktionen bei 160 %");
            if (lang == UiLanguage.English) Snapshot(w, "ColumnsEnglish", 1.5);
            Press(w.CancelColumns);
        }
        w.Width = 1080;
        w.Height = 665;
        w.Apply(Preferences.Read(settings) with { Zoom = 100, Theme = Scheme.Dark });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.BySkipped.IsVisible, "Sortierspalte vor dem Verkleinern");
        Press(w.BySkipped);
        await Until(() => w.Rows.Items.Count == 0, "Ansicht nach Sortierung");
        w.Width = 710;
        w.Apply(Preferences.Read(settings) with { Zoom = 120, Theme = Scheme.Dark });
        Sample(Order.Skipped);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.HiddenSort.IsVisible && w.HiddenSort.Text.Contains("Übersprungen"), "Temporär ausgeblendete Sortierung");
        Snapshot(w, "SpaltenSortierung", 1.5);
        w.Width = 1080;
        w.Apply(Preferences.Read(settings) with { Zoom = 100 });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!w.HiddenSort.IsVisible && w.BySkipped.IsVisible && w.BySkipped.Content.ToString()!.Contains("↓"), "Breite und Sortierung wiederherstellen");
        w.Close();
        await ColumnWorkflow(temp, path, settings);
    }

    static void CheckColumnProfiles(string temp)
    {
        var file = Path.Join(temp, "AlteSpalten.txt");
        var basic = new Preferences(Scheme.Dark, 120, UiLanguage.German);
        foreach (var invalid in new[] { "", "###", "Size=0|Files=0|Files=0|Share=0",
            "Name=0|Share=0|Files=0|Skipped=0", "Other=0|Share=0|Files=0|Skipped=0",
            "Size=9|Share=0|Files=0|Skipped=0", "Size=0|Share=481|Files=0|Skipped=0",
            "Size=0|Share=-1|Files=0|Skipped=0", new string('a', 500) })
        {
            File.WriteAllLines(file, ["Dark", "120", "German", invalid]);
            Check(Preferences.Read(file) == basic, "Defekte Spalten ignorieren, Profil bewahren");
        }
        File.WriteAllLines(file, ["Dark", "120", "German"]);
        Check(Preferences.Read(file) == basic, "Dreizeilenprofil");
        File.WriteAllLines(file, ["Dark", "120"]);
        Check(Preferences.Read(file) == basic with { Language = UiLanguage.Auto }, "Zweizeilenprofil");

        var defaults = ColumnSpec.Defaults;
        Check(ColumnSpec.Encode(defaults) == null, "Standard ohne Profilzusatz");
        int cases = 0;
        foreach (var a in defaults)
        foreach (var b in defaults.Except([a]))
        foreach (var c in defaults.Except([a, b]))
        {
            var order = new[] { a, b, c, defaults.Except([a, b, c]).Single() };
            for (int mask = 0; mask < 16; mask++)
            {
                var layout = order.Select((column, i) => column with
                {
                    Width = i % 2 == 0 ? column.Minimum : ColumnSpec.Maximum,
                    Visible = (mask & (1 << i)) != 0
                }).ToArray();
                var text = ColumnSpec.Encode(layout);
                Check(ColumnSpec.Decode(text).SequenceEqual(layout), "Reihenfolge, Sichtbarkeit und Breite speichern");
                foreach (int width in new[] { 0, 330, 510, 650, 735, 1080, 2560 })
                {
                    var values = ColumnSpec.Fit(layout, width);
                    Check(values.Sum() <= Math.Max(0, width - 176), "Name hat Platz");
                    for (int i = 0; i < values.Length; i++)
                    {
                        Check(values[i] == 0 || layout[i].Visible && values[i] >= layout[i].Minimum &&
                            values[i] <= layout[i].Width, "Zulässige Breite");
                        if (width == 2560) Check(values[i] == (layout[i].Visible ? layout[i].Width : 0), "Breite nach Vergrößerung");
                    }
                    Check(width == 0 || mask == 0 || values.Sum() != 0, "Mindestens eine gewählte Spalte sichtbar");
                    cases++;
                }
            }
        }
        Check(cases == 2688, "Anzahl Layouts");
    }

    static void CheckColumnEdges(MainWindow w, int index)
    {
        var container = w.Rows.ItemContainerGenerator.ContainerFromIndex(index);
        foreach (var header in new[] { w.BySize, w.ByShare, w.ByFiles, w.BySkipped })
        {
            var cell = Child<FrameworkElement>(container, "Row" + header.Tag)!;
            Check(cell != null && cell.IsVisible == header.IsVisible, $"Sichtbarkeit {header.Tag}");
            if (!header.IsVisible) continue;
            var right = header.TranslatePoint(new Point(header.ActualWidth, 0), w.Body).X;
            var difference = right - cell!.TranslatePoint(new Point(cell.ActualWidth, 0), w.Body).X;
            double expected = cell is TextBlock ? 9 : 0;
            Check(Math.Abs(difference - expected) < 2, $"Kante {header.Tag} · Differenz {difference}");
        }
        Check(w.ByName.IsVisible && w.ByName.ActualWidth >= 48, "Name bleibt sichtbar");
    }

    static void ResizeField(MainWindow w, Order order, double move, bool cancel = false)
    {
        var thumb = w.HeadingGrid.Children.OfType<Thumb>().Single(t => (string)t.Tag == order.ToString());
        Check(thumb.IsVisible && thumb.ActualWidth > 0, "Greifbare Trennlinie");
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        thumb.RaiseEvent(new DragDeltaEventArgs(move, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        thumb.RaiseEvent(new DragCompletedEventArgs(move, 0, cancel) { RoutedEvent = Thumb.DragCompletedEvent });
        w.UpdateLayout();
    }

    static async Task ColumnWorkflow(string temp, string path, string settings)
    {
        var samples = Directory.CreateDirectory(Path.Join(path, "Beispiele")).FullName;
        for (int i = 0; i < 145; i++) File.WriteAllBytes(Path.Join(samples, $"Foto {i:000}.dat"), new byte[150 - i]);
        var w = Open(path, settings);
        w.Width = 1080;
        await Until(() => w.Current is { Scanning: false, Watching: true } && w.Rows.Items.Count == 1, "Neustart mit Spalten");
        Check(w.BySkipped.IsVisible && Grid.GetColumn(w.ByFiles) == 2 && Math.Abs(w.ByFiles.ActualWidth - 128) < 1, "Gespeichertes Layout");
        int? worker = w.WorkerId;
        CheckColumnEdges(w, 0);

        void Click(int index, string control)
        {
            var item = Child<ButtonBase>(w.ColumnOptions.ItemContainerGenerator.ContainerFromIndex(index), control)!;
            Check(item.IsEnabled && item.IsVisible, $"Spaltenoption {control} erreichbar");
            item.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        w.Toggle((Row)w.Rows.Items[0]);
        await Until(() => w.Rows.Items.Count == 102, "Ordner öffnen");
        w.Rows.SelectedIndex = 1;
        Check(KeyDown(w.Rows, Key.Right), "Blättern");
        await Until(() => w.Rows.Items[1] is Row { Page.Offset: 100 }, "Zweite Seite");
        w.Rows.SelectedIndex = 29;
        w.Rows.ScrollIntoView(w.Rows.SelectedItem);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var selected = w.Rows.SelectedItem;
        double Top() => ((FrameworkElement)w.Rows.ItemContainerGenerator.ContainerFromIndex(29))
            .TranslatePoint(new Point(), w.Rows).Y;
        double before = Top();
        var profile = Preferences.Read(settings);
        ResizeField(w, Order.Files, -35, cancel: true);
        Check(Preferences.Read(settings) == profile && Math.Abs(w.ByFiles.ActualWidth - 128) < 1, "Ziehen abbrechen");
        ResizeField(w, Order.Files, -35);
        Check(await w.Saving && Math.Abs(w.ByFiles.ActualWidth - 163) < 1 &&
            ColumnSpec.Decode(Preferences.Read(settings).Columns)[1].Width == 163, "Breite gezogen und gespeichert");
        CheckColumnEdges(w, 29);

        w.ByFiles.Focus();
        var rightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.MouseUpEvent };
        w.ByFiles.RaiseEvent(rightClick);
        Check(rightClick.Handled && w.ColumnsPanel.IsVisible, "Rechtsklick auf die Spaltenüberschrift");
        Press(w.CancelColumns);
        Check(KeyDown(w.BySize, Key.Apps) && w.ColumnsPanel.IsVisible, "Menütaste am Spaltenkopf");
        Press(w.CancelColumns);
        w.ChooseColumns.Focus();
        Press(w.ChooseColumns);
        Check(w.ColumnsPanel.IsVisible && !w.Browser.IsHitTestVisible &&
            !ApplicationCommands.New.CanExecute(null, w.ApplyColumns), "Modale Auswahl");
        var first = w.ColumnOptions.ItemContainerGenerator.ContainerFromIndex(0);
        var check = Child<CheckBox>(first, "ShowField")!;
        Check(check.IsFocused && !Child<Button>(first, "MoveLeft")!.IsEnabled &&
            !Child<Button>(w.ColumnOptions.ItemContainerGenerator.ContainerFromIndex(3), "MoveRight")!.IsEnabled,
            "Fokus und Verschiebegrenzen");
        Check(check.MoveFocus(new(FocusNavigationDirection.Next)) && Child<Button>(first, "Narrower")!.IsFocused &&
            AutomationProperties.GetName(Child<Button>(first, "Wider")!).Contains("Größe"), "Tabfolge und zugängliche Namen");
        Click(0, "ShowField");
        Check(w.HiddenSort.IsVisible && w.HiddenSort.Text.Contains("Größe") && w.HiddenSort.Text.Contains("↓"), "Ausgeblendete Sortierung");
        Check(KeyDown(w.ApplyColumns, Key.Escape), "Abbruch mit Escape");
        Check(w.ChooseColumns.IsFocused && !w.HiddenSort.IsVisible && w.BySize.IsVisible, "Fokus und Ansicht wiederhergestellt");
        Press(w.ChooseColumns);
        Click(0, "MoveRight");
        Click(1, "ShowField");
        Press(w.ApplyColumns);
        Check(await w.Saving, "Geänderte Ansicht übernommen");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(w.WorkerId == worker && w.Rows.SelectedItem == selected && Math.Abs(before - Top()) < 2 &&
            w.Rows.Items[1] is Row { Page.Offset: 100 } && w.Rows.Items[0] is Row { Expanded: true }, "Scan, Seite, Scrollposition und Auswahl");
        CheckColumnEdges(w, 29);
        w.Search.Text = "Foto 023";
        await Until(() => w.Rows.Items.Count == 1 && w.Rows.Items[0] is Row { Name: "Foto 023.dat" }, "Suche vor Spaltenwechsel");
        w.Rows.SelectedIndex = 0;
        Press(w.BySkipped);
        await Until(() => w.BySkipped.Content.ToString()!.Contains("↓") && !w.HiddenSort.IsVisible, "Nach übersprungenen Einträgen absteigend");
        Press(w.BySkipped);
        Press(w.ChooseColumns);
        Click(3, "ShowField");
        Click(2, "ShowField");
        Click(0, "ShowField");
        Press(w.ApplyColumns);
        Check(await w.Saving && w.HiddenSort.Text.Contains("Übersprungen") && w.HiddenSort.Text.Contains("↑") &&
            w.ByName.IsVisible && !w.ByFiles.IsVisible && !w.ByShare.IsVisible && !w.BySkipped.IsVisible && !w.BySize.IsVisible,
            "Nur Name und aktueller Sortierschlüssel");
        Check(w.Search.Text == "Foto 023" && w.WorkerId == worker && w.Rows.SelectedItem is Row { Name: "Foto 023.dat" }, "Suche und Auswahl erhalten");

        Press(w.ChooseColumns);
        File.WriteAllBytes(Path.Join(samples, "Foto 023 neu.dat"), [1, 2]);
        await Until(() => w.Rows.Items.Count == 2, "Liveänderung unter dem Dialog");
        Press(w.ResetColumns);
        Press(w.CancelColumns);
        Check(!w.BySize.IsVisible && w.HiddenSort.IsVisible, "Standardvorschau abbrechen");
        Press(w.ChooseColumns);
        Press(w.ResetColumns);
        Press(w.ApplyColumns);
        Check(await w.Saving && Preferences.Read(settings).Columns == null && !w.BySkipped.IsVisible &&
            w.BySize.IsVisible && w.ByShare.IsVisible && w.ByFiles.IsVisible, "Standard gespeichert");
        var original = File.ReadAllText(settings);
        using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Press(w.ChooseColumns);
            Click(3, "ShowField");
            Press(w.ApplyColumns);
            Check(!await w.Saving && w.BySkipped.IsVisible, "Dateisperre und sofortige Anzeige");
            await Until(() => w.Status.Text == TextExtension.T("SaveError"), "Sichtbarer Speicherfehler");
        }
        Check(File.ReadAllText(settings) == original, "Profil nach Fehler unverändert");
        var peer = Open(path, settings);
        await Until(() => peer.Current?.Watching == true, "Zweites Fenster");
        peer.Change(p => p with { Zoom = 130, Language = UiLanguage.English });
        Press(w.ChooseColumns);
        Press(w.ApplyColumns);
        w.Close();
        peer.Close();
        Check(await w.Saving && await peer.Saving, "Erneut speichern und sofort schließen");
        var final = Preferences.Read(settings);
        Check(final.Zoom == 130 && final.Language == UiLanguage.English &&
            ColumnSpec.Decode(final.Columns)[3].Visible, "Gleichzeitige Anzeigeänderungen erhalten");
        var restarted = Open(path, settings);
        await Until(() => restarted.Current?.Watching == true, "Profil nach Neustart");
        Check(restarted.BySkipped.IsVisible && restarted.BySkipped.Content.ToString() == "Skipped" &&
            restarted.Scale.ScaleX == 1.3, "Neustart in Englisch");
        restarted.Close();
        Console.WriteLine("2.688 Spaltenlayouts, Sortieren, Breiten, Fokus, Liveänderung und Speichern geprüft.");
    }
}
