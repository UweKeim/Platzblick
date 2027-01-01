using System.Windows;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    Task<string?>? exclusionRead;
    string? originalExclusions;
    bool savingExclusions;

    bool HasExclusions => Current?.ExclusionCount > 0;
    bool CanMeasureTarget => !FolderSnapshot && Current is { Error: not "ExclusionReadError" };

    async void OpenExclusions(string? folder = null)
    {
        if (overviewReturn != null || closed || installing || moving || savingExclusions || !Browser.IsEnabled || !Path.IsPathFullyQualified(target)) return;
        var path = target;
        Browser.IsEnabled = false;
        ExclusionTarget.Text = Display.FileLabel(path);
        ExclusionPanel.Visibility = Visibility.Visible;
        ExclusionRules.Clear();
        ExclusionRules.IsEnabled = ExclusionSave.IsEnabled = false;
        ExclusionStatus.Text = T("Busy");
        ExclusionCancel.Focus();
        var reading = exclusionRead = Task.Run(() => ScanExclusions.Read(settingsFile, path));
        var text = await reading;
        if (closed || reading != exclusionRead) return;
        exclusionRead = null;
        originalExclusions = text;
        if (text == null) { ExclusionStatus.Text = T("ExclusionReadError"); return; }
        if (folder != null)
            text = (text.Length == 0 ? "" : text.TrimEnd('\r', '\n') + "\r\n") + "\\" + Path.GetRelativePath(path, folder);
        ExclusionRules.Text = text;
        ExclusionRules.IsEnabled = ExclusionSave.IsEnabled = true;
        ExclusionStatus.Text = "";
        ExclusionRules.Focus();
        ExclusionRules.CaretIndex = text.Length;
        ExclusionRules.ScrollToEnd();
    }

    async void SaveExclusions(object sender, RoutedEventArgs e)
    {
        if (originalExclusions == null || !ExclusionPanel.IsVisible || savingExclusions || installing || moving) return;
        var text = ExclusionRules.Text;
        var path = target;
        if (ScanExclusions.Parse(path, text) == null)
        {
            ExclusionStatus.Text = T("ExclusionInvalid");
            ExclusionRules.Focus();
            return;
        }
        var original = originalExclusions;
        var active = scan;
        savingExclusions = true;
        ExclusionCancel.IsEnabled = ExclusionSave.IsEnabled = ExclusionRules.IsEnabled = false;
        ExclusionStatus.Text = T("Busy");
        var saved = await Task.Run(() => ScanExclusions.Save(settingsFile, path, original, text));
        savingExclusions = false;
        ExclusionCancel.IsEnabled = true;
        if (closed || active != scan || path != target || !ExclusionPanel.IsVisible) return;
        if (saved) Start(path, active?.Fast == true, allocated, folderOverview);
        else
        {
            ExclusionStatus.Text = T("SaveError");
            ExclusionSave.IsEnabled = ExclusionRules.IsEnabled = true;
            ExclusionRules.Focus();
        }
    }

    void CancelExclusions(object sender, RoutedEventArgs e)
    {
        if (!savingExclusions) HideExclusions();
    }

    void HideExclusions()
    {
        if (ExclusionPanel.Visibility != Visibility.Visible) return;
        exclusionRead = null;
        originalExclusions = null;
        ExclusionRules.Clear();
        ExclusionPanel.Visibility = Visibility.Collapsed;
        Browser.IsEnabled = true;
        if (!closed && !SummarySize.Focus()) Rows.Focus();
    }
}
