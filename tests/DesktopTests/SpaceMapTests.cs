using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task SpaceMapTests(string temp)
    {
        const int mb = 1 << 20;
        var root = Directory.CreateDirectory(Path.Join(temp, "Platzverteilung")).FullName;
        var scope = Directory.CreateDirectory(Path.Join(root, "Fotos")).FullName;
        var nested = Directory.CreateDirectory(Path.Join(scope, "Reise")).FullName;
        var twin = Directory.CreateDirectory(Path.Join(root, "Fotos alt", "Reise")).FullName;
        var empty = Directory.CreateDirectory(Path.Join(root, "0 Leer")).FullName;
        var zeros = Directory.CreateDirectory(Path.Join(root, "Nullgrößen", "Nullordner")).Parent!.FullName;
        var destination = Directory.CreateDirectory(Path.Join(temp, "Anderes Ziel")).FullName;
        var file = Path.Join(nested, "Ziel.bin");
        var changing = Path.Join(scope, "Probe10.bin");
        var skipped = Path.Join(scope, "Probe11.bin");
        await Task.Run(() =>
        {
            for (int i = 0; i < 12; i++) File.WriteAllBytes(Path.Join(scope, $"Probe{i:D2}.bin"), new byte[24 - i]);
            for (int i = 0; i < 130; i++) File.WriteAllBytes(Path.Join(nested, $"A{i:D3}.bin"), [1]);
            File.WriteAllBytes(file, Enumerable.Repeat((byte)2, 300).ToArray());
            File.WriteAllBytes(Path.Join(twin, "Ziel.bin"), new byte[90]);
            File.WriteAllBytes(Path.Join(scope, "Null.bin"), []);
            File.WriteAllBytes(Path.Join(zeros, "Null.bin"), []);
            File.WriteAllBytes(Path.Join(destination, "Einzeln.bin"), new byte[7]);
        });

        string[] Entries() => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order().ToArray();
        var originalEntries = Entries();
        var profile = Path.Join(temp, "Platzverteilung.txt");
        Check(new Preferences(GroupBelow: mb).Save(profile), "Kleindateien im Baum gruppieren");
        bool low = false;
        int launches = 0;
        var w = new MainWindow(root, Prepared(profile), profile)
        {
            Elevated = false, ShowActivated = false,
            MemoryLimit = _ => Volatile.Read(ref low), Launch = _ => Interlocked.Increment(ref launches)
        };
        w.Show();
        var rows = w.Rows;
        var list = w.MapRows;
        IEnumerable<Row> Tree() => rows.Items.Cast<Row>();
        IEnumerable<MapItem> MapItems() => list.Items.Cast<MapItem>();
        MapItem? Item(string name) => MapItems().SingleOrDefault(item => item.Name == name);
        MapItem? Selected() => list.SelectedItem as MapItem;
        bool Ready(string path) => w.Current is { Scanning: false, Watching: true } && w.Current.Root.Name == path &&
            rows.IsVisible && w.Map.IsEnabled;
        bool Shows(string path, long total, int count) => w.MapDetails.IsVisible && list.IsVisible &&
            w.MapPath.Text == path && w.MapTotal.Text == Display.Size(total) && list.Items.Count == count;
        bool Message() => w.MapMessage.IsVisible && w.MapMessage.Text.Length > 0 && w.MapMessage.Text != T("Busy");
        bool EmptyMessage() => w.MapEmpty.IsVisible && w.MapEmpty.Text.Length > 0 && w.MapEmpty.Text != T("Busy");
        bool At(string path) => rows.IsVisible && !w.MapDetails.IsVisible && rows.Tag is "" &&
            rows.SelectedItem is Row row && row.FullPath == path;
        void Branch(string path)
        {
            rows.SelectedItem = Tree().Single(r => r.FullPath == path);
            Check(w.PrepareRowMenu(), "Ordnermenü für Platzverteilung");
            var item = rows.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, T("Map")));
            Check(item.IsEnabled, "Platzverteilung im Ordnermenü verfügbar");
            Choose(item);
        }

        await Until(() => Ready(root) && Tree().Any(r => r.FullPath == scope), "Baum vor der Platzverteilung");
        var worker = w.WorkerId;
        Check(worker != null && w.Map.IsVisible, "Platzverteilung für das ganze Ziel verfügbar");
        rows.SelectedItem = Tree().Single(r => r.FullPath == scope);
        Press(w.Map);
        await Until(() => Shows(root, 742, 2) && w.MapChart.Children.Count > 0, "Flächen für das gesamte Ziel");
        Check(!rows.IsVisible && !w.MapUp.IsEnabled && MapItems().Select(i => (i.Name, i.Bytes, i.IsFolder))
            .SequenceEqual(new[] { ("Fotos", 652L, true), ("Fotos alt", 90L, true) }), "Positive Stammordner und Gesamtgröße");
        list.SelectedItem = Item("Fotos");
        Check(w.MapOpen.IsEnabled && w.MapJump.IsEnabled, "Ordner kann geöffnet oder im Baum angezeigt werden");
        var folderTile = (Button)w.MapChart.Children[0];
        folderTile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        await Until(() => Shows(scope, 652, 13) && w.MapUp.IsEnabled, "Unterordner der Wurzel öffnen");
        Press(w.MapUp);
        await Until(() => Shows(root, 742, 2) && !w.MapUp.IsEnabled, "Eine Ebene zur Wurzel");
        Press(w.MapBack);
        await Until(() => At(scope), "Auswahl im Baum nach Rückkehr");
        Check(w.WorkerId == worker, "Gleicher Scanprozess für Baum und Platzverteilung");

        Press(w.ByName);
        await Until(() => Tree().FirstOrDefault()?.FullPath == empty, "Namenssortierung vor Sprung zur Gruppenseite");
        Branch(scope);
        await Until(() => Shows(scope, 652, 13) && Item("") is { IsOther: true, Bytes: 13, Count: 1 }, "Zwölf Flächen und Rest");
        Check(!w.MapUp.IsEnabled && MapItems().Where(i => !i.IsOther).Select(i => i.Bytes)
            .SequenceEqual(new long[] { 430, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14 }),
            "Absteigende Größen, Nullbyte-Datei beansprucht keine Fläche");
        list.SelectedItem = Item("");
        Check(!w.MapOpen.IsEnabled && !w.MapJump.IsEnabled, "Rest ohne Öffnen oder Sprung");
        KeyDown(list, Key.Enter);
        KeyDown(list, Key.Back);
        Check(Shows(scope, 652, 13), "Rest bleibt an der Einstiegsgrenze");

        list.SelectedItem = Item("Reise");
        Check(KeyDown(list, Key.Enter), "Ordner mit Eingabe öffnen");
        await Until(() => Shows(nested, 430, 13) && Item("") is { IsOther: true, Bytes: 119, Count: 119 }, "Viele kleine Geschwister");
        Check(KeyDown(list, Key.Back), "Rücktaste nach oben");
        await Until(() => Shows(scope, 652, 13), "Rücktaste kehrt zur Einstiegsebene zurück");
        list.SelectedItem = Item("Reise");
        Press(w.MapOpen);
        await Until(() => Shows(nested, 430, 13), "Taste zum Öffnen");
        Press(w.MapUp);
        await Until(() => Shows(scope, 652, 13), "Öffnen und zurück");
        list.SelectedItem = Item("Reise");
        var originalKeyboard = new byte[256];
        Check(GetKeyboardState(originalKeyboard), "Tastaturzustand");
        var ctrlKeyboard = (byte[])originalKeyboard.Clone();
        ctrlKeyboard[0x11] = ctrlKeyboard[0xA2] = 128;
        try
        {
            Check(SetKeyboardState(ctrlKeyboard) && Keyboard.Modifiers == ModifierKeys.Control &&
                KeyDown(list, Key.Enter), "Strg+Eingabe zeigt den gewählten Ordner im Baum");
        }
        finally { Check(SetKeyboardState(originalKeyboard), "Tastaturzustand wiederherstellen"); }
        await Until(() => At(nested), "Exakter Ordner bei gleichnamigem Zweig");

        Branch(nested);
        await Until(() => Shows(nested, 430, 13) && Item("Ziel.bin") is { Bytes: 300, IsFolder: false }, "Datei in der Platzverteilung");
        list.SelectedItem = Item("Ziel.bin");
        KeyDown(list, Key.Delete);
        Check(!w.RecyclePanel.IsVisible && !w.ConfirmRecycle.IsEnabled && File.Exists(file) &&
            !w.MapOpen.IsEnabled && w.MapJump.IsEnabled && Volatile.Read(ref launches) == 0, "Entf öffnet keine Dateiaktion");
        Check(KeyDown(list, Key.Enter), "Datei mit Eingabe im Baum zeigen");
        await Until(() => At(file) && Tree().Any(r => r.Page is { Offset: 100, Total: 131 }), "Exakte Datei auf zweiter Gruppenseite");
        Check(w.WorkerId == worker && Volatile.Read(ref launches) == 0, "Sprung bleibt im Scan und öffnet keinen Explorer");

        w.Search.Text = "Fotos";
        await Until(() => rows.Tag is "Search" && rows.Items.Count == 2, "Zwei ähnliche Ordner in der Suche");
        Branch(scope);
        await Until(() => Shows(scope, 652, 13), "Platzverteilung eines Suchtreffers");
        Check(KeyDown(list, Key.Escape), "Platzverteilung mit Esc schließen");
        await Until(() => Ready(root) && rows.Tag is "Search" && w.Search.Text == "Fotos" && rows.Items.Count == 2 &&
            (rows.SelectedItem as Row)?.FullPath == scope, "Suche und Auswahl wiederhergestellt");
        Branch(scope);
        await Until(() => Shows(scope, 652, 13), "Suchtreffer erneut öffnen");
        list.SelectedItem = Item("Probe10.bin");
        File.WriteAllBytes(changing, new byte[600]);
        await Until(() => Shows(scope, 1238, 13) && MapItems().FirstOrDefault()?.Name == "Probe10.bin" &&
            Selected() is { Name: "Probe10.bin", Bytes: 600 }, "Auswahl bleibt bei neuer Reihenfolge erhalten");
        File.WriteAllBytes(changing, []);
        await Until(() => Shows(scope, 638, 12) && Item("") == null && Item("Probe10.bin") == null &&
            Selected() == null && !w.MapJump.IsEnabled && !w.MapOpen.IsEnabled, "Nullgröße entfernt Auswahl ohne Nachbarsprung");
        KeyDown(list, Key.Enter);
        Check(Shows(scope, 638, 12), "Eingabe ohne Auswahl lässt die Platzverteilung geöffnet");
        File.WriteAllBytes(changing, new byte[14]);
        await Until(() => Shows(scope, 652, 13) && Item("")?.Bytes == 13, "Datei wieder im Diagramm");
        File.SetAttributes(skipped, FileAttributes.Offline);
        await Until(() => Shows(scope, 639, 12) && Message(), "Ausgelassene Datei gekennzeichnet");
        File.SetAttributes(skipped, FileAttributes.Normal);
        await Until(() => Shows(scope, 652, 13) && !Message(), "Auslassung behoben");

        var archive = Path.Join(root, "Archiv");
        Directory.Move(scope, archive);
        await Until(() => w.MapDetails.IsVisible && w.MapPath.Text == scope && list.Items.Count == 0 && EmptyMessage() &&
            !w.MapOpen.IsEnabled && !w.MapJump.IsEnabled, "Fehlender Ordner ohne Nachbarsprung");
        var missing = w.MapEmpty.Text;
        Press(w.MapBack);
        await Until(() => Ready(root) && rows.Items.Count == 1 && Tree().Single().FullPath == Directory.GetParent(twin)!.FullName,
            "Verbleibender Suchtreffer nach Umbenennung");
        Directory.Move(archive, scope);
        await Until(() => rows.Items.Count == 2, "Ursprünglicher Ordner wieder in der Suche");
        Press(w.Clear);
        await Until(() => rows.Tag is "" && Tree().Any(r => r.FullPath == zeros), "Baum mit leeren Ordnern");
        foreach (var path in new[] { empty, zeros })
        {
            Branch(path);
            await Until(() => Shows(path, 0, 0) && EmptyMessage() && w.MapEmpty.Text != missing, "Leerer Stand für " + Path.GetFileName(path));
            Check(!w.MapOpen.IsEnabled && !w.MapJump.IsEnabled && !w.MapUp.IsEnabled, "Keine Aktionen bei leerer Platzverteilung");
            Press(w.MapBack);
            await Until(() => At(path), "Zurück zum ausgewählten leeren Ordner");
        }

        Branch(scope);
        w.Start(destination);
        await Until(() => Ready(destination) && rows.Items.Count == 1, "Zielwechsel mit offener Anfrage");
        Check(!w.MapDetails.IsVisible && list.Items.Count == 0 && w.Search.Text == "" && w.WorkerId != worker,
            "Ansicht und Anfrage des alten Ziels verworfen");
        Press(w.Map);
        await Until(() => Shows(destination, 7, 1) && Item("Einzeln.bin")?.Bytes == 7, "Einzeldatei am neuen Ziel");
        worker = w.WorkerId;
        w.Stop();
        await Until(() => Shows(destination, 7, 1) && Message() && w.Status.Text == T("Incomplete"), "Angehaltener Stand bleibt sichtbar");
        Check(w.WorkerId == worker, "Anhalten startet keinen Scan neu");
        Check(KeyDown(list, Key.F5), "F5 startet das angehaltene Ziel neu");
        await Until(() => Ready(destination) && w.WorkerId != worker && !w.MapDetails.IsVisible && list.Items.Count == 0,
            "Neuer Scan verwirft angehaltene Platzverteilung");
        Press(w.Map);
        await Until(() => Shows(destination, 7, 1), "Platzverteilung nach F5");
        Volatile.Write(ref low, true);
        await Until(() => w.Current?.Error == "ScanMemory" && w.WorkerId == null, "Speichergrenze in der Platzverteilung");
        Check(!w.MapDetails.IsVisible && !w.Map.IsEnabled && list.Items.Count == 0, "Keine veraltete Platzverteilung bei Speichergrenze");
        Volatile.Write(ref low, false);
        Press(w.Restart);
        await Until(() => Ready(destination), "Wiederanlauf nach Speichergrenze");
        Press(w.Map);
        await Until(() => Shows(destination, 7, 1), "Platzverteilung nach Wiederanlauf");
        list.SelectedItem = Item("Einzeln.bin");
        Press(w.MapJump);
        await Until(() => At(Path.Join(destination, "Einzeln.bin")), "Schaltfläche zeigt die Einzeldatei im Baum");
        w.Close();
        await w.Saving;
        Check(originalEntries.SequenceEqual(Entries()) && File.ReadAllBytes(file).SequenceEqual(Enumerable.Repeat((byte)2, 300)) &&
            new FileInfo(changing).Length == 14 && new FileInfo(skipped).Length == 13 && new FileInfo(Path.Join(destination, "Einzeln.bin")).Length == 7,
            "Testbestand nach Rückkehr vollständig");
        Console.WriteLine("Platzverteilung, Navigation, Sprünge, Suche, Live-Änderungen und Grenzen geprüft.");
    }
}
