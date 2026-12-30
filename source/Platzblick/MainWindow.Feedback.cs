using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    const string IssuesUrl = "https://github.com/UweKeim/Platzblick/issues";

    [DllImport("kernel32.dll")]
    static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    async void PrepareFeedback()
    {
        ShowFeedbackMode(true);
        if (IssueMatches.Children.Count != 0) RefreshIssueMatches();
        if (catalog?.IsFaulted == true) catalog = null;
        bool refresh = FeedbackMessage.Text.Length == 0 || PrivateOptions.Tag as string != Display.Culture.Name;
        if (refresh)
        {
            ResetLogPreview();
            PrivateOptions.Children.Clear();
            PrivateOptions.Tag = Display.Culture.Name;
        }
        FeedbackOptions.Children.Clear();
        void Offer(string value)
        {
            FeedbackOptions.Children.Add(new CheckBox { Content = value });
            if (refresh) PrivateOptions.Children.Add(new CheckBox { Content = value });
        }

        Offer($"Platzblick {CurrentVersion}");
        Offer($"Windows {Environment.OSVersion.Version}");
        if (GetPhysicallyInstalledSystemMemory(out var kb) && kb > 0)
            Offer(T("FeedbackMemory", kb / 1048576d));
        if (!stopped && Current is { Scanning: false, Error: null } snapshot)
        {
            Offer(T("FeedbackFiles", snapshot.Root.FileCount));
            Offer(T("FeedbackDuration", elapsed.Elapsed.TotalSeconds));
        }

        var path = target;
        var first = FeedbackOptions.Children[0];
        var drive = await Task.Run(() => FeedbackDrive(path));
        if (!closed && Feedback.Visibility == Visibility.Visible && first == FeedbackOptions.Children[0] && drive != null)
            Offer(T("FeedbackDrive", T(drive)));
    }

    static string? FeedbackDrive(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        if (path.StartsWith(@"\\"))
            return path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\") ? null : "DriveNetwork";
        try
        {
            return new DriveInfo(path).DriveType switch
            {
                DriveType.Fixed => "DriveFixed",
                DriveType.Removable => "DriveRemovable",
                DriveType.Network => "DriveNetwork",
                DriveType.CDRom => "DriveCDRom",
                DriveType.Ram => "DriveRam",
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    void ExistingIssuesClick(object sender, RoutedEventArgs e) => RunShell(new(IssuesUrl) { UseShellExecute = true });

    static string ChosenDetails(StackPanel options) => string.Join("\n", options.Children.Cast<CheckBox>()
        .Where(item => item.IsChecked == true).Select(item => (string)item.Content));

    void NewIssueClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: "bug" or "feature" or "performance" or "other" } button) return;
        var language = Display.Language.Code;
        var url = $"{IssuesUrl}/new?template={button.Tag}-{language}.yml";
        var details = ChosenDetails(FeedbackOptions);
        if (details.Length > 0) url += "&environment=" + Uri.EscapeDataString(details);
        RunShell(new(url) { UseShellExecute = true });
    }
}
