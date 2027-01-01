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
        AddItem(menu, T("DiskSpace"), () => MeasureSpace(target), icon: "\uEDA2");
        AddItem(menu, T("FastScan"), () => Start(target, true), Current?.FastNtfs == true);
        AddItem(menu, T("NormalScan"), () => Start(target), !allocated && Current?.FastNtfs == false);
        AddItem(menu, T("AllocationScan"), () => Start(target, false, true), allocated).ToolTip = T("AllocationSnapshot") + "\n" + T("UsageHint");
        AddItem(menu, T("IndexTitle"), OpenIndex).IsEnabled = Path.IsPathFullyQualified(target);
        menu.IsOpen = true;
    }

    internal async void MeasureSpace(string path)
    {
        if (closed || installing || moving || usage != null) return;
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
            var result = await Task.Run(() => ReadUsage(path, request.Token));
            if (request != usage || closed) return;
            if (result == null) { UsageStatus.Text = T("ScanMemory"); return; }
            UsageLogical.Text = Format(result.Logical);
            UsagePhysical.Text = Format(result.Allocated);
            if (result.Files != 0 || result.Skipped == 0) UsageNumbers.Visibility = Visibility.Visible;
            UsageStatus.Text = Display.Files(result.Files) + (result.Shared > 0 ? " · " + T("SharedLinks", result.Shared) : "")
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

    static async Task<DiskUsage?> ReadUsage(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(new ProcessStartInfo(ScanSession.WorkerExe, "--usage")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        })!;
        try
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(path));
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
        string? path;
        try { path = JsonSerializer.Deserialize<string>(input.ReadLine() ?? "null"); }
        catch (JsonException) { return 1; }
        if (path == null || !Path.IsPathFullyQualified(path)) return 1;
        var work = Task.Run(() => DiskUsage.Measure(path, CancellationToken.None));
        // EOF also stops a blocked measurement if the parent application exits.
        if (Task.WhenAny(work, Task.Run(() => input.ReadLine())).GetAwaiter().GetResult() != work || !work.IsCompletedSuccessfully) return 1;
        Console.WriteLine(JsonSerializer.Serialize(work.Result));
        return 0;
    }
}
