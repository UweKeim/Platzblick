using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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
                HorizontalContentAlignment = HorizontalAlignment.Left,
                FlowDirection = language.Direction
            };
            button.Click += LanguageClick;
            LanguageOptions.Children.Add(button);
        }
        ShowChoice(preferences.Language.ToString(), LanguageOptions.Children.OfType<Button>());
    }

    void ApplyLanguage(UiLanguage choice)
    {
        var selected = LanguageCatalog.Current.Resolve(choice, CultureInfo.CurrentUICulture);
        ApplyTranslation(selected);
        ShowChoice(choice.ToString(), LanguageOptions.Children.OfType<Button>());
        LanguageLabel.FlowDirection = selected.Direction;
        LanguageLabel.Text = choice == UiLanguage.Auto ? $"{T("Auto")} · {selected.Name}" : selected.Name;
        AutomationProperties.SetName(ChooseLanguage, $"{T("Language")} · {LanguageLabel.Text}");
    }

    void ToggleLanguages(object sender, RoutedEventArgs e)
    {
        if (LanguageList.IsVisible) CloseLanguages();
        else
        {
            LanguageList.Visibility = Visibility.Visible;
            LanguageArrow.Text = "\uE70D";
            LanguageFilter.Focus();
            // Auch im kleinsten Fenster soll unter dem Suchfeld Platz für Treffer bleiben.
            Dispatcher.InvokeAsync(() =>
            {
                if (LanguageFilter.IsKeyboardFocused)
                    LanguagePicker.BringIntoView(new Rect(0, 0, LanguagePicker.ActualWidth,
                        Math.Min(LanguagePicker.ActualHeight, PageScroll.ViewportHeight)));
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    void CloseLanguages()
    {
        if (LanguagePicker.IsKeyboardFocusWithin) ChooseLanguage.Focus();
        LanguageList.Visibility = Visibility.Collapsed;
        LanguageArrow.Text = "\uE76C";
        LanguageFilter.Clear();
    }

    void LanguageFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!LanguagePicker.IsKeyboardFocusWithin && LanguageList.Visibility == Visibility.Visible) CloseLanguages();
    }

    void FilterLanguages(object sender, TextChangedEventArgs e)
    {
        // Auch „ıtaliano“ von einer türkischen Tastatur findet „Italiano“.
        string query = LanguageFilter.Text.Trim().Replace('ı', 'i');
        LanguageHint.Visibility = LanguageFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var code = LanguageCatalog.Current.Options.FirstOrDefault(o =>
            o.Code.Equals(query, StringComparison.OrdinalIgnoreCase))?.Profile.ToString();
        bool any = false;
        foreach (Button button in LanguageOptions.Children)
        {
            bool match = CultureInfo.InvariantCulture.CompareInfo.IndexOf((string)button.Content, query,
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0 ||
                code == (string)button.Tag;
            button.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            any |= match;
        }
        NoLanguage.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    void LanguageKeys(object sender, KeyEventArgs e)
    {
        if (!LanguageList.IsVisible)
        {
            if (e.Key == Key.Down) ToggleLanguages(sender, e);
            else return;
        }
        else if (e.Key == Key.Enter && LanguageFilter.IsKeyboardFocused)
        {
            if (LanguageFilter.Text.Trim().Length > 0 &&
                LanguageOptions.Children.OfType<Button>().FirstOrDefault(b => b.IsVisible) is { } first)
                LanguageClick(first, e);
        }
        else if (e.Key is Key.Up or Key.Down && e.OriginalSource is UIElement source)
        {
            var items = LanguageOptions.Children.OfType<Button>().Where(b => b.IsVisible).ToArray();
            int index = Array.FindIndex(items, b => b == source) + (e.Key == Key.Down ? 1 : -1);
            if (index < 0) LanguageFilter.Focus();
            else if (index < items.Length) items[index].Focus();
        }
        else return;
        e.Handled = true;
    }

    void ApplyTranslation(AppLanguage selected)
    {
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
        else if (showingHistory)
        {
            RenderHistory();
            HistoryList.Items.Refresh();
            HistoryEntries.Items.Refresh();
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
        Bytes.Text = allocated && root.Skipped > 0 && root.FileCount == 0 ? "—" : Display.Size(root.Bytes);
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
            snapshot.Scanning ? T("Loading") : snapshot.Error == "OverviewRulesChanged" ? T(snapshot.Error) :
            snapshot.Error != null ? T("Failed") :
            fileFilter is { Extension: "", MinimumBytes: 0, ExactExtension: null } && Search.Text.Trim() == "" ? T("NoFiles") :
            searching ? T("NoMatches") : folderOverview && root.FileCount > 0 ? T("OverviewNoFolders") :
            root.Skipped > 0 ? T("NoItems") : T("Empty");
        EmptyMessage.ToolTip = snapshot.Error == null ? null : T(snapshot.Error);
    }
}
