using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using WindowShuttle.App.I18n;
using WindowShuttle.Core;

namespace WindowShuttle.App;

public partial class MainWindow
{
    private FrameworkElement OverviewContent(MonitorInfo monitor, int position, string resolution, string scale,
        Rect area, WindowFacts[] windows, IReadOnlyDictionary<nint, string>? samples)
    {
        string total = Strings.Lf("Map_WindowCount", windows.Length);
        bool compact = area.Width < 174 || area.Height < 99;
        bool dense = area.Height < 140;
        double headerHeight = dense ? 32 : 38;
        var number = new TextBlock
        {
            Text = position.ToString(), FontFamily = SignFont, FontSize = dense ? 25 : 30, FontWeight = FontWeights.SemiBold,
            Foreground = monitor.IsPrimary ? AppTheme.Beam : AppTheme.Ink, VerticalAlignment = VerticalAlignment.Center,
        };
        var header = new DockPanel { LastChildFill = false, Height = headerHeight };
        header.Children.Add(number);
        if (monitor.IsPrimary)
        {
            var badge = MakeBadge(Strings.Get("Badge_Primary"), AppTheme.Beam);
            badge.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            header.Children.Add(badge);
        }

        var meta = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock
        {
            Text = compact ? total : resolution, FontSize = 12, Foreground = AppTheme.Ink,
            FontWeight = FontWeights.SemiBold,
        });
        if (!compact)
            meta.Children.Add(new TextBlock { Text = scale, FontSize = 11, Foreground = AppTheme.Dim });
        header.Children.Add(meta);

        var apps = _overviewApps.Group(windows, samples);
        var heading = new Viewbox { Child = header, StretchDirection = StretchDirection.DownOnly,
            Height = headerHeight, HorizontalAlignment = HorizontalAlignment.Left };
        if (compact)
        {
            var small = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            small.Children.Add(heading);
            if (area.Height >= 63 && area.Width >= 105 && apps.Length > 0)
            {
                var strip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                int shown = Math.Min(6, (int)((area.Width - 36) / 38));
                foreach (var app in apps.Take(shown))
                {
                    strip.Children.Add(AppIcon(app.Path, null, samples != null));
                    strip.Children.Add(new TextBlock { Text = app.Count.ToString(), FontSize = 11,
                        Foreground = AppTheme.Dim, Margin = new Thickness(3, 0, 7, 0) });
                }
                if (apps.Length > shown)
                    strip.Children.Add(new TextBlock { Text = $"+{apps.Length - shown}", Foreground = AppTheme.Live, FontSize = 11 });
                small.Children.Add(strip);
            }
            return new Viewbox { Child = small, StretchDirection = StretchDirection.DownOnly };
        }

