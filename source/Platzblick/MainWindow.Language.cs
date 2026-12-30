using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    long matches;
    CultureInfo? activeCulture;
    ResourceDictionary? translations;

    void AddLanguageOptions()
    {
        foreach (var language in LanguageCatalog.Current.Options)
        {
            var button = new Button
            {
                Content = language.Name,
                Tag = language.Profile.ToString(),
                Margin = SystemLanguage.Margin,
                FlowDirection = language.Direction
            };
            button.SetResourceReference(BorderBrushProperty, "Line");
            button.Click += LanguageClick;
            LanguageOptions.Children.Add(button);
        }
    }

    void ApplyLanguage(UiLanguage language)
    {
        var selected = LanguageCatalog.Current.Resolve(language, CultureInfo.CurrentUICulture);
        var culture = selected.Culture;
        if (activeCulture == culture) return;
        activeCulture = culture;
        Display.SetLanguage(selected);
        FlowDirection = selected.Direction;
        // Erst die komplette Übersetzung austauschen. Sonst prüft WPF für jeden
        // einzelnen Text die dynamischen Verweise im gesamten Fenster erneut.
        var next = new ResourceDictionary();
        LoadTexts(next);
        var merged = Resources.MergedDictionaries;
        if (translations == null) merged.Add(next);
        else merged[merged.IndexOf(translations)] = next;
        translations = next;
        Language = XmlLanguage.GetLanguage(culture.Name);
        Project.ToolTip = ProjectUrl;
        History.ToolTip = NotesUrl;
        foreach (var button in new[] { Largest, Types, Map, Compare })
            button.ToolTip = $"{T(button.Name)}\n{T(button.Name + "Hint")}";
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
        RenderFeedbackStatus();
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
                matches switch { 0 => T("ZeroMatch"), 1 => T("OneMatch"), _ => T("Matches", matches) };
        else Count.Text = Display.Files(root.FileCount);
        EmptyMessage.Text = count > 0 ? "" : stopped ? T("Incomplete") :
            snapshot.Scanning ? T("Loading") : snapshot.Error != null ? T("Failed") :
            fileFilter is { Extension: "", MinimumBytes: 0, ExactExtension: null } && Search.Text.Trim() == "" ? T("NoFiles") :
            searching ? T("NoMatches") : root.Skipped > 0 ? T("NoItems") : T("Empty");
        EmptyMessage.ToolTip = snapshot.Error == null ? null : T(snapshot.Error);
    }
}
