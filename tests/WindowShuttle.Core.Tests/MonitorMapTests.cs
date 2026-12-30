using System.Windows;
using OverviewApps = WindowShuttle.App.OverviewApps;
using Strings = WindowShuttle.App.I18n.Strings;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using WindowShuttle.Core.Native;
using MainWindow = WindowShuttle.App.MainWindow;
using Settings = WindowShuttle.App.Settings;

namespace WindowShuttle.Core.Tests;

[Collection(MainWindowWpfCollection.Name)]
public class MonitorMapTests(WpfTestHost host)
{
    private static List<MonitorInfo> Row() =>
    [
        TestData.Mon(2, -2560, 0, 2560, 1440),
        TestData.Mon(1, 0, 0, 3840, 2160, primary: true),
        TestData.Mon(3, 3840, 0, 1920, 1080),
    ];

    [Theory]
    [InlineData(12, 3, 7)]
    [InlineData(0, 3, 12)]
    [InlineData(7, 12, 2)]
    public void Busy_screen_gets_more_space_without_losing_empty_targets(int left, int middle, int right)
    {
        int[] counts = [left, middle, right];
        var areas = MainWindow.CardAreas(MainWindow.EffectiveLayout(Row()), counts, 1072, 280);
        int busy = Array.IndexOf(counts, 12);
        Assert.Equal(3, areas.Length);
        Assert.Equal(0, areas[0].Area.Left);
        Assert.Equal(1072, areas[2].Area.Right, 4);
        for (int i = 0; i < areas.Length; i++)
        {
            Assert.True(areas[i].Area.Width > 0);
            Assert.Equal(280, areas[i].Area.Height);
            if (i != busy) Assert.True(areas[busy].Area.Width > areas[i].Area.Width);
            if (i > 0) Assert.True(areas[i].Area.Left > areas[i - 1].Area.Right);
        }
    }

    [Fact]
    public void Stacks_offsets_and_gaps_survive_an_uneven_window_distribution()
    {
        var layout = MainWindow.EffectiveLayout([
            TestData.Mon(1, 0, 0, 1920, 1080, primary: true),
            TestData.Mon(3, -1600, 600, 1400, 900),
            TestData.Mon(2, -1600, -300, 1400, 900)]);
        var cards = MainWindow.CardAreas(layout, [2, 20, 1], 900, 260);
        Assert.Equal(cards[0].Area.Left, cards[1].Area.Left);
        Assert.Equal(cards[0].Area.Bottom, cards[1].Area.Top, 4);
        Assert.True(cards[1].Area.Right < cards[2].Area.Left);
        Assert.InRange(cards[2].Area.Top, 1, cards[1].Area.Top - 1);
    }

    [Theory]
    [InlineData(600, 118)]
    [InlineData(140, 118)]
    [InlineData(480, 74)]
    public void Overview_centers_the_desktop_with_one_scale_for_both_axes(double width, double height)
    {
        var layout = MainWindow.EffectiveLayout([
            TestData.Mon(1, 0, 0, 1920, 1080, primary: true),
            TestData.Mon(2, -1200, -600, 1080, 1920)]);
        var areas = MainWindow.OverviewAreas(layout, width, height);
        var portrait = areas[0].Area;
        var landscape = areas[1].Area;
        Assert.Equal(width, portrait.Left + landscape.Right, 5);
        Assert.Equal(height, portrait.Top + portrait.Bottom, 5);
        Assert.Equal(portrait.Height, landscape.Width, 5);
        Assert.Equal(portrait.Width, landscape.Height, 5);
        Assert.True(portrait.Right < landscape.Left);
        Assert.InRange(landscape.Top, portrait.Top + 1, portrait.Bottom - 1);
    }

    [Fact]
    public void App_groups_are_per_monitor_and_do_not_merge_different_paths_or_unknown_windows()
    {
        var apps = new OverviewApps();
        var windows = Enumerable.Range(1, 6).Select(i => TestData.Win(i, Row()[0].WorkArea, "Same title")).ToArray();
        var paths = new Dictionary<nint, string>
        {
            [1] = @"C:\Apps\Editor.exe", [2] = @"D:\Apps\Editor.exe",
            [3] = @"c:\apps\EDITOR.EXE", [6] = @"C:\Apps\Editor.exe",
        };
        Assert.Equal([2, 1, 1, 1], apps.Group(windows[..5], paths).Select(app => app.Count));
        Assert.Equal(1, Assert.Single(apps.Group(windows[5..], paths)).Count);
    }

