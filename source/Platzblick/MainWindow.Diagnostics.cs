using System.Windows;
using static Platzblick.TextExtension;

namespace Platzblick;

internal enum ErrorArea { Start, Scan, Update, Delete, Recycle, Image, Feedback }

public partial class MainWindow
{
    bool diagnosticsEnabled;
    readonly Queue<(TimeOnly Time, ErrorArea Area, int? Code)> errors = new();

    void LoadDiagnostics(bool enabled)
    {
        diagnosticsEnabled = enabled;
        Diagnostics.IsChecked = enabled;
        Diagnostics.IsEnabled = true;
        if (!enabled)
        {
            errors.Clear();
            ResetLogPreview();
            ShowLog.Visibility = Visibility.Collapsed;
        }
    }

    async void DiagnosticsClick(object sender, RoutedEventArgs e)
    {
        bool enabled = Diagnostics.IsChecked == true;
        if (!enabled) LoadDiagnostics(false);
        Diagnostics.IsEnabled = false;
        bool saved = await EditUpdates(s => s with { Diagnostics = enabled });
        if (!closed) LoadDiagnostics(enabled && saved);
    }

    internal void RecordError(ErrorArea area, Exception? ex = null)
    {
        if (closed || !diagnosticsEnabled) return;
        // Keine Exception aufbewahren. Auch deren Meldung kann lokale Pfade enthalten.
        if (errors.Count == 8) errors.Dequeue();
        errors.Enqueue((TimeOnly.FromDateTime(DateTime.Now), area, ex?.HResult));
        ShowLog.Visibility = Visibility.Visible;
    }

    void ResetLogPreview()
    {
        AttachLog.IsChecked = false;
        LogPreview.Text = "";
        LogArrow.Text = "›";
        LogOptions.Visibility = Visibility.Collapsed;
    }

    void ShowLogClick(object sender, RoutedEventArgs e)
    {
        if (LogOptions.IsVisible || errors.Count == 0)
        {
            ResetLogPreview();
            return;
        }
        // Bis zur nächsten Vorschau bleibt der ausgewählte Ausschnitt auch bei neuen Fehlern gleich.
        LogPreview.Text = string.Join("\n", errors.Select(entry =>
            $"{entry.Time:HH:mm:ss} · {T("Log" + entry.Area)}" +
            (entry.Code is int code ? $" · 0x{code:X8}" : "")));
        LogArrow.Text = "⌄";
        LogOptions.Visibility = Visibility.Visible;
        LogOptions.BringIntoView();
    }
}