        double width = area.Width - 24, height = area.Height - (dense ? 10 : 14);
        var content = new DockPanel { Width = width, Height = height };
        DockPanel.SetDock(heading, Dock.Top);
        content.Children.Add(heading);
        var footer = new DockPanel { Height = dense ? 18 : 20 };
        double available = height - headerHeight - footer.Height;
        int visible = Math.Min(apps.Length, Math.Clamp((int)(available / (dense ? 20 : 22)), 1, 6));
        DockPanel.SetDock(footer, Dock.Bottom);
        var link = new TextBlock
        {
            Text = (visible < apps.Length ? Strings.Lf("Map_MoreApps", apps.Length - visible) : Strings.Get("Map_ViewAll")) + " ›",
            Foreground = AppTheme.Live, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width * .62,
        };
        DockPanel.SetDock(link, Dock.Right);
        footer.Children.Add(link);
        footer.Children.Add(new TextBlock
        {
            Text = total, FontSize = 12, Foreground = AppTheme.Dim, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        content.Children.Add(footer);
        var list = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        double rowHeight = Math.Min(29, available / Math.Max(1, visible));
        foreach (var app in apps.Take(visible))
        {
            var row = new DockPanel { Height = rowHeight };
            var tally = new TextBlock
            {
                Text = app.Count.ToString(), FontSize = 12, Foreground = AppTheme.Dim,
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(tally, Dock.Right);
            row.Children.Add(tally);
            var name = new TextBlock
            {
                FontSize = dense ? 12 : 13, Margin = new Thickness(8, 0, 0, 0), Foreground = AppTheme.Ink, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            row.Children.Add(AppIcon(app.Path, value => name.ToolTip = name.Text = value, samples != null));
            row.Children.Add(name);
            list.Children.Add(row);
        }
        content.Children.Add(list);
        return content;
    }

    private ContentControl AppIcon(string? path, Action<string>? setName, bool sample)
    {
        var icon = new ContentControl
        {
            Width = 17, Height = 17, VerticalAlignment = VerticalAlignment.Center,
            Content = new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = Wpf.Ui.Controls.SymbolRegular.WindowMultiple20, FontSize = 16, Foreground = AppTheme.Dim,
            },
        };
        string fallback = path == null ? Strings.Get("Map_UnknownApp") : System.IO.Path.GetFileNameWithoutExtension(path);
        icon.ToolTip = fallback;
        setName?.Invoke(fallback);
        if (path != null) ShowArtwork(_overviewApps.Artwork(path, sample || App.InSelfCheck), setName, icon);
        return icon;
    }

    // Each continuation owns just its original row. A delayed result cannot overwrite a newer map.
    private static async void ShowArtwork(Task<AppArtwork> pending, Action<string>? setName, ContentControl icon)
    {
        var artwork = await pending;
        icon.ToolTip = artwork.Name;
        setName?.Invoke(artwork.Name);
        if (artwork.Icon != null)
            icon.Content = new Image { Width = 17, Height = 17, Source = artwork.Icon };
    }

    internal bool WindowsExpanded
    {
        get;
        set
        {
            if (SettingsToggle.IsChecked == true && !FitsSidebar) SettingsToggle.IsChecked = false;
            if (field == value) return;
            field = value;
            if (!value) WindowSearch.Clear();
            SetMapMode();
            UpdateSettingsView();
            DrawMonitors();
        }
    }

    private void SetMapMode()
    {
        MapBack.Visibility = SearchPanel.Visibility = WindowsExpanded ? Visibility.Visible : Visibility.Collapsed;
        MonitorsTitle.Visibility = WindowsExpanded ? Visibility.Collapsed : Visibility.Visible;
        DropHint.ToolTip = DropHint.Text = Strings.Get(WindowsExpanded ? "Main_DropHint" : "Map_OverviewHint");
        MonitorsTitle.ToolTip = Strings.Get("Map_OverviewHint");
        MapBack.ToolTip = Strings.Get("Main_Monitors_Hint");
    }

    private void OnMapBack(object sender, RoutedEventArgs e) => WindowsExpanded = false;

    private static string MouseLabel(string token) => token switch
    {
        "Right" => Strings.Get("Mouse_Right"),
        "Middle" => Strings.Get("Mouse_Middle"),
        _ => token,
    };

    private static string MouseBinding(string key)
    {
        var gesture = MouseChordGesture.TryParse(App.Cfg.MouseChords.GetValueOrDefault(key, ""));
        return gesture is null ? "" : string.Join(" + ", gesture.ToString().Split('+').Select(MouseLabel));
    }

    internal void RefreshGestureHint()
    {
        string binding = MouseBinding("ToDirection");
        if (binding.Length == 0)
        {
            GestureText.Text = Strings.Get("Map_NoGesture");
            return;
        }

        string instruction = Strings.Lf("Map_Flick", binding);
        int start = instruction.IndexOf(binding, StringComparison.Ordinal);
        GestureText.Inlines.Clear();
        GestureText.Inlines.Add(instruction[..start]);
        GestureText.Inlines.Add(new Run(binding) { FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Live });
        GestureText.Inlines.Add(instruction[(start + binding.Length)..]);
    }
}
