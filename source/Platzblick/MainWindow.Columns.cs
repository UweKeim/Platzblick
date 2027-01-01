using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Platzblick.Core;
using static Platzblick.TextExtension;

namespace Platzblick;

public partial class MainWindow
{
    ColumnSpec[] columns = ColumnSpec.Defaults;
    ColumnSpec[]? draft;
    ColumnSpec[]? resizing;
    int[] slotWidths = new int[4];
    IInputElement? columnFocus;

    double AvailableWidth => Math.Max(0, HeadingGrid.ActualWidth - SystemParameters.VerticalScrollBarWidth);

    void HeadingSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && ColumnsCard != null) ArrangeColumns();
    }

    void ArrangeColumns()
    {
        var current = resizing ?? draft ?? columns;
        var available = AvailableWidth;
        slotWidths = ColumnSpec.Fit(current, available);
        bool narrow = false;
        for (int i = 0; i < current.Length; i++)
        {
            var key = current[i].Key;
            bool show = slotWidths[i] > 0;
            narrow |= !show && current[i].Visible;
            Set($"Slot{i + 1}", new GridLength(slotWidths[i]));
            Set($"{key}Index", i + 1);
            if (key == Order.Share) Set("GraphShown", slotWidths[i] >= 124 ? Visibility.Visible : Visibility.Collapsed);
            Set($"{key}Shown", show ? Visibility.Visible : Visibility.Collapsed);
        }

        double name = available - slotWidths.Sum();
        Tag = name < 300 ? "Narrow" : "";
        ColumnLabel.Visibility = name >= 320 ? Visibility.Visible : Visibility.Collapsed;
        ColumnWarning.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        bool stackPage = available < 810;
        Set("PageLeadWidth", stackPage ? new GridLength(0) : GridLength.Auto);
        Set("PageTextSpan", stackPage ? 2 : 1);
        Set("PageRangeRow", stackPage ? 1 : 0);
        Set("MoveWidth", new GridLength(available < 465 ? 66 : 93));
        ColumnsCard.Padding = available < 465 ? new Thickness(10) : new Thickness(22);
        bool compact = Body.ActualHeight < 395;
        ColumnsIntro.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ChoiceHead.Margin = compact ? new Thickness(0) : new Thickness(0, 9, 0, 5);
        ColumnWarning.Margin = compact ? new Thickness(0) : new Thickness(0, 6, 0, 3);
        Set("ChoiceFont", available < 465 ? 14d : 15d);
        Set("ColumnSpacing", new Thickness(0, compact ? 1 : 6, 0, compact ? 1 : 6));
        ColumnActions.Margin = new Thickness(0, compact ? 5 : 14, 0, 0);
        ShowSort();

        void Set(string key, object value)
        {
            if (!Equals(Resources[key], value)) Resources[key] = value;
        }
    }

    void ShowSort()
    {
        var label = T(allocated && sort == Order.Size ? "Allocated" : sort.ToString()) + (descending ? "  ↓" : "  ↑");
        HiddenSort.Text = label;
        HiddenSort.ToolTip = T("SortedBy", label);
        AutomationProperties.SetName(HiddenSort, (string)HiddenSort.ToolTip);
        HiddenSort.Visibility = sort != Order.Name && Resources[sort + "Shown"] is Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;
    }

    void HeaderKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) HeaderContext(sender, e);
    }

    void HeaderContext(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenColumns(sender, e);
    }

    void OpenColumns(object sender, RoutedEventArgs e)
    {
        if (draft != null || resizing != null || !Browser.IsEnabled || !Browser.IsVisible ||
            RecyclePanel.IsVisible || moving || installing) return;
        columnFocus = Keyboard.FocusedElement;
        draft = [.. columns];
        // Disabling the WPF list paints the system's disabled background even in a dark theme.
        Browser.IsHitTestVisible = UpdateBar.IsEnabled = false;
        KeyboardNavigation.SetTabNavigation(Browser, KeyboardNavigationMode.None);
        ColumnsPanel.Visibility = Visibility.Visible;
        ColumnScroll.ScrollToHome();
        RefreshOptions(0);
    }

    sealed record Choice(ColumnSpec Spec, int Index, int Preferred)
    {
        public string Label => T(Spec.Key.ToString());
        public bool Visible => Spec.Visible;
        public bool CanMoveLeft => Index > 0;
        public bool CanMoveRight => Index < 3;
        public bool CanShrink => Visible && Preferred > Spec.Minimum;
        public bool CanGrow => Visible && Preferred < ColumnSpec.Maximum;
        public string WidthText => Spec.Width == 0 && Spec.Key == Order.Share ? "Auto" : Preferred.ToString(Display.Culture);
        public string Left => T("ColumnLeft", Label);
        public string Right => T("ColumnRight", Label);
        public string Shrink => T("ColumnShrink", Label);
        public string Grow => T("ColumnGrow", Label);
    }

    void RefreshOptions(int index, string control = "ShowField")
    {
        ColumnOptions.ItemsSource = draft!.Select((s, i) => new Choice(s, i, s.Preferred(AvailableWidth))).ToArray();
        ArrangeColumns();
        ColumnOptions.UpdateLayout();
        if (ColumnOptions.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter row) return;
        if (row.ContentTemplate.FindName(control, row) is Control { IsEnabled: true } button) button.Focus();
        else ((CheckBox)row.ContentTemplate.FindName("ShowField", row)).Focus();
    }

    void EditColumn(object sender, RoutedEventArgs e)
    {
        if (draft == null || sender is not Control { DataContext: Choice choice, IsEnabled: true } button) return;
        int i = choice.Index;
        var item = choice.Spec;
        switch (button.Name)
        {
            case "ShowField":
                draft[i] = item with { Visible = !item.Visible };
                break;
            case "MoveLeft":
            case "MoveRight":
                int to = i + (button.Name == "MoveLeft" ? -1 : 1);
                (draft[i], draft[to]) = (draft[to], draft[i]);
                i = to;
                break;
            default:
                int width = choice.Preferred + (button.Name == "Wider" ? 10 : -10);
                draft[i] = item with { Width = Math.Clamp(width, item.Minimum, ColumnSpec.Maximum) };
                break;
        }
        RefreshOptions(i, button.Name);
    }

    void DefaultColumns(object sender, RoutedEventArgs e)
    {
        draft = ColumnSpec.Defaults;
        RefreshOptions(0);
    }

    void CloseColumns(object sender, RoutedEventArgs e)
    {
        if (draft == null) return;
        var value = ColumnSpec.Encode(draft);
        draft = null;
        ColumnsPanel.Visibility = Visibility.Collapsed;
        Browser.IsHitTestVisible = UpdateBar.IsEnabled = true;
        KeyboardNavigation.SetTabNavigation(Browser, KeyboardNavigationMode.Continue);
        if (sender == ApplyColumns) Change(p => p with { Columns = value });
        else ArrangeColumns();
        if (columnFocus is not UIElement { IsVisible: true } control || !control.Focus()) ChooseColumns.Focus();
        columnFocus = null;
    }

    // Numeric columns are anchored at the right. Their left divider moves with the pointer.
    void GripStart(object sender, DragStartedEventArgs e)
    {
        if (draft == null && !installing) resizing = [.. columns];
    }

    void GripMove(object sender, DragDeltaEventArgs e)
    {
        if (resizing == null) return;
        int i = Grid.GetColumn((Thumb)sender) - 1;
        var item = resizing[i];
        int width = Math.Clamp(slotWidths[i] - (int)Math.Round(e.HorizontalChange), item.Minimum, ColumnSpec.Maximum);
        if (width == slotWidths[i]) return;
        resizing[i] = item with { Width = width };
        ArrangeColumns();
    }

    void GripEnd(object sender, DragCompletedEventArgs e)
    {
        if (resizing == null) return;
        var value = ColumnSpec.Encode(resizing);
        resizing = null;
        if (e.Canceled || value == preferences.Columns) ArrangeColumns();
        else Change(p => p with { Columns = value });
    }
}
