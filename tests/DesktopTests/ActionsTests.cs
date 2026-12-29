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
    static async Task Elevation(string temp)
    {
        string root = Directory.CreateDirectory(Path.Join(temp, "Übernahme mit Leerzeichen")).FullName;
        var settings = Path.Join(temp, "Übernahme.txt");
        var launch = new TaskCompletionSource<ProcessStartInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new MainWindow(root, Prepared(settings), settings)
        {
            Elevated = false, ShowActivated = false,
            Launch = info => launch.SetResult(info)
        };
        original.Show();
        await Until(() => original.Current?.Scanning == false, "Normaler Start");
        Check(original.Title == "Platzblick", "Normaler Fenstertitel");
        Choose(MenuItemAt(original, 1));
        var request = await launch.Task.WaitAsync(Limit);
        Check(request.ArgumentList is [var path, "--ready", _] && path == root && request.Verb == "runas" &&
            request.UseShellExecute && !MenuItemAt(original, 1).IsEnabled, "Rechte und Mehrfachstart");
        var id = Guid.ParseExact(request.ArgumentList[2], "N");
        var normal = new MainWindow(root, Prepared(settings), settings) { Elevated = false, ShowActivated = false };
        normal.ConfirmStartup(id);
        normal.Show();
        await Until(() => normal.Current?.Scanning == false, "Fehlende Erhöhung");
        normal.Close();
        Check(original.IsVisible, "Ursprüngliches Fenster vor Übergabe beendet");
        var admin = new MainWindow(root, Prepared(settings), settings) { Elevated = true, ShowActivated = false };
        admin.ConfirmStartup(id);
        admin.Show();
        await Until(() => !original.IsVisible && admin.IsVisible && admin.Current?.Root.Name == root, "Übergabe");
        Check(admin.Title == "Platzblick · Administrator" && !MenuItemAt(admin, 1).IsEnabled, "Administratortitel");
        admin.Close();
        Console.WriteLine("Simulierter Rechtewechsel mit echter Fensterübernahme, Bereitschaft und Titel geprüft.");
    }

    static async Task PermanentActions(string temp)
    {
        var root = Directory.CreateDirectory(Path.Join(temp, Guid.NewGuid().ToString("N"))).FullName;
        var folder = Directory.CreateDirectory(Path.Join(root, "Briefentwürfe")).FullName;
        var file = Path.Join(root, "Notiz.txt");
        var other = Path.Join(root, "Behalten.txt");
        File.WriteAllBytes(Path.Join(folder, "Text"), [1,2,3]);
        File.WriteAllBytes(file, [1,2]);
        File.WriteAllBytes(other, [1]);
        var window = Open(root, Path.Join(temp, "Actions.txt"));
        await Until(() => window.Current?.Scanning == false && window.Current.Root.Bytes == 6, "Löschdaten");
        async Task Preview(string target)
        {
            window.Rows.SelectedItem = window.Rows.Items.Cast<Row>().Single(r => r.FullPath == target);
            Check(window.PrepareRowMenu(), "Kontextmenü fehlt");
            var item = (MenuItem)window.Rows.ContextMenu!.Items[^1];
            Check(item.Header.ToString() == TextExtension.T("PermanentMenu"), "Aktion");
            Choose(item);
            await Until(() => window.ConfirmRecycle.IsEnabled, "Bestätigung aktiv");
            Check(window.RecyclePath.Text == target && window.ActionHint.Text == TextExtension.T("NoUndo") &&
                window.ConfirmRecycle.Content.ToString() == TextExtension.T("Permanent"), "Hinweis und Ziel");
        }
        var folderRow = window.Rows.Items.Cast<Row>().Single(r => r.FullPath == folder);
        window.Rows.SelectedItem = folderRow;
        window.BeginRecycle(folderRow with { Skipped = 1 }, true);
        Check(!window.RecyclePanel.IsVisible && window.Status.Text == TextExtension.T("IncompleteFolder") &&
            File.Exists(Path.Join(folder, "Text")), "Unvollständiger Ordner");

        await Preview(folder);
        Snapshot(window, "Endgueltig");
        foreach (var key in new[] { Key.Enter, Key.Space })
        {
            CheckCancellation(window, key);
            Check(Directory.Exists(folder), "Endgültiges Löschen abgebrochen");
            await Preview(folder);
        }
        KeyDown(window, Key.Escape);
        Check(!window.RecyclePanel.IsVisible && Directory.Exists(folder), "Abbruch");
        window.Width = 580;
        window.Height = 510;
        window.Apply(new(Scheme.Dark, 160, UiLanguage.English));
        await Preview(file);
        Snapshot(window, "DeleteEnglish", 1.5);
        var bottom = window.ConfirmRecycle.TranslatePoint(new Point(0, window.ConfirmRecycle.ActualHeight), window.Body);
        Check(bottom.Y <= window.Body.ActualHeight && window.ActionHint.Text.Contains("cannot be undone"), "Warnung bei 160 %");
        window.Rows.SelectedItem = window.Rows.Items.Cast<Row>().Single(r => r.FullPath == other);
        Check(!window.RecyclePanel.IsVisible && File.Exists(file), "Auswahlwechsel");
        window.Apply(new(Scheme.Light, 100, UiLanguage.German));
        await Preview(file);
        File.Move(file, file + ".alt");
        File.WriteAllBytes(file, [9,9]);
        Press(window.ConfirmRecycle);
        await Until(() => window.CancelRecycle.IsEnabled && !window.ConfirmRecycle.IsEnabled, "Ersatz erkannt");
        Check(File.ReadAllBytes(file)[0] == 9, "Ersatzdatei entfernt");
        window.Rows.SelectedIndex = -1;
        Check(window.RecyclePanel.IsVisible && window.RecycleCaption.Text.Contains("ersetzt") &&
            !window.ConfirmRecycle.IsVisible, "Fehler nach Verlust der Auswahl");
        Press(window.CancelRecycle);
        File.Delete(file + ".alt");
        window.Search.Text = "Notiz";
        await Until(() => window.Rows.Items.Count == 1 && window.Current!.Root.Bytes == 6, "Suchansicht");
        await Preview(file);
        Press(window.ConfirmRecycle);
        Press(window.ConfirmRecycle);
        await Until(() => !File.Exists(file) && window.Rows.Items.Count == 0 && window.Current!.Root.Bytes == 4 &&
            window.Status.Text.Contains("Endgültig gelöscht"), "Endgültige Löschung in der Suche");
        window.Search.Clear();
        await Until(() => window.Rows.Items.Count == 2, "Verbleibende Dateien");
        await Preview(folder);
        Press(window.ConfirmRecycle);
        await Until(() => !Directory.Exists(folder) && window.Rows.Items.Count == 1 && window.Current!.Root.Bytes == 1 &&
            !window.RecyclePanel.IsVisible, "Ordner und Inhalt");
        Check(File.ReadAllBytes(other).SequenceEqual(new byte[] {1}), "Fremdes Ziel");
        window.Stop();
        window.Rows.SelectedIndex = 0;
        window.BeginRecycle((Row)window.Rows.SelectedItem, true);
        Check(!window.RecyclePanel.IsVisible && window.Status.Text == TextExtension.T("RefreshFirst") &&
            File.Exists(other), "Abgebrochener Scan");
        window.Close();
        Console.WriteLine("Endgültiges Löschen von Datei und Ordner mit Bestätigung und Live-Summen geprüft.");
    }
}
