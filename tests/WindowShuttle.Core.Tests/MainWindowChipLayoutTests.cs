using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MainWindow = WindowShuttle.App.MainWindow;
using Settings = WindowShuttle.App.Settings;

namespace WindowShuttle.Core.Tests;

/// <summary>地图上那些窗口条目（chip）的标题排版。
///
/// 两个缺陷同源，都只在真实截图里看得出来（<c>--shots</c> 的中文/阿拉伯语那一档）：
/// 一是条目的内容原来裹在横向 <c>StackPanel</c> 里，它给子元素的可用宽度是无限，<c>TextBlock</c>
/// 于是永远不触发自己的 <c>TextTrimming</c>——中文标题按 220 的 MaxWidth 被卡片裁掉半句，
/// **连省略号都没有**，看起来像标题本来就这么短。二是 40 字符上限按 UTF-16 下标切，
/// 窗口标题里的 emoji 会被劈成半个代理对，界面上留下一个替换字形。
///
/// 断言口径是"文字实际宽度落在条目内"和"没有孤立代理项"，不是某个像素值：字体、语言和
/// 主题都会改数值，而"文字被父级裁掉"在任何一种组合下都是坏的。</summary>
[Collection(MainWindowWpfCollection.Name)]
public class MainWindowChipLayoutTests(WpfTestHost host)
{
    private static WindowFacts Facts(string title) => new(
        (nint)4242, title, "Notepad",
        IsVisible: true, HasOwner: false, IsToolWindow: false, IsCloaked: false,
        IsOwnProcess: false, IsHung: false, HasFrame: true,
        ShowState.Normal, new RectPx(0, 0, 800, 600), new RectPx(0, 0, 800, 600), 0);

    /// <summary>长标题必须由 <c>TextBlock</c> 自己的省略号收尾，不能被条目或卡片裁掉——
    /// 裁掉的那一版在中文下连"…"都没有（见类注释）。</summary>
    [Fact]
    public void Long_title_is_trimmed_inside_the_chip_not_clipped_by_its_parent() => host.Invoke(() =>
    {
        global::WindowShuttle.App.App.Cfg = new Settings();
        global::WindowShuttle.App.App.HotkeyStates = [];
        var window = new MainWindow();
        var title = new string('测', 60);           // 中文：40 个字约 440px，远超条目内容宽度
        var chip = window.BuildChip(Facts(title), sourceMonitor: 1);

        chip.Measure(new Size(400, 100));
        chip.Arrange(new Rect(new Point(0, 0), chip.DesiredSize));

        var text = FindTextBlock(chip);
        Assert.True(text.ActualWidth <= chip.ActualWidth,
            $"条目标题宽 {text.ActualWidth:F0}px，条目本身只有 {chip.ActualWidth:F0}px——" +
            "文字溢出了它自己的容器，父级只能硬裁（省略号永远不会出现）");
        Assert.True(text.ActualWidth > 0, "条目标题没有参与布局");
    });

    /// <summary>40 字符上限不能劈开代理对（emoji 的 UTF-16 表示是两个字）。标题在
    /// 第 40 个单位处正好是一个 emoji 时，旧写法留下孤立的高位代理。</summary>
    [Fact]
    public void Title_cap_does_not_split_a_surrogate_pair() => host.Invoke(() =>
    {
        global::WindowShuttle.App.App.Cfg = new Settings();
        global::WindowShuttle.App.App.HotkeyStates = [];
        var window = new MainWindow();
        // 39 个 ASCII + 一个占两个单位的 emoji：下标 40 正好落在代理对中间。
        var title = new string('a', 39) + "😀" + new string('b', 10);
        var chip = window.BuildChip(Facts(title), sourceMonitor: 1);

        var shown = FindTextBlock(chip).Text;
        Assert.Contains("😀", shown);
        Assert.EndsWith("…", shown);
        Assert.False(HasLoneSurrogate(shown), "标题上限切开了 emoji 的代理对");
    });

    private static TextBlock FindTextBlock(DependencyObject root) =>
        FindTextBlockOrNull(root) ?? throw new InvalidOperationException("条目里没有 TextBlock");

    private static TextBlock? FindTextBlockOrNull(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock text) return text;
            if (FindTextBlockOrNull(child) is { } found) return found;
        }
        return null;
    }

    private static bool HasLoneSurrogate(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true;
                i++;
            }
            else if (char.IsLowSurrogate(s[i])) return true;
        }
        return false;
    }
}
