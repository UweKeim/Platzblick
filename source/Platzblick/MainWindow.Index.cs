using System.Windows;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    Task<bool>? indexReading;
    bool? indexEnabled;
    bool indexChanging, indexChangeFailed;

    async void OpenIndex()
    {
        if (FolderSnapshot || closed || installing || moving || indexChanging || !Browser.IsEnabled || !Path.IsPathFullyQualified(target)) return;
        string path = target;
        Browser.IsEnabled = false;
        IndexTarget.Text = Display.FileLabel(path);
        IndexPath.Text = Display.FileLabel(ScanIndex.DirectoryFor(settingsFile, path));
        IndexPanel.Visibility = Visibility.Visible;
        indexEnabled = null;
        indexChangeFailed = false;
        RenderIndex();
        IndexClose.Focus();
        var reading = indexReading = Task.Run(() => ScanIndex.Enabled(settingsFile, path));
        var enabled = await reading;
        if (indexReading != reading || closed) return;
        indexReading = null;
        indexEnabled = enabled;
        RenderIndex();
    }

    void RenderIndex()
    {
        var state = indexEnabled switch
        {
            null => "Loading",
            true => Current?.IndexState ?? "IndexOn",
            false => "IndexOff"
        };
        var status = T(indexChanging ? "Busy" : indexChangeFailed ? "IndexChangeFailed" : state);
        if (IndexStatus.Text != status) IndexStatus.Text = status;
        IndexClose.IsEnabled = !indexChanging;
        IndexToggle.IsEnabled = indexEnabled.HasValue && !indexChanging;
        IndexToggle.Content = T(indexEnabled == true ? "IndexDisable" : "IndexEnable");
    }

    async void ToggleIndex(object sender, RoutedEventArgs e)
    {
        if (!IndexPanel.IsVisible || indexChanging || indexEnabled is not bool enabled) return;
        string path = target;
        var active = scan;
        indexChanging = true;
        indexChangeFailed = false;
        RenderIndex();
        bool success = await Task.Run(() => enabled ? ScanIndex.Disable(settingsFile, path) : ScanIndex.Enable(settingsFile, path));
        indexChanging = false;
        if (closed || !IndexPanel.IsVisible || active != scan || path != target) return;
        if (success)
        {
            Start(path, active?.Fast == true);
            Notify(T(enabled ? "IndexOff" : "IndexOn"));
        }
        else
        {
            indexChangeFailed = true;
            RenderIndex();
            IndexToggle.Focus();
        }
    }

    void CloseIndex(object sender, RoutedEventArgs e)
    {
        if (!indexChanging) HideIndex();
    }

    void HideIndex()
    {
        if (IndexPanel.Visibility != Visibility.Visible) return;
        indexReading = null;
        IndexPanel.Visibility = Visibility.Collapsed;
        Browser.IsEnabled = true;
        if (!closed && !SummarySize.Focus()) Rows.Focus();
    }
}
