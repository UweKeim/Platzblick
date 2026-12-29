using System.Windows;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    Row? recycleRow;
    RecycleTarget? prepared;
    bool moving, closeAfterMove, permanent, showError;

    bool Selected(Row row) => Rows.SelectedItem is Row { Page: null } current &&
        current.FullPath == row.FullPath && current.IsFolder == row.IsFolder;

    void CheckSelection()
    {
        if (recycleRow != null && !Selected(recycleRow) && !showError) DismissRecycle();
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
        showError = false;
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

    bool CanRemove(Row row, bool permanently)
    {
        if (stopped || Current?.Watching != true) { Notify(T("RefreshFirst")); return false; }
        if (!permanently) return true;
        if (Current.Scanning) { Notify(T("WaitUntilScanned")); return false; }
        if (row.Skipped > 0) { Notify(T("IncompleteFolder")); return false; }
        return true;
    }

    internal async void BeginRecycle(Row row, bool permanently = false)
    {
        if (row.Page != null || moving || row.FullPath == "" || !Browser.IsVisible || !Selected(row)) return;
        if (launching || installing || !CanRemove(row, permanently) || Current == null) return;
        permanent = permanently;
        DismissRecycle();
        // Jede Vorschau braucht eine eigene Identität, auch beim erneuten Auswählen derselben Zeile.
        var request = recycleRow = row with { };
        RecycleCaption.Text = T("Checking");
        ActionHint.Text = T(permanent ? "NoUndo" : "RecycleHint");
        ActionHint.Visibility = Visibility.Visible;
        ActionIcon.Text = permanent ? "\uE7BA" : "\uE74D";
        ActionIcon.SetResourceReference(ForegroundProperty, permanent ? "Hot" : "Focus");
        ConfirmRecycle.Content = T(permanent ? "Permanent" : "Recycle");
        ConfirmRecycle.SetResourceReference(BackgroundProperty, permanent ? "Danger" : "Primary");
        ConfirmRecycle.Visibility = Visibility.Visible;
        RecyclePath.Text = row.FullPath;
        RecyclePanel.Visibility = Visibility.Visible;
        RenderUpdate();
        RecycleInfo.ScrollToHome();
        Fit();
        CancelRecycle.Focus();
        try
        {
            var result = await RecycleTarget.PrepareAsync(Current.Root.Name, row.FullPath, row.IsFolder);
            if (closed || !ReferenceEquals(recycleRow, request)) return;
            if (!Selected(row)) { DismissRecycle(); return; }
            prepared = result;
            var prompt = permanent ? (row.IsFolder ? "PermanentFolder" : "PermanentFile") :
                (row.IsFolder ? "RecycleFolder" : "RecycleFile");
            RecycleCaption.Text = T(prompt, row.Name);
            ConfirmRecycle.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (ReferenceEquals(recycleRow, request)) ShowRecycleError(ex);
        }
    }

    void ShowRecycleError(Exception ex)
    {
        showError = true;
        prepared = null;
        ConfirmRecycle.IsEnabled = false;
        RecycleCaption.Text = Display.Error(ex);
        ActionHint.Visibility = ConfirmRecycle.Visibility = Visibility.Collapsed;
        RecycleInfo.ScrollToHome();
        CancelRecycle.Focus();
    }

    async void ConfirmRecycleClick(object sender, RoutedEventArgs e)
    {
        if (moving || prepared == null || recycleRow == null || closed) return;
        if (!Selected(recycleRow) || !CanRemove((Row)Rows.SelectedItem, permanent))
        {
            DismissRecycle();
            return;
        }
        var session = scan;
        moving = true;
        ConfirmRecycle.IsEnabled = CancelRecycle.IsEnabled = false;
        RecycleCaption.Text = T(permanent ? "Deleting" : "Moving");
        ActionHint.Visibility = Visibility.Collapsed;
        Exception? error = null;
        try { await (permanent ? prepared.DeletePermanentlyAsync() : prepared.MoveAsync()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { error = ex; }
        finally
        {
            moving = false;
            CancelRecycle.IsEnabled = true;
        }
        if (closed) return;
        if (session != scan || error == null)
        {
            DismissRecycle();
            Notify(T(error == null ? (permanent ? "Deleted" : "Moved") : (permanent ? "PermanentFailure" : "RecycleFail")));
            if (session == scan && Browser.IsVisible) Rows.Focus();
        }
        else ShowRecycleError(error);
        if (closeAfterMove && error == null) Close();
        closeAfterMove = false;
    }
}
