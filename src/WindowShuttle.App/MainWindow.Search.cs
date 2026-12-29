using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace WindowShuttle.App;

public partial class MainWindow
{
    private void OnMapSearchKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+F 和 Esc 也可能被录制框用来绑定或取消。
        if (e.Key == Key.Escape && SettingsToggle.IsChecked == true &&
            (SettingsBody.IsKeyboardFocusWithin || SettingsToggle.IsKeyboardFocusWithin)) return;
        if (_recordingSlot is not null ||
            Keyboard.FocusedElement is ActionSlot slot && !_hotkeyRecordingSuppressed.Contains(slot)) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            WindowsExpanded = true;
            WindowSearch.Focus();
            WindowSearch.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && WindowsExpanded)
        {
            if (WindowSearch.Text.Length > 0)
            {
                WindowSearch.Clear();
                WindowSearch.Focus();
            }
            else WindowsExpanded = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && WindowSearch.IsKeyboardFocused)
        {
            ApplyWindowFilter()?.Focus();
            e.Handled = true;
        }
    }

    private void OnWindowSearchChanged(object sender, TextChangedEventArgs e) => ApplyWindowFilter();

    private WindowChip? ApplyWindowFilter()
    {
        string query = WindowSearch.Text.Trim();
        WindowChip? first = null;
        int count = 0;
        // Filter the existing rows in place so even an empty monitor remains a drop target.
        foreach (var card in _cards.Values.OfType<ExpandedCard>())
        {
            int matches = 0;
            foreach (var chip in card.Titles.Children.OfType<WindowChip>())
            {
                bool match = AutomationProperties.GetName(chip).Contains(query, StringComparison.OrdinalIgnoreCase);
                chip.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                if (!match) continue;
                first ??= chip;
                matches++;
            }
            count += matches;
            card.CountLabel.Text = matches.ToString();
            card.Scroll.ScrollToTop();
        }
        WindowMatchCount.Text = query.Length == 0 ? "" : count.ToString();
        WindowMatchCount.Margin = new Thickness(query.Length == 0 ? 0 : 8, 0, 0, 0);
        return first;
    }
}
