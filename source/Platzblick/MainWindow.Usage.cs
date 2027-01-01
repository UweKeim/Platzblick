using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    CancellationTokenSource? usage;
    bool requestFast, allocated;

    void SizeMenu(object sender, RoutedEventArgs e)
    {
        var menu = Menu(SummarySize);
        if (overviewReturn != null)
        {
            AddItem(menu, T("OverviewBack"), () => BackToOverview(this, e));
            menu.IsOpen = true;
            return;
        }
        var measure = AddItem(menu, T("DiskSpace"), () => MeasureSpace(target), icon: "\uEDA2");
        measure.IsEnabled = CanMeasureTarget;
        AddItem(menu, T("FastScan"), () => Start(target, true), Current?.FastNtfs == true);
        AddItem(menu, T("NormalScan"), () => Start(target), !FolderSnapshot && !allocated && Current?.FastNtfs == false);
        AddItem(menu, T("AllocationScan"), () => Start(target, false, true), allocated).ToolTip = T("AllocationSnapshot") + "\n" + T("UsageHint");
        AddItem(menu, T("IndexTitle"), OpenIndex).IsEnabled = !FolderSnapshot && Path.IsPathFullyQualified(target);
        AddItem(menu, T("ExclusionTitle"), () => OpenExclusions(), HasExclusions).IsEnabled = Path.IsPathFullyQualified(target);
        AddItem(menu, T("OverviewMode"), () => Start(target, false, overview: true), folderOverview)
            .IsEnabled = Path.IsPathFullyQualified(target);
        if (folderOverview)
            AddItem(menu, T("OverviewRootOpen"), () => OpenFolderDetails(null)).IsEnabled = CanOpenOverview;
        menu.IsOpen = true;
    }

    internal async void MeasureSpace(string path)
    {
        if (FolderSnapshot || closed || installing || moving || usage != null) return;
        using var request = new CancellationTokenSource();
        usage = request;
        Browser.IsEnabled = false;
        UsagePath.Text = Display.FileLabel(path);
        UsageStatus.Text = T("Loading");
        UsageNumbers.Visibility = Visibility.Collapsed;
        UsageClose.Content = T("Cancel");
        UsagePanel.Visibility = Visibility.Visible;
        UsageClose.Focus();
        try
        {
            var query = new UsageQuery(path, target, settingsFile, Current?.ExclusionRevision);
            var result = await Task.Run(() => ReadUsage(query, request.Token));
            if (request != usage || closed) return;
            if (result == null) { UsageStatus.Text = T("ScanMemory"); return; }
            UsageLogical.Text = Format(result.Logical);
            UsagePhysical.Text = Format(result.Allocated);
            if (result.Files != 0 || result.Skipped == 0) UsageNumbers.Visibility = Visibility.Visible;
            UsageStatus.Text = (HasExclusions ? T("ExclusionActive", Current!.ExclusionCount) + "\n" : "") +
                Display.Files(result.Files) + (result.Shared > 0 ? " · " + T("SharedLinks", result.Shared) : "")
                + (result.Skipped > 0 ? "\n" + T("Ignored", result.Skipped) : "");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (request == usage) UsageStatus.Text = T("Failed");
        }
        finally
        {
            if (request == usage)
            {
                UsageClose.Content = T("Back");
                usage = null;
            }
        }

        static string Format(long bytes) => bytes < 1024 ? Display.Size(bytes) : Display.Size(bytes) + " · " + T("TipBytes", bytes);
    }

    void HideUsage()
    {
        if (UsagePanel.Visibility != Visibility.Visible) return;
        usage?.Cancel();
        usage = null;
        UsagePanel.Visibility = Visibility.Collapsed;
        Browser.IsEnabled = true;
        if (!closed) Rows.Focus();
    }

    void CloseUsage(object sender, RoutedEventArgs e) => HideUsage();

    sealed record UsageQuery(string Path, string Target, string Profile, string? ExclusionRevision);

    static async Task<DiskUsage?> ReadUsage(UsageQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(new ProcessStartInfo(ScanSession.WorkerExe, "--usage")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        })!;
        try
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(query));
            var read = child.StandardOutput.ReadLineAsync();
            while (!read.IsCompleted)
            {
                await Task.WhenAny(read, Task.Delay(1000, token));
                token.ThrowIfCancellationRequested();
                if (!read.IsCompleted && !child.HasExited && ScanSession.MemoryLimitReached(child)) return null;
            }
            var line = await read;
            return JsonSerializer.Deserialize<DiskUsage>(line ?? "") ?? throw new IOException();
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(); } catch (InvalidOperationException) { }
            }
        }
    }

    internal static int UsageWorker()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        UsageQuery? query;
        try { query = JsonSerializer.Deserialize<UsageQuery>(input.ReadLine() ?? "null"); }
        catch (JsonException) { return 1; }
        if (query is not { Path: not null, Target: not null, Profile: not null } ||
            !Path.IsPathFullyQualified(query.Path) || !Path.IsPathFullyQualified(query.Target)) return 1;
        var work = Task.Run(() =>
        {
            // Zwischen Scan und Messung könnte ein zweites Fenster die Regeln geändert haben.
            var rules = ScanExclusions.Load(query.Profile, query.Target);
            if (rules == null || rules.Revision != query.ExclusionRevision) throw new IOException();
            return DiskUsage.Measure(query.Path, CancellationToken.None, rules.Count > 0 ? rules : null);
        });
        // EOF also stops a blocked measurement if the parent application exits.
        if (Task.WhenAny(work, Task.Run(() => input.ReadLine())).GetAwaiter().GetResult() != work || !work.IsCompletedSuccessfully) return 1;
        Console.WriteLine(JsonSerializer.Serialize(work.Result));
        return 0;
    }
}
