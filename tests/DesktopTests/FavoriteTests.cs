using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Platzblick;
using Platzblick.Core;
using static Platzblick.TextExtension;

static partial class Program
{
    static async Task FavoriteTests(string temp)
    {
        string profile = Path.Join(temp, "pin-profile"), storage = profile + ".favorites";
        string root = Directory.CreateDirectory(Path.Join(temp, "PinTest")).FullName;
        string folder = Directory.CreateDirectory(Path.Join(root, "Pläne_Å")).FullName;
        File.WriteAllText(Path.Join(folder, "Beispiel.txt"), "Test");
        var paths = new[] { @"C:\Projekte", @"D:\Fotos\Åland_2027", @"\\server\share\資料" };
        Check(Favorites.Read(profile) is [] && !File.Exists(storage), "Unbenutzte Favoriten");
        foreach (var path in paths) Check(Favorites.Edit(profile, path, true) == "FolderPinned", "Anheften");
        Check(Favorites.Edit(profile, paths[0] + @"\", true) == "FolderPinned" &&
            Favorites.Read(profile)!.SequenceEqual(paths), "Doppelte Anforderung");
        Check(Favorites.Read(profile + "Other") is [], "Getrenntes Profil");
        var w = Open(root, profile);
        async Task<ContextMenu> Menu()
        {
            Press(w.Drives);
            await Until(() => w.Drives.ContextMenu is { IsOpen: true, ActualHeight: > 0 }, "Laufwerksmenü");
            var menu = w.Drives.ContextMenu!;
            menu.UpdateLayout();
            return menu;
        }
        MenuItem Command(ContextMenu menu, string key) =>
            menu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, T(key)));
        async Task Act(ContextMenu menu, MenuItem command, string result)
        {
            menu.IsOpen = false;
            Choose(command);
            await Until(() => w.Status.Text == T(result), result);
            await w.Saving;
        }
        try
        {
            await Until(() => w.Current is { Scanning: false } && w.Rows.Items.Count == 1, "Testordner");
            foreach (var theme in new[] { Scheme.Light, Scheme.Dark })
            {
                w.Apply(new(theme, 100, UiLanguage.German, ReadOnly: true));
                var menu = await Menu();
                Check(menu.Items.OfType<MenuItem>().Take(3).Select(AutomationProperties.GetName).SequenceEqual(paths),
                    "Menüreihenfolge und vollständige Namen");
                Snapshot(menu, "Favorites" + theme, 1);
                menu.IsOpen = false;
            }
            w.Rows.SelectedIndex = 0;
            Check(w.PrepareRowMenu(), "Ordnermenü");
            var context = w.Rows.ContextMenu!;
            await Act(context, Command(context, "PinFolder"), "FolderPinned");
            Check(Favorites.Read(profile)!.Last() == folder, "Unterordner gespeichert");
            var first = await Menu();
            await Act(first, Command(first, "PinCurrent"), "FolderPinned");
            Check(Favorites.Read(profile)!.Last() == root, "Scanwurzel gespeichert");
            w.Close();
            await w.Saving;
            w = new MainWindow(root, Prepared(profile), profile) { Elevated = true, ShowActivated = false };
            w.Show();
            await Until(() => w.Current is { Scanning: false }, "Neustart");
            w.Apply(new(Scheme.Dark, 160, UiLanguage.Swedish, ReadOnly: true));
            var restarted = await Menu();
            Check(Command(restarted, "UnpinCurrent").IsEnabled, "Angeheftetes Ziel nach Neustart");
            var item = restarted.Items.OfType<MenuItem>().Single(x => AutomationProperties.GetName(x) == folder);
            restarted.IsOpen = false;
            Choose(item);
            await Until(() => w.Current is { Scanning: false } state && state.Root.Name == folder &&
                w.Rows.Items.Cast<Row>().SingleOrDefault()?.Name == "Beispiel.txt", "Angehefteten Ordner einlesen");
            var remove = await Menu();
            await Act(remove, Command(remove, "UnpinCurrent"), "FolderUnpinned");
            Check(!Favorites.Read(profile)!.Contains(folder) && File.Exists(Path.Join(folder, "Beispiel.txt")), "Nur Verweis entfernt");
            string missing = Path.Join(root, "Nicht vorhanden");
            Favorites.Edit(profile, missing, true);
            var menuMissing = await Menu();
            menuMissing.IsOpen = false;
            Choose(menuMissing.Items.OfType<MenuItem>().Single(x => AutomationProperties.GetName(x) == missing));
            await Until(() => w.Location.Text == missing, "Fehlendes Ziel gewählt");
            var drop = await Menu();
            await Act(drop, Command(drop, "UnpinCurrent"), "FolderUnpinned");
            Check(!Favorites.Read(profile)!.Contains(missing), "Fehlendes Ziel entfernt");
            w.Start(root);
            await Until(() => w.Current is { Scanning: false } state && state.Root.Name == root, "Rückkehr");
            var locked = await Menu();
            using (File.Open(storage, FileMode.Open, FileAccess.Read, FileShare.None))
                await Act(locked, Command(locked, "UnpinCurrent"), "PinError");
            Check(Favorites.Read(profile)!.Contains(root), "Gesperrte Liste blieb erhalten");
            var retry = await Menu();
            await Act(retry, Command(retry, "UnpinCurrent"), "FolderUnpinned");
            Check(Favorites.Read(profile)!.SequenceEqual(paths), "Wiederholung");
            string drive = Path.GetPathRoot(root)!;
            string longPath = Path.Join(root, new string('x', 240));
            foreach (var extra in new[] { drive, longPath, root, folder, missing })
                Favorites.Edit(profile, extra, true);
            w.Height = w.MinHeight;
            var full = await Menu();
            var items = full.Items.OfType<MenuItem>().ToArray();
            Check(items.Count(i => Equals(i.Header, drive) || AutomationProperties.GetName(i) == drive) == 1,
                "Angeheftetes Laufwerk nur einmal anzeigen");
            Check(items.Any(i => i.ToolTip is TextBlock block && block.Text == longPath), "Vollständiger Pfad im Tooltip");
            items.Last().BringIntoView();
            await Until(() => items.Last().TranslatePoint(new Point(), full).Y + items.Last().ActualHeight <= full.ActualHeight + 1,
                "Letzter Menüpunkt erreichbar");
            full.IsOpen = false;
            foreach (var extra in new[] { drive, longPath, root, folder, missing })
                Favorites.Edit(profile, extra, false);
        }
        finally { w.Close(); await w.Saving; }

        string[] more = [@"D:\", @"D:\a", @"D:\A", @"D:\b", @"D:\" + new string('s', 230)];
        var results = await Task.WhenAll(more.Select(path => Task.Run(() => Favorites.Edit(profile, path, true))));
        Check(results.All(result => result == "FolderPinned") && Favorites.Read(profile)!.ToHashSet().SetEquals(paths.Concat(more)),
            "Gleichzeitige Änderungen und Großschreibung");
        Check(Favorites.Edit(profile, root, true) == "PinLimit" && Favorites.Read(profile)!.Length == 8, "Grenze");
        foreach (var bytes in new byte[][] { [255], "relativ"u8.ToArray(), new byte[1024 * 1024 + 1] })
        {
            File.WriteAllBytes(storage, bytes);
            Check(Favorites.Read(profile) == null && Favorites.Edit(profile, root, true) == "PinError" &&
                File.ReadAllBytes(storage).SequenceEqual(bytes), "Beschädigte Datei bleibt erhalten");
        }
        Console.WriteLine("Favoriten mit Kontextmenü, Zielwechsel, Neustart, Fehlern, Parallelbetrieb und Wiederholung geprüft.");
    }
}