    [Fact]
    public void Framework_descriptions_do_not_hide_the_app_name()
    {
        Assert.Equal("GitHub Desktop", OverviewApps.DisplayName("GitHubDesktop", "Electron", "GitHub Desktop"));
        Assert.Equal("Editor", OverviewApps.DisplayName("Editor", "Electron", "Electron"));
        Assert.Equal("File Explorer", OverviewApps.DisplayName("explorer", "File Explorer", "Windows"));
    }

    [Fact]
    public async Task Local_executable_icons_can_cross_threads_and_missing_files_have_a_fallback()
    {
        var apps = new OverviewApps();
        var path = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var art = await apps.Artwork(path, false);
        Assert.False(string.IsNullOrWhiteSpace(art.Name));
        Assert.True(art.Icon?.IsFrozen);
        var missing = await apps.Artwork(path + ".missing", false);
        Assert.Null(missing.Icon);
        Assert.Equal("cmd.exe", missing.Name);
    }

    [Fact]
    public void Search_matches_the_full_title_and_preserves_all_drop_targets()
    {
        bool exact = host.Invoke(() =>
        {
            var saved = MonitorProbe.Override;
            var monitors = Row();
            MonitorProbe.Override = monitors;
            global::WindowShuttle.App.App.Cfg = new Settings();
            var w = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            try
            {
                if (!w.ShowAtExactly(MainWindow.DefaultWidthDip, MainWindow.DefaultHeightDip)) return false;
                var windows = new List<WindowFacts>();
                int[] counts = [12, 3, 7];
                for (int i = 0; i < monitors.Count; i++)
                    for (int j = 0; j < counts[i]; j++)
                        windows.Add(TestData.Win(windows.Count + 1, monitors[i].WorkArea,
                            j == 11 ? new string('x', 50) + "Needle" : j < 2 ? "Shared title" : $"Document {j}"));
                Assert.False(w.WindowsExpanded);
                string[] programs = ["notepad.exe", "cmd.exe", "Taskmgr.exe", "mmc.exe", "charmap.exe"];
                var paths = windows.ToDictionary(win => win.Hwnd, win =>
                    System.IO.Path.Combine(Environment.SystemDirectory, programs[(int)win.Hwnd % programs.Length]));
                w.RenderMap(windows, paths);
                w.UpdateLayout();
                var overview = w.LayoutCanvas.Children.OfType<Border>().Where(b => b.Tag is int).ToArray();
                Assert.Equal([2, 1, 3], overview.Select(c => (int)c.Tag));
                Assert.DoesNotContain(Descendants<Border>(w.LayoutCanvas), b => b.Tag is nint);
                Assert.Empty(Descendants<ScrollViewer>(w.LayoutCanvas));
                Assert.Contains(Descendants<TextBlock>(overview[0]), t => t.Text.StartsWith(Strings.Lf("Map_MoreApps", 1)));
                Assert.Contains(Descendants<TextBlock>(overview[1]), t => t.Text.StartsWith(Strings.Get("Map_ViewAll")));
                Assert.Contains(Descendants<Image>(overview[0]), image => image.Source != null);
                var real = TestData.Win(new System.Windows.Interop.WindowInteropHelper(w).Handle, monitors[0].WorkArea);
                Assert.Equal(Environment.ProcessPath, Assert.Single(new OverviewApps().Group([real])).Path, ignoreCase: true);
                var button = Assert.IsAssignableFrom<Button>(overview[0].Child);
                Assert.True(button.Focusable);
                Assert.Contains("12", AutomationProperties.GetName(button));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(w.WindowsExpanded);
                w.RenderMap(windows, paths);
                w.UpdateLayout();
                var cards = w.LayoutCanvas.Children.OfType<Border>().Where(b => b.Tag is int).ToArray();
                Assert.Equal([2, 1, 3], cards.Select(c => (int)c.Tag));
                var rects = cards.Select(Bounds).ToArray();
                var titles = Descendants<Border>(w.LayoutCanvas).Where(b => b.Tag is nint).ToArray();
                Assert.Equal(22, titles.Length);
                Image IconFor(int hwnd)
                {
                    var row = titles.Single(t => (nint)t.Tag == hwnd);
                    Assert.Equal("Shared title", AutomationProperties.GetName(row));
                    var icon = Assert.Single(Descendants<Image>(row));
                    Assert.False(icon.IsHitTestVisible);
                    Assert.NotNull(icon.Source);
                    return icon;
                }
                Assert.NotSame(IconFor(1).Source, IconFor(2).Source);
                Assert.Same(IconFor(1).Source, IconFor(16).Source);
                foreach (var title in titles)
                {
                    var card = cards.Single(c => Bounds(c).Contains(Bounds(title)));
                    Assert.True(title.IsVisible && title.ActualHeight > 0 && card.AllowDrop);
                }
                Assert.All(Descendants<ScrollViewer>(w.LayoutCanvas), s => Assert.Equal(0, s.ScrollableHeight));
                var command = titles.Single(t => (nint)t.Tag == 1);
                string appName = System.Diagnostics.FileVersionInfo.GetVersionInfo(paths[1]).FileDescription!.Trim();
                Assert.Contains(Descendants<TextBlock>(command), t => t.Text == appName && t.ActualWidth > 0);
                var tip = Assert.IsType<TextBlock>(command.ToolTip).Text;
                Assert.Contains("Shared title", tip);
                Assert.Contains(appName, tip);
                Assert.Contains("cmd.exe", tip);
                Assert.DoesNotContain(Environment.SystemDirectory, tip);
                Assert.Contains("cmd.exe", AutomationProperties.GetHelpText(command));
                Assert.Single(Descendants<TextBlock>(titles.Single(t => (nint)t.Tag == 12)));
                w.WindowSearch.Text = appName;
                w.UpdateLayout();
                Assert.True(command.IsVisible);
                w.WindowSearch.Text = "  CMD.EXE  ";
                w.UpdateLayout();
                Assert.Equal("5", w.WindowMatchCount.Text);
                Assert.All(titles, t => Assert.Equal(paths[(nint)t.Tag] == paths[1], t.IsVisible));
                w.WindowSearch.Text = "needle";
                w.UpdateLayout();
                Assert.Equal("1", w.WindowMatchCount.Text);
                Assert.EndsWith("Needle", AutomationProperties.GetName(Assert.Single(titles, t => t.IsVisible)));
                w.WindowSearch.Text = "missing";
                w.UpdateLayout();
                Assert.Equal("0", w.WindowMatchCount.Text);
                Assert.Equal(rects, cards.Select(Bounds));
                Assert.All(cards, c => Assert.True(c.IsVisible && c.AllowDrop));
                w.ShowDropTarget(cards[2]);
                w.UpdateLayout();
                var marker = Assert.Single(w.LayoutCanvas.Children.OfType<Border>(), b => b.Tag is Border);
                Assert.False(marker.IsHitTestVisible);
                Assert.Equal(Bounds(cards[2]), Bounds(marker));
                w.ShowDropTarget(null);
                Assert.False(w.LayoutCanvas.Children.Contains(marker));
                w.WindowSearch.Clear();
                w.UpdateLayout();
                Assert.All(titles, t => Assert.True(t.IsVisible));

                // An inaccessible executable must not hide the row or borrow its namesake's identity.
                paths.Remove(1);
                w.RenderMap(windows, paths);
                w.WindowSearch.Text = "Shared title";
                w.UpdateLayout();
                var unknown = Descendants<Border>(w.LayoutCanvas).Single(b => b.Tag is nint id && id == 1);
                Assert.True(unknown.IsVisible);
                Assert.Equal(Strings.Get("Map_UnknownApp"), AutomationProperties.GetHelpText(unknown));
                w.WindowSearch.Text = "cmd.exe";
                w.UpdateLayout();
                Assert.False(unknown.IsVisible);
                Assert.Equal("4", w.WindowMatchCount.Text);
                return true;

                Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), w), element.RenderSize);
            }
            finally
            {
                MonitorProbe.Override = saved;
                w.Close();
            }
        });
        if (!exact) Assert.Skip("The desktop cannot fit the default window.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
