using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MainWindow = WindowShuttle.App.MainWindow;
using Strings = WindowShuttle.App.I18n.Strings;
using Settings = WindowShuttle.App.Settings;

namespace WindowShuttle.Core.Tests;

/// <summary>量实际滚动视口，保证矮窗口也能看到至少两行动作。</summary>
[Collection(MainWindowWpfCollection.Name)]
public class MainWindowCompactLayoutTests(WpfTestHost host)
{
    /// <summary>量的是 ScrollViewer 的**视口**高度，不是 ActionList 自己的 ActualHeight。
    ///
    /// 这个区别就是这类缺陷此前逃过一整套测试的原因：<c>MainWindowBoundsTests</c> 里那条
    /// "六档分辨率"断言写的是 <c>ActionList.ActualHeight > 0</c>，而 ActionList 是 ScrollViewer
    /// **里面**那个 ItemsControl——它永远是十张卡摞起来的自然高度，视口被压到零它照样几百像素高。
    /// 那条断言恒真，跟用户看不看得见动作卡毫无关系。视口才是"用户能看到多少"。</summary>
    private static (double Viewport, double FirstCard) Measure(MainWindow w)
    {
        DependencyObject node = w.ActionList;
        while (node is not ScrollViewer) node = VisualTreeHelper.GetParent(node)!;
        var first = (FrameworkElement)w.ActionList.Items[0]!;
        return (((ScrollViewer)node).ViewportHeight,
                first.ActualHeight + first.Margin.Top + first.Margin.Bottom);
    }

    private double _band;

    // 长译文可能让说明或手势提示换行，改变动作列表的可用高度。
    public static TheoryData<string?> LongestLanguages()
    {
        var d = new TheoryData<string?>();
        foreach (var lang in new string?[] { null, "de", "ru", "id" }) d.Add(lang);
        return d;
    }

    private void At(string? lang, double width, double height, Action<double, double> check)
    {
        if (!AtCore(lang, width, height, check))
            Assert.Skip($"这台机器的屏幕装不下 {width:0}×{height:0} 的窗口，这条断言在这种情况下说明不了问题");
    }

    private bool AtCore(string? lang, double width, double height, Action<double, double> check) =>
        host.Invoke(() =>
        {
            var restore = CultureInfo.CurrentUICulture;
            global::WindowShuttle.App.App.Cfg = new Settings();
            // 顺序是承重的：{loc:Loc} 在 XAML 加载那一刻取值，换语言换在建窗口之后就完全没有效果，
            // 测试会拿着一扇中文窗口报告"德语没问题"。
            Strings.ApplyCulture(lang);
            var w = new MainWindow { Opacity = 0, ShowInTaskbar = false };
            bool exact = w.ShowAtExactly(width, height);
            try
            {
                if (!exact) return false;
                _band = w.LayoutCanvas.ActualHeight;
                var (viewport, card) = Measure(w);
                check(viewport, card);
                return true;
            }
            finally
            {
                w.Close();
                CultureInfo.CurrentUICulture = restore;
                CultureInfo.DefaultThreadCurrentUICulture = restore;
            }
        });

    [Fact]
    public void Settings_switch_between_sidebar_and_page_and_escape_returns_to_actions()
    {
        bool exact = host.Invoke(() =>
        {
            global::WindowShuttle.App.App.Cfg = new Settings();
            var w = new MainWindow { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            try
            {
                if (!w.ShowAtExactly(MainWindow.DefaultWidthDip, MainWindow.DefaultHeightDip)) return false;
                Assert.False(w.SettingsBody.IsVisible);
                var toggle = (IToggleProvider)new ToggleButtonAutomationPeer(w.SettingsToggle);
                toggle.Toggle();
                w.UpdateLayout();
                Assert.True(w.SettingsBody.IsVisible && w.ActionList.IsVisible);
                var settings = w.SettingsBody.TranslatePoint(new Point(), w);
                var actions = w.ActionsScroller.TranslatePoint(new Point(), w);
                Assert.True(actions.X + w.ActionsScroller.ActualWidth <= settings.X
                    || settings.X + w.SettingsBody.ActualWidth <= actions.X);

                w.Width = MainWindow.MinWidthDip;
                w.Height = MainWindow.MinHeightDip;
                w.UpdateLayout();
                Assert.True(w.SettingsBody.IsVisible);
                Assert.True(w.LangBox.IsVisible && w.SkipFsBox.IsVisible);
                Assert.False(w.ActionList.IsVisible || w.LayoutCanvas.IsVisible);
                Assert.True(w.LangBox.TranslatePoint(new Point(0, w.LangBox.ActualHeight), w).Y <= w.ActualHeight);

                w.Width = MainWindow.DefaultWidthDip;
                w.UpdateLayout();
                Assert.True(w.SettingsBody.IsVisible && w.ActionList.IsVisible && w.LayoutCanvas.IsVisible);
                w.Width = MainWindow.MinWidthDip;
                w.UpdateLayout();
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent };
                w.SkipFsBox.RaiseEvent(escape);
                w.UpdateLayout();
                Assert.True(escape.Handled);
                Assert.False(w.SettingsBody.IsVisible);
                Assert.True(w.ActionList.IsVisible && w.LayoutCanvas.IsVisible);
                Assert.NotEmpty(w.LayoutCanvas.Children.OfType<Border>());
                w.Width = MainWindow.DefaultWidthDip;
                w.Height = MainWindow.DefaultHeightDip;
                w.UpdateLayout();
                Assert.False(w.SettingsBody.IsVisible);
                return true;
            }
            finally { w.Close(); }
        });
        if (!exact) Assert.Skip("The desktop cannot fit the default window.");
    }

