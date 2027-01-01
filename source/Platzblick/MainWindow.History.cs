using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    string HistoryDirectory => settingsFile + ".scans";
    bool showingHistory;
    string historyScope = "";
    HistoryItem[] historyItems = [];
    HistoryItem? historyRemoval;
    SavedLevel? historyLevel;
    long historyStorage;
    CancellationTokenSource? historyWork;
    string? historyMessage;

    void HistoryScopeClick(object sender, RoutedEventArgs e) => ShowHistory(comparison?.Scope);

    internal void ShowHistory(string? scope = null)
    {
        if (showingHistory || !Browser.IsVisible && comparison is not { SavedId: null } ||
            moving || installing || launching || draft != null || resizing != null || RecyclePanel.IsVisible) return;
        previousList ??= new(Search.Text, Rows.SelectedItem as Row, scroll?.VerticalOffset ?? 0);
        showingHistory = true;
        historyScope = scope ?? Current?.Root.Name ?? target;
        ResetComparison();
        Browser.Visibility = Visibility.Hidden;
        selection = null;
        ClearResults();
        ShowHistoryList();
        RequestView();
        ReloadHistory();
    }

    void ShowHistoryList()
    {
        historyLevel = null;
        HistoryEntries.ItemsSource = null;
        Comparison.Visibility = ScanHistoryPane.Visibility = Visibility.Visible;
        CompareTable.Visibility = Visibility.Collapsed;
        RenderHistory();
        HistoryBack.Focus();
    }

    void ClearHistory()
    {
        if (!showingHistory) return;
        showingHistory = false;
        historyWork?.Cancel();
        historyWork = null;
        historyLevel = null;
        historyItems = [];
        historyRemoval = null;
        historyMessage = null;
        HistoryList.ItemsSource = HistoryEntries.ItemsSource = null;
        ScanHistoryPane.Visibility = Visibility.Collapsed;
    }

    void HistoryBackClick(object sender, RoutedEventArgs e)
    {
        if (historyRemoval != null)
        {
            HistoryKeepClick(sender, e);
            return;
        }
        if (historyLevel != null)
        {
            ShowHistoryList();
            ReloadHistory();
            return;
        }
        ClearComparison();
        Hamburger.Focus();
        RequestView();
    }

    void HistorySelectionChanged(object sender, SelectionChangedEventArgs e) => RenderHistory();

    bool CanCompareHistory(HistoryItem item) => item.Issue == HistoryIssue.None &&
        item.Info?.Target == Current?.Root.Name && LiveReady;

    void HistoryCompareClick(object sender, RoutedEventArgs e)
    {
        if (!ScanHistoryPane.IsVisible || historyWork != null || HistoryList.SelectedItem is not HistoryItem item ||
            !CanCompareHistory(item)) return;
        OpenComparison(new(++nextComparison, item.Info!.Scope, SavedId: item.Id));
    }

    void HistoryCancelClick(object sender, RoutedEventArgs e) => historyWork?.Cancel();

    async void ReloadHistory() => await RunHistory(async (store, token) =>
    {
        var id = (HistoryList.SelectedItem as HistoryItem)?.Id;
        await ReadHistoryList(store, id, token);
        return historyItems.Length == 0 ? "HistoryEmpty" : null;
    });

    async void HistorySaveClick(object sender, RoutedEventArgs e)
    {
        if (!ScanHistoryPane.IsVisible || !LiveReady || scan is not { } session) return;
        await RunHistory(async (store, token) =>
        {
            var result = await session.SaveHistoryAsync(HistoryDirectory, historyScope, token);
            if (result.Status == HistorySaveStatus.Saved && historyWork?.Token == token)
                await ReadHistoryList(store, result.Id, token, committed: true);
            return "History" + result.Status;
        });
    }

    internal Func<string?>? ChooseCsvPath { get; set; }

    void HistoryCsvClick(object sender, RoutedEventArgs e)
    {
        if (!HistoryCsv.IsEnabled || !ScanHistoryPane.IsVisible) return;
        var menu = Menu(HistoryCsv);
        menu.Resources[MenuItem.SeparatorStyleKey] = FindResource("MenuSeparator");
        foreach (bool relative in new[] { true, false })
        {
            if (!relative) menu.Items.Add(new Separator());
            foreach (int depth in new[] { 1, 3, int.MaxValue })
            {
                var label = T(relative ? "CsvRelative" : "CsvFull") + " · " +
                    T(depth == 1 ? "CsvOne" : depth == 3 ? "CsvThree" : "CsvAll");
                AddItem(menu, label, () => ExportCsv(new(depth, relative)));
            }
        }
        menu.IsOpen = true;
    }

    async void ExportCsv(FolderCsv csv)
    {
        if (!HistoryCsv.IsEnabled || !ScanHistoryPane.IsVisible || scan is not { } session) return;
        string scope = historyScope;
        string? SelectFile()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "Platzblick-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture),
                Filter = "CSV (*.csv)|*.csv", DefaultExt = ".csv", OverwritePrompt = false,
                Title = T("ExportHint")
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        string? file;
        try { file = (ChooseCsvPath ?? SelectFile)(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception)
        {
            historyMessage = "CsvFailed";
            RenderHistory();
            return;
        }
        if (file == null || closed || scan != session || historyScope != scope || !ScanHistoryPane.IsVisible) return;
        await RunHistory(async (_, token) =>
        {
            var result = await session.SaveHistoryAsync(file, scope, token, csv);
            return result.Status switch
            {
                HistorySaveStatus.Saved => "CsvSaved",
                HistorySaveStatus.Failed => "CsvFailed",
                _ => "History" + result.Status
            };
        });
    }

    async void HistoryOpenClick(object sender, RoutedEventArgs e)
    {
        if (!ScanHistoryPane.IsVisible || HistoryList.SelectedItem is not HistoryItem { Issue: HistoryIssue.None } item) return;
        await RunHistory(async (store, token) =>
        {
            var (issue, level, rows) = await Task.Run(() =>
            {
                var (issue, level) = store.Open(item.Id, token);
                var rows = level?.Sizes.OrderByDescending(row => row.Value)
                    .ThenBy(row => row.Key, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.Key, StringComparer.Ordinal).ToArray();
                token.ThrowIfCancellationRequested();
                return (issue, level, rows);
            }, token);
            if (historyWork?.Token != token || closed) return null;
            if (level == null) return issue == HistoryIssue.Incompatible ? "HistoryIncompatible" : "HistoryInvalid";
            historyLevel = level;
            historyStorage = item.StorageBytes;
            HistoryEntries.ItemsSource = rows;
            HistoryBack.Focus();
            return null;
        });
    }

    void HistoryRemoveClick(object sender, RoutedEventArgs e)
    {
        if (!ScanHistoryPane.IsVisible || HistoryList.SelectedItem is not HistoryItem item) return;
        historyRemoval = item;
        RenderHistory();
        HistoryKeep.Focus();
    }

    void HistoryKeepClick(object sender, RoutedEventArgs e)
    {
        historyRemoval = null;
        RenderHistory();
        HistoryRemove.Focus();
    }

    async void HistoryConfirmClick(object sender, RoutedEventArgs e)
    {
        if (!ScanHistoryPane.IsVisible || historyRemoval is not { } item) return;
        historyRemoval = null;
        await RunHistory(async (store, token) =>
        {
            await Task.Run(() => store.Remove(item.Id), token);
            await ReadHistoryList(store, null, token, committed: true);
            return "HistoryRemoved";
        });
    }

    async Task ReadHistoryList(ScanHistory store, Guid? id, CancellationToken token, bool committed = false)
    {
        var items = await Task.Run(() => store.List(committed ? CancellationToken.None : token));
        if (historyWork?.Token != token || closed) return;
        HistoryList.ItemsSource = historyItems = items;
        HistoryList.SelectedItem = items.FirstOrDefault(item => item.Id == id);
    }

    async Task RunHistory(Func<ScanHistory, CancellationToken, Task<string?>> action)
    {
        if (historyWork != null) return;
        using var work = historyWork = new();
        historyMessage = "Busy";
        RenderHistory();
        string? message = null;
        try { message = await action(new(HistoryDirectory), work.Token); }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { message = "HistoryCanceled"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            message = "HistoryFailed";
        }
        finally
        {
            if (historyWork == work && !closed)
            {
                historyWork = null;
                historyMessage = message;
                RenderHistory();
                if (!ScanHistoryPane.IsKeyboardFocusWithin && ScanHistoryPane.IsVisible) HistoryBack.Focus();
            }
        }
    }

    void RenderHistory()
    {
        if (!showingHistory || comparison != null) return;
        var level = historyLevel;
        bool listing = level == null;
        var visible = listing ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.Visibility = HistoryCsv.Visibility = HistorySave.Visibility = HistoryOpen.Visibility = HistoryCompare.Visibility = HistoryRemove.Visibility = visible;
        HistoryEntries.Visibility = listing ? Visibility.Collapsed : Visibility.Visible;
        HistoryCancel.Visibility = historyWork == null ? Visibility.Collapsed : Visibility.Visible;
        HistoryConfirmation.Visibility = historyRemoval == null ? Visibility.Collapsed : Visibility.Visible;
        HistoryList.IsEnabled = historyRemoval == null;
        var pick = HistoryList.SelectedItem as HistoryItem;
        bool enabled = listing && historyWork == null && historyRemoval == null;
        HistoryCsv.IsEnabled = HistorySave.IsEnabled = enabled && LiveReady;
        HistoryOpen.IsEnabled = enabled && pick?.Issue == HistoryIssue.None;
        HistoryCompare.IsEnabled = enabled && pick != null && CanCompareHistory(pick);
        HistoryRemove.IsEnabled = enabled && pick != null;
        HistoryTitle.Text = listing ? T("SavedScans") : T("HistoryAt", level!.Info.Captured.LocalDateTime);
        HistoryPath.Text = Display.FileLabel(level?.Info.Scope ?? historyScope);
        HistorySummary.Text = listing ? T("HistoryStorage", Display.Size(historyItems.Sum(item => item.StorageBytes))) :
            T("HistorySize", HistoryText.Size(level!.Info.Total), Display.Size(historyStorage)) + "\n" + T("HistoryRules");
        if (level != null && level.Info.Target != level.Info.Scope)
            HistorySummary.Text += "\n" + T("HistoryScanTarget", Display.FileLabel(level.Info.Target));
        string? reason = level is { Info.Total: null } ? "CompareIncomplete" : pick?.Issue switch
        {
            HistoryIssue.Invalid when listing => "HistoryInvalid",
            HistoryIssue.Incompatible when listing => "HistoryIncompatible",
            HistoryIssue.None when listing && pick.Info?.Target != Current?.Root.Name => "HistoryTarget",
            HistoryIssue.None when listing && !LiveReady => "HistoryUnavailable",
            _ => null
        };
        ShowHistoryMessage(HistoryReason, reason);
        ShowHistoryMessage(HistoryNotice, historyMessage ?? (level is { Sizes.Count: 0 } ? "Empty" : null));
    }

    static void ShowHistoryMessage(TextBlock block, string? message)
    {
        block.Text = message == null ? "" : T(message);
        block.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }
}

public sealed class HistoryText : IValueConverter
{
    internal static string Size(long? bytes) => bytes is long value ? Display.Size(value) : "—";

    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is HistoryItem item)
        {
            string title = item.Info is { } info ? info.Captured.LocalDateTime.ToString("G", Display.Culture) : T("HistoryInvalid");
            string path = item.Info is { } header ? Display.FileLabel(header.Scope) : item.Id.ToString("N");
            string bytes = Size(item.StorageBytes);
            return parameter switch
            {
                "title" => title,
                "path" => path,
                "storage" => bytes,
                _ => title + "\n" + path + "\n" + T("HistoryStorage", bytes)
            };
        }
        if (value is not KeyValuePair<string, long?> row) return DependencyProperty.UnsetValue;
        string name = row.Key.Length == 0 ? T("CompareFiles") : Display.FileLabel(row.Key);
        return parameter switch { "name" => name, "size" => Size(row.Value), _ => name + " · " + Size(row.Value) };
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
