using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    long matches;
    CultureInfo? activeCulture;
    ResourceDictionary? translations;

    void ApplyLanguage(UiLanguage language)
    {
        var culture = Display.Resolve(language, CultureInfo.CurrentUICulture);
        if (activeCulture == culture) return;
        activeCulture = culture;
        Display.SetCulture(culture);
        // Erst die komplette Übersetzung austauschen. Sonst prüft WPF für jeden
        // einzelnen Text die dynamischen Verweise im gesamten Fenster erneut.
        var next = new ResourceDictionary();
        LoadTexts(next);
        var merged = Resources.MergedDictionaries;
        if (translations == null) merged.Add(next);
        else merged[merged.IndexOf(translations)] = next;
        translations = next;
        Language = XmlLanguage.GetLanguage(culture.Name);
        if (Details.Visibility == Visibility.Visible)
        {
            if (WhatsNew.Visibility == Visibility.Visible) LoadNotes();
            else if (Feedback.Visibility == Visibility.Visible)
            {
                PageTitle.Text = T("Feedback");
                PrepareFeedback();
            }
            else PageTitle.Text = T(Settings.Visibility == Visibility.Visible ? "Settings" :
                About.Visibility == Visibility.Visible ? "About" : "Welcome");
        }
        RenderUpdate();
        UpdateFileHeading();
        SetRunning(!stopped && Current?.Scanning != false);
        UpdateColumns();
        RefreshBookmarkButton();
        if (mapScope != null) RenderMap(mapData, true);
        else if (bookmarking)
        {
            RenderBookmarks(bookmarkReport);
            BookmarkRows.Items.Refresh();
        }
        else if (inspecting)
        {
            RenderSkipped(skippedReport);
            SkipRows.Items.Refresh();
        }
        else if (TypeOverview)
        {
            RenderTypes(typePage);
            TypeRows.Items.Refresh();
        }
        else if (comparison != null)
        {
            RenderComparison(comparePage);
            CompareRows.Items.Refresh();
        }
        else if (Current != null) UpdateSummary(Current, Rows.Items.Count);
        else EmptyMessage.Text = T(stopped ? "Incomplete" : "Loading");
        if (Free.Text != "")
        {
            Free.Text = "";
            nextDriveCheck = 0;
        }
        noticeUntil = 0;
        UpdateStatus();
    }

    void UpdateSummary(Snapshot snapshot, int count)
    {
        if (scan == null && snapshot.Error != null)
        {
            Bytes.Text = "—";
            Count.Text = Skipped.Text = "";
            EmptyMessage.ToolTip = EmptyMessage.Text = T(snapshot.Error);
            return;
        }
        var root = snapshot.Root;
        Bytes.Text = Display.Size(root.Bytes);
        Skipped.Text = root.Skipped > 0 ? T("Ignored", root.Skipped) : "";
        if (filterError != null)
        {
            Count.Text = "";
            EmptyMessage.Text = T(filterError);
            return;
        }
        bool searching = fileFilter != null || Search.Text.Trim() != "";
        if (searching)
            Count.Text = count < matches ? T("Limited", count, matches) :
                matches == 1 ? T("OneMatch") : T("Matches", matches);
        else Count.Text = root.FileCount == 1 ? T("OneFile") : T("FileCount", root.FileCount);
        EmptyMessage.Text = count > 0 ? "" : stopped ? T("Incomplete") :
            snapshot.Scanning ? T("Loading") : snapshot.Error != null ? T("Failed") :
            fileFilter is { Extension: "", MinimumBytes: 0, ExactExtension: null } && Search.Text.Trim() == "" ? T("NoFiles") :
            searching ? T("NoMatches") : root.Skipped > 0 ? T("NoItems") : T("Empty");
        EmptyMessage.ToolTip = snapshot.Error == null ? null : T(snapshot.Error);
    }
}