    // 用户拖得到的最小尺寸，直接引常量——写死数字的话，改了下限这条测试会继续验一个应用早已
    // 不允许的尺寸，绿着但验的是别的东西（MainWindowBoundsTests 的注释里记着同一个教训）。
    [Theory, MemberData(nameof(LongestLanguages))]
    public void At_the_minimum_drag_size_at_least_two_action_cards_are_fully_visible(string? lang)
        => At(lang, MainWindow.MinWidthDip, MainWindow.MinHeightDip, (viewport, card) => Assert.True(viewport >= 2 * card,
            $"[{lang ?? "系统"}] 动作区可视高度只有 {viewport:0}，装不下两张各 {card:0} 高的动作卡（地图带 {_band:0}）"));

    /// <summary>用分组门槛算出每组最窄的宽度，验证实测最长的俄语动作名能完整放进一行。</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Action_names_are_never_trimmed_to_an_ellipsis(int columns)
    {
        if (!TrimCore(columns))
            Assert.Skip($"这台机器的屏幕撑不到 {columns} 列刚成立的宽度，这条断言在这种情况下说明不了问题");
    }

    private bool TrimCore(int columns)
        => host.Invoke(() =>
        {
            // 每一档**刚成立**的那一点，也就是该档最窄、最容易截断的地方。
            double target = (columns == 2 ? MainWindow.TwoColumnMinWidth
                                          : MainWindow.ThreeColumnMinWidth) + 1;
            var restore = CultureInfo.CurrentUICulture;
            global::WindowShuttle.App.App.Cfg = new Settings();
            Strings.ApplyCulture("ru");
            var w = new MainWindow { Opacity = 0, ShowInTaskbar = false };
            w.ShowAtExactly(target + 60, 632);
            try
            {
                // 窗口宽和动作区宽之间那点差额（边距 + 滚动条）**实测**，不写死。第一版写死 48，
                // 结果窗口开得太窄、动作区掉到门槛以下，测试实际跑的是单列——单列每张卡几百像素宽，
                // 当然不截断，于是把门槛改回旧值它照样绿。
                w.Width = target + (w.ActualWidth - w.ActionList.ActualWidth);
                w.UpdateLayout();

                // 前提不成立就跳过，不验一个别的东西：屏幕装不下这么宽的窗口时（GitHub runner 只有
                // 约 1044 DIP），窗口被夹窄，实际跑的是更少的列数——那时"没有截断"是因为卡片更宽，
                // 跟门槛对不对毫无关系。返回 false，由外面 Assert.Skip。
                if (w.ActionColumns != columns) return false;
                var trimmed = new List<string>();
                foreach (Border row in w.ActionList.Items)
                {
                    var name = ((Grid)row.Child).Children.OfType<TextBlock>().First();
                    // 拿一个不受约束的副本量"这段文字本来要多宽"，而不是去 Measure 已经在布局里的那个
                    // ——对在树上的元素再调一次 Measure 会打乱当前这趟布局。
                    var probe = new TextBlock { Text = name.Text, FontSize = name.FontSize, FontWeight = name.FontWeight };
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (probe.DesiredSize.Width > name.ActualWidth + 0.5)
                        trimmed.Add($"{name.Text}（要 {probe.DesiredSize.Width:0}，只给了 {name.ActualWidth:0}）");
                }
                Assert.True(trimmed.Count == 0,
                    $"{columns} 列刚成立时（动作区 {w.ActionList.ActualWidth:0} 宽）有 {trimmed.Count} 条动作名被裁成省略号——" +
                    $"回 MainWindow.Hotkeys.cs 重解分列门槛：\n  " + string.Join("\n  ", trimmed));
                return true;
            }
            finally
            {
                w.Close();
                CultureInfo.CurrentUICulture = restore;
                CultureInfo.DefaultThreadCurrentUICulture = restore;
            }
        });

    // 1120×632 = 1920×1080@150% 上 ComputeStartupBounds 算出来的真实启动尺寸，最常见的笔记本档。
    // 这一档要求更高：首次启动那一眼至少要看得到两行，不然"动作是一张列表"这件事都传达不出去。
    [Theory, MemberData(nameof(LongestLanguages))]
    public void On_a_1080p150_laptop_at_least_two_rows_of_actions_are_visible(string? lang)
        => At(lang, 1120, 632, (viewport, card) => Assert.True(viewport >= card * 2,
            $"[{lang ?? "系统"}] 动作区可视高度只有 {viewport:0}，两行卡片要 {card * 2:0}——1080p@150% 是最常见的笔记本配置"));
}
