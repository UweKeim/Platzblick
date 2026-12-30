using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    internal WindowInstances? Instances { get; init; }
    internal bool LastWindow { get; init; }
    internal bool ForceWindow { get; init; }
    internal bool Benchmark { get; init; }
    TaskCompletionSource<Button?>? startDecision;
    bool measuring;

    void NewWindow()
    {
        if (launching || installing || moving || target.Length == 0) return;
        var command = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        command.ArgumentList.Add("--new-window");
        command.ArgumentList.Add(target);
        RunShell(command);
    }

    async Task<bool> ClaimWindow(string start)
    {
        if (Instances == null) return true;
        var handle = new WindowInteropHelper(this).Handle;
        bool separate = ForceWindow;
        Browser.IsEnabled = false;
        while (!closed)
        {
            var choice = Instances.Claim(handle, start, LastWindow, separate, out var peer);
            // The updater waits for ContentRendered before closing the previous window.
            for (int i = 0; (i < 10 && choice == StartChoice.Busy) ||
                 (i < 50 && choice == StartChoice.Updating && updateReady != null); i++)
            {
                await Task.Delay(choice == StartChoice.Updating ? 100 : 50);
                if (closed) return false;
                choice = Instances.Claim(handle, start, LastWindow, separate, out peer);
            }
            if (choice == StartChoice.Start)
            {
                Browser.IsEnabled = true;
                return true;
            }
            if (choice == StartChoice.Activate)
            {
                if (await Task.Run(() => Instances.Activate(peer)))
                {
                    confirmExisting?.Invoke();
                    if (!closed) Close();
                    return false;
                }
                choice = StartChoice.NoReply;
            }
            if (closed) return false;
            bool overlap = choice == StartChoice.Overlap;
            StartupTitle.Text = T(overlap ? "OverlapTitle" : "LaunchTitle");
            StartupHint.Text = T(choice switch
            {
                StartChoice.Overlap => "OverlapHint",
                StartChoice.Updating => "UpdatingHint",
                _ => "BusyHint"
            });
            StartupPath.Text = Display.FileLabel(start);
            StartupAction.Content = T(overlap ? "UseWindow" : "RetryUpdate");
            StartupSeparate.Visibility = overlap || choice == StartChoice.NoReply ? Visibility.Visible : Visibility.Collapsed;
            startDecision = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Browser.Visibility = Visibility.Hidden;
            StartupPanel.Visibility = Visibility.Visible;
            StartupAction.Focus();
            var button = await startDecision.Task;
            startDecision = null;
            StartupPanel.Visibility = Visibility.Collapsed;
            Browser.Visibility = Visibility.Visible;
            if (closed) return false;
            if (button == StartupCancel || button == null || overlap && button == StartupAction && await Task.Run(() => Instances.Activate(peer)))
            {
                if (!closed) Close();
                return false;
            }
            if (button == StartupSeparate) separate = true;
        }
        return false;
    }

    void StartupClick(object sender, RoutedEventArgs e) => startDecision?.TrySetResult((Button)sender);

    void MeasureFirstRow()
    {
        if (!Benchmark || measuring || Rows.Items.Count == 0 || WorkerId is not int worker) return;
        measuring = true;
        var handle = new WindowInteropHelper(this).Handle;
        WindowInstances.SetProp(handle, "Platzblick.Worker", worker);
        Rows.LayoutUpdated += Ready;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => Ready(null, EventArgs.Empty));

        void Ready(object? sender, EventArgs args)
        {
            if (closed || Rows.ItemContainerGenerator.ContainerFromIndex(0) is not ListBoxItem { IsVisible: true, ActualHeight: > 0 }) return;
            Rows.LayoutUpdated -= Ready;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                if (!closed) WindowInstances.SetProp(handle, "Platzblick.RowsReady", 1);
            });
        }
    }
}
