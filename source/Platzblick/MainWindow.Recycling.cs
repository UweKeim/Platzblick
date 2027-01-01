using System.Windows;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    Row? recycleRow;
    RecycleTarget? prepared;
    CancellationTokenSource? checkingTarget;
    bool moving, closeAfterMove, permanent;

    bool Selected(Row row) => Rows.SelectedItem is Row { Page: null, IsGroup: false } current &&
        current.FullPath == row.FullPath && current.IsFolder == row.IsFolder;

    void CheckSelection()
    {
        if (recycleRow != null && !moving)
        {
            if (!Selected(recycleRow)) DismissRecycle();
            else CheckRemoval();
        }
        if (Rows.ContextMenu is { Tag: Row target } menu && !Selected(target))
        {
            menu.IsOpen = false;
            menu.Tag = null;
            menu.Items.Clear();
        }
    }

    void CancelRecycleClick(object sender, RoutedEventArgs e)
    {
        DismissRecycle();
        Rows.Focus();
    }

    void DismissRecycle()
    {
        if (moving) return;
        checkingTarget?.Cancel();
        recycleRow = null;
        prepared = null;
        ConfirmRecycle.IsEnabled = false;
        if (RecyclePanel.Visibility == Visibility.Visible)
        {
            RecyclePanel.Visibility = Visibility.Collapsed;
            RenderUpdate();
            Fit();
        }
    }

    bool CheckRemoval()
    {
        if (preferences.ReadOnly)
        {
            DismissRecycle();
            Notify(T("ReadModeBlocked"));
            return false;
        }
        if (stopped || Current?.Watching != true) ShowRecycleError(T("RefreshFirst"));
        else if (permanent && Rows.SelectedItem is Row { Skipped: > 0 }) ShowRecycleError(T("IncompleteFolder"));
        return recycleRow != null;
    }

    string? RemovalProtection(Row row) => row.IsFolder && HasExclusions ? T("ExclusionSafety") : Display.Protection(row);

    internal async void BeginRecycle(Row row, bool permanently = false)
    {
        if (row.Page != null || moving || row.FullPath == "" || !Browser.IsVisible || !Selected(row)) return;
        if (launching || installing) return;
        if (RemovalProtection(row) is string reason)
        {
            Notify(reason, warning: true);
            return;
        }
        if (FolderSnapshot || allocated || preferences.ReadOnly)
        {
            Notify(T(FolderSnapshot ? "OverviewReadOnly" : allocated ? "AllocationSnapshot" : "ReadModeBlocked"));
            return;
        }
        row = (Row)Rows.SelectedItem;
        permanent = permanently;
        DismissRecycle();
        recycleRow = row;
        RecycleCaption.Text = T(permanent && row.IsFolder ? "CheckingFolder" : "Checking");
        CancelRecycle.Content = T("Cancel");
        ActionHint.Text = T(permanent ? "NoUndo" : "RecycleHint");
        ActionHint.Visibility = Visibility.Visible;
        ActionIcon.Text = permanent ? "\uE7BA" : "\uE74D";
        ActionIcon.SetResourceReference(ForegroundProperty, permanent ? "Hot" : "Focus");
        ConfirmRecycle.Content = T(permanent ? "Permanent" : "Recycle");
        ConfirmRecycle.SetResourceReference(BackgroundProperty, permanent ? "Danger" : "Primary");
        ConfirmRecycle.Visibility = Visibility.Visible;
        RecyclePath.Text = Display.FileLabel(row.FullPath, out bool hasHidden);
        HiddenPathHint.Text = hasHidden ? T("HiddenPath") : "";
        HiddenPathHint.Visibility = hasHidden ? Visibility.Visible : Visibility.Collapsed;
        RecyclePanel.Visibility = Visibility.Visible;
        RenderUpdate();
        RecycleInfo.ScrollToHome();
        Fit();
        CancelRecycle.Focus();
        if (!CheckRemoval()) return;
        using var check = checkingTarget = new CancellationTokenSource();
        try
        {
            var result = permanent
                ? await RecycleTarget.PreparePermanentAsync(Current!.Root.Name, row.FullPath, row.IsFolder, check.Token)
                : await RecycleTarget.PrepareAsync(Current!.Root.Name, row.FullPath, row.IsFolder);
            if (closed || check.IsCancellationRequested) return;
            if (!Selected(row)) { DismissRecycle(); return; }
            if (!CheckRemoval()) return;
            prepared = result;
            if (permanent && row.IsFolder)
            {
                string count = Display.Files(result.FileCount);
                var size = result.Bytes < 1024 ? Display.Size(result.Bytes) : T("CheckedSize", Display.Size(result.Bytes), result.Bytes);
                ActionHint.Text = $"{count} · {size}\n{T("NoUndo")}";
            }
            var prompt = permanent ? (row.IsFolder ? "PermanentFolder" : "PermanentFile") :
                (row.IsFolder ? "RecycleFolder" : "RecycleFile");
            RecycleCaption.Text = T(prompt, Display.FileLabel(row.Name));
            ConfirmRecycle.IsEnabled = true;
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (closed || check.IsCancellationRequested) return;
            RecordError(permanent ? ErrorArea.Delete : ErrorArea.Recycle, ex);
            ShowRecycleError(Display.Error(ex));
        }
        finally
        {
            if (checkingTarget == check) checkingTarget = null;
        }
    }

    void ShowRecycleError(string message)
    {
        checkingTarget?.Cancel();
        recycleRow = null;
        prepared = null;
        ConfirmRecycle.IsEnabled = false;
        RecycleCaption.Text = message;
        ActionHint.Text = T("RetryRemoval");
        ActionHint.Visibility = Visibility.Visible;
        ConfirmRecycle.Visibility = Visibility.Collapsed;
        CancelRecycle.Content = T("CloseRemoval");
        RecycleInfo.ScrollToHome();
        CancelRecycle.Focus();
    }

    async void ConfirmRecycleClick(object sender, RoutedEventArgs e)
    {
        if (moving || prepared == null || recycleRow == null || closed) return;
        if (!Selected(recycleRow))
        {
            DismissRecycle();
            return;
        }
        if (!CheckRemoval()) return;
        var session = scan;
        moving = true;
        ReadMode.IsEnabled = false;
        ConfirmRecycle.IsEnabled = CancelRecycle.IsEnabled = false;
        RecycleCaption.Text = T(permanent ? "Deleting" : "Moving");
        ActionHint.Visibility = Visibility.Collapsed;
        Exception? error = null;
        try { await (permanent ? prepared.DeletePermanentlyAsync() : prepared.MoveAsync()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { error = ex; }
        finally
        {
            moving = false;
            ReadMode.IsEnabled = true;
            CancelRecycle.IsEnabled = true;
        }
        if (closed) return;
        if (error != null) RecordError(permanent ? ErrorArea.Delete : ErrorArea.Recycle, error);
        if (session != scan || error == null)
        {
            DismissRecycle();
            Notify(T(error == null ? (permanent ? "Deleted" : "Moved") : (permanent ? "PermanentFailure" : "RecycleFail")));
            if (session == scan && Browser.IsVisible) Rows.Focus();
        }
        else ShowRecycleError(Display.Error(error));
        if (closeAfterMove && error == null) Close();
        closeAfterMove = false;
    }
}
