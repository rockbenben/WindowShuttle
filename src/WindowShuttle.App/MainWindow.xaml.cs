using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WindowShuttle.App.I18n;
using WindowShuttle.Core;
using WindowShuttle.Core.Native;
using Wpf.Ui.Controls;

namespace WindowShuttle.App;

public partial class MainWindow : FluentWindow
{
    // The app's own semantic palette (Beam = primary monitor, Live = cursor's monitor,
    // plus the neutral Room/Panel/Ink/Dim/Faint scale) is defined in AppTheme.cs, theme-aware and rebuilt
    // live on a system theme change — see that file's doc comment for why it's plain static fields
    // rather than a ResourceDictionary. MainWindow.Map.cs and MainWindow.Hotkeys.cs read AppTheme.* directly
    // at draw time instead of a field on this class.

    /// <summary>标牌字：Windows 自带的 DIN 系 Bahnschrift，路牌和站台号用的就是这一类，而屏幕编号
    /// 恰好就是一个指路用的数字。全应用只在三处用它——地图卡片上的屏号、「屏幕序号」那块
    /// 全屏浮层上的大号数字（OverlayWindow 引的就是这个字段），以及键帽词条。internal 是为了让
    /// OverlayWindow 引同一支而不是自己再 new 一个同名字符串：这个字形的辨识度靠的就是"只在这几处
    /// 出现"，各处各写各的迟早会漂。绝不能喂中文——它没有中文字形。</summary>
    internal static readonly FontFamily SignFont = new("Bahnschrift, Segoe UI");

    /// <summary>数据字：分辨率、缩放比、刷新率这类要对齐的数字。同样绝不喂中文。</summary>
    private static readonly FontFamily MonoFonts = new("Cascadia Mono, Consolas");

    /// <summary>首次启动的窗口尺寸与下限，DIP。XAML 用 x:Static 引这四个常量，MainWindowBoundsTests
    /// 也引它们——之前两边各写了一份字面量，改了 XAML 那份，测试就会继续按一个应用早已不用的尺寸
    /// 去验"六档分辨率都放得下"，绿着但验的是别的东西。
    ///
    /// 高度给得比内容实际需要的多一截：默认宽度下动作区是**两列**，现在这份清单（七个固定动作：
    /// 按方向送屏 / 撤销 / 对调最前窗口 / 整屏互换 / 送去主屏 / 全部收拢 / 送去下一块屏）就是四行卡，
    /// 加上地图带，紧巴巴算下来
    /// 七百出头就够，但那点余量经不起任何变化——多接一块屏、换一种更长的语言，就得开始滚动。
    /// 首次启动那一眼要能一次看全，这是这扇窗唯一的任务。真放不下的小屏由 ComputeStartupBounds
    /// 按工作区夹取兜底，给大了不会溢出屏幕。
    ///
    /// 宽高是一起定的，不能分开调。这扇窗的内容有天花板：动作卡数量封顶，地图带的高度由桌面自身的
    /// 长宽比算出来——一排三屏的桌面"想要"的带子就是矮的，窗口再高它也不长。所以单加高度必然多出
    /// 一片空洞（试过 960×880，多出的一百多像素全落在最后一行卡片和设置条之间，看着像没画完）。
    ///
    /// **别拿最大化的截图来判断这个数。** 砍掉三个动作之后，2512×1352 那张最大化的图下半空了近一半，
    /// 照着它把 900 调到 720，默认尺寸下最后一行卡片当场被切掉——最大化时是三列三行，默认尺寸是
    /// 两列四行，两者的高度需求根本不是一回事。要看就看 --shots 的 1080p100 那一档，它现在直接引
    /// 这两个常量。
    ///
    /// 加宽才是喂得进去的那一头：带高按 cw × 长宽比 算，窗口越宽地图越高，同时动作卡也更宽。
    /// 1120 落在两列——再宽到约 1390 才切三列（分列门槛量的是动作区自己的 1300，加上左右边距和
    /// 滚动条约 90，见 MainWindow.Hotkeys.cs），卡片行数减少，内容反而更矮，又空出来。
    /// 900 是配合 1120 之后内容自然长到的高度。改任何一个都要回头把另一个实测一遍。</summary>
    public const double DefaultWidthDip = 1120, DefaultHeightDip = 900;

    /// <summary>拖拽下限。480 不是随手挑的富余值，是被一块真实屏幕逼出来的硬下限：
    /// 1366×768 @150%（Windows 确实允许，视力不好的人会这么设）的工作区换算成 DIP 只有 480 高。
    ///
    /// 试过提到 560——理由是 480 上这扇窗怎么摆都不体面——当场被 MainWindowBoundsTests 那档
    /// "1366x768@150%" 顶回来：下限比该屏能给出的最大高度还大，Clamp 的 min 超过 max 直接抛。
    /// 所以 480 只能留着，代价由布局那边承担：地图带让位到 MapFloorWhenCrowded，把空间让给动作卡，
    /// 保证最矮的窗口里第一张动作卡仍然完整可见（见 MainWindow.Map.cs 那段让位逻辑）。</summary>
    public const double MinWidthDip = 760, MinHeightDip = 480;

    /// <summary>恢复上次尺寸的下限，比拖拽下限高——见 <see cref="ComputeStartupBounds"/> 的说明。
    ///
    /// 两个数的来历：860 宽是当初按"动作区还能切两列"倒推出来的窗口宽度——门槛量的是动作区自己的
    /// 宽度，加上左右边距和滚动条约 90，所以那会儿的门槛 760 对应 860 宽。门槛后来提到 870
    /// （见 MainWindow.Hotkeys.cs 的分列门槛，那里记着为什么提），860 宽现在落在动作区约 770 的
    /// 位置，也就是**一列**——这两个数是一起算的，改门槛就得回头重算它。
    /// 620 高是地图带落在它的下限 140 时，动作区还能露出三张卡的高度。低于
    /// 任一条，这扇窗就摆不下它自己的内容，那不是一个值得在下次启动时重现的"偏好"。</summary>
    public const double RestoreMinWidthDip = 860, RestoreMinHeightDip = 620;

    /// <summary>设置栏最多占窗口高度的多少，超出部分它自己滚。
    ///
    /// 这条是实测逼出来的，量得很具体：拖到下限 760×480 时，中文的设置栏是 119px、动作区视口 71px，
    /// 刚够露出一张 70px 的动作卡；换成英语/德语/俄语/印尼语，同样五个复选框折成四行、设置栏涨到
    /// 191px，动作区只剩 23px——**除中文外每一门语言，最矮的窗口里主功能面都是空的**。而中文那 71
    /// 只比一张卡多 1px，所以只跑默认语言的测试一直是绿的（见 MainWindowCompactLayoutTests）。
    ///
    /// 三条路都堵死了才轮到这里：地图带此时已经让到 <see cref="MapFloorWhenCrowded"/>；
    /// <see cref="MinHeightDip"/> 抬不了（1366×768@150% 的工作区就只有 480 DIP 高，见它的说明）；
    /// 给动作区设 MinHeight 会让它照 MinHeight 画出去、盖在设置栏上。剩下的唯一来源就是设置栏自己。
    ///
    /// 0.28 是解出来的，不是拍的：480 × 0.28 = 134，比 191 少 57，正好把视口从 23 抬到 80 —— 一张
    /// 70px 的卡加 10px 余量。而常见档位上它不生效（632 × 0.28 = 177 > 119），滚动条也就不会出现。</summary>
    private const double FooterMaxShare = 0.28, FooterMinHeightDip = 96;

    /// <summary>只在值真的变了才写：这个方法从窗口的 SizeChanged 里调，而那是在布局过程中抬起来的，
    /// 无条件改 MaxHeight 会再抬一次同一个事件。</summary>
    private void CapFooter()
    {
        if (!_settingsToggled) SettingsToggle.IsChecked = ActualHeight > MinHeightDip;
        double cap = Math.Max(FooterMinHeightDip, ActualHeight * FooterMaxShare);
        if (Math.Abs(FooterBorder.MaxHeight - cap) > 0.5) FooterBorder.MaxHeight = cap;
    }

    // An explicit choice takes precedence over the automatic compact layout on later resizes.
    private bool _settingsToggled;
    private void OnSettingsToggle(object sender, RoutedEventArgs e) => _settingsToggled = true;

    private List<MonitorInfo> _monitors = [];
    private readonly DispatcherTimer _cursorTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<int, Border> _cards = [];
    private int _cursorMonitorIndex = -1;
    private bool _loaded;

    public MainWindow() : this(inspectStartup: false) { }

    internal MainWindow(bool inspectStartup, Func<StartupState?>? readStartup = null,
        Func<StartupOperation, Task<StartupResult>>? changeStartup = null)
    {
        _readStartup = readStartup ?? (() => ElevatedStartup.IsHelperPending ? null : ElevatedStartup.ReadState());
        _changeStartup = changeStartup ?? (operation => ElevatedStartup.ChangeAsync(operation, ElevatedStartup.Options));
        InitializeComponent();
        // 排版方向逐窗口设：不能用 OverrideMetadata 一次性覆盖 typeof(Window)，
        // 那会撞坏 WPF 自己的 Window 静态构造函数（见 App.OnStartup 的注释）。
        FlowDirection = Strings.Flow;
        UpdatesMenu.ContextMenu.FlowDirection = FlowDirection;
        BuildActionRows();
        LoadToggles(inspectStartup);
        ApplyTheme();
        // ToolTip 第一行是语义文本（Repo_Tip），第二行是去掉协议头的 URL 备查——
        // 裸链接单独当提示是给机器看的，不是给悬停的人看的。
        RepoButton.ToolTip = $"{Strings.Get("Repo_Tip")}\n{RepoUrl[(RepoUrl.IndexOf("//") + 2)..]}";
        AppTheme.Changed += ApplyTheme;
        Closed += (_, _) => AppTheme.Changed -= ApplyTheme;   // 不摘掉的话，静态事件会一直攥着这扇已经关掉的窗口
        _cursorTimer.Tick += (_, _) => HighlightCursorMonitor();
        Loaded += (_, _) => { _loaded = true; Refresh(); _cursorTimer.Start(); };
        // 指针进出**整扇窗**都要重算录制态——SyncChordCapture 现在把 IsMouseOver 当作安全前提之一
        // （理由写在那里）。键位区自己的 MouseEnter/MouseLeave 顶不了这个班：从键位区滑到窗口内的
        // 别处会触发它，而真正危险的那一步"指针离开整扇窗"不会，于是捕获会一直武装到用户去别的
        // 程序里点一下为止。
        MouseEnter += (_, _) => SyncChordCapture();
        MouseLeave += (_, _) => SyncChordCapture();
        // 地图带的高度是按窗口高度算出来的（见 MainWindow.Map.cs 的 cap），可它此前只在**画布**尺寸
        // 变化时才重算——而画布的高度正是那次计算写下去的，于是拖动窗口下边缘改高度时，画布尺寸
        // 不变、事件不来、带高原样卡住。实测 1120×900 和 1120×632 两扇窗量到的带高一模一样都是
        // 251px：在矮的那扇里它占了 40%（本该 32%），多吃的那 49px 正是动作区缺的。
        // 宽度那条路一直是通的（改宽必然改画布宽），所以这个缺陷只在纵向出现。
        // 必须跟 OnCanvasSized 共用同一个重入闸：DrawMonitors 内部会同步 UpdateLayout，而这个处理器
        // 本身就是在布局过程中被抬起来的——不挡，UpdateLayout 会在嵌套布局里再抬一次同一个事件，
        // 无限递归。实测就是 --shots 一张图都产不出来、整个进程挂死在第一扇窗上。
        SizeChanged += (_, e) =>
        {
            CapFooter();
            if (!_resizingCanvas && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5) DrawMonitors();
        };
        // 还要盯动作区视口自己的尺寸变化。上面那条只在窗口高度变的**那一瞬**抬起来，而它是在布局
        // 过程中抬的——此时 DrawMonitors 内部那次 UpdateLayout 是重入的、WPF 直接当空操作，于是它读到
        // 的视口高度还是上一帧的，算出来的带高差一档就此定格，没有任何东西会再纠它（实测 760×480 下
        // 带高停在 110、动作卡的描述那行被切掉）。视口尺寸落定时再算一次，读到的才是真值。
        // 同样走 _resizingCanvas 闸：我们自己改带高必然会改视口，不挡就是自激。
        ActionsScroller.SizeChanged += (_, _) => { if (!_resizingCanvas) DrawMonitors(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) { Refresh(); _cursorTimer.Start(); } else _cursorTimer.Stop(); };
        // 手势录制态挂住的代价是全系统的（见 MainWindow.MouseChords.cs 的说明），所以除了键位区
        // 自己的进出，窗口一级的每一次"不再在前台"也要去重算一遍：切走、藏进托盘、被最小化。
        Deactivated += (_, _) => SyncChordCapture();
        Activated += (_, _) => SyncChordCapture();
        IsVisibleChanged += (_, _) => SyncChordCapture();
    }

    private void ApplyTheme()
    {
        // RootSurface 才是真正上屏的那块地，见 XAML 里它的注释——Window.Background 会被 FluentWindow
        // 的模板背景盖掉。两个都设：模板之下还有窗口自身（缩放边框、最大化过场那一瞬）会用到。
        RootSurface.Background = AppTheme.Room;
        Background = AppTheme.Room; Foreground = AppTheme.Ink;
        // 两个章节标题的前景必须显式给。TextBlock 不写 Foreground 时并不会继承 Window.Foreground——
        // WPF-UI 的 ControlsDictionary 带了一条 TextBlock 隐式样式，隐式样式优先于继承值，于是标题
        // 的颜色实际归 WPF-UI 的主题管、而不是 AppTheme。生产里两者由 App.xaml.cs 一起翻转所以看不
        // 出来，可一旦有哪条路径只翻了一边，标题就是深色底上的深色字——直接隐形。四行钉死，不赌同步。
        MonitorsTitle.Foreground = AppTheme.Ink;
        ActionsTitle.Foreground = AppTheme.Ink;
        ActionsDivider.Background = AppTheme.Rule;      // 标题旁的装饰线，不是组件边界，走 Rule 不走 Edge
        StartupTie.Background = AppTheme.Rule;         // 「以管理员身份」从属于「开机自启」的那条竖线，同一档
        ActionsHint.Foreground = AppTheme.Dim;
        LangLabel.Foreground = AppTheme.Dim;
        FooterBorder.BorderBrush = AppTheme.Rule;
        MouseChordCaution.Foreground = AppTheme.Faint;
        UpdatesMenu.Foreground = AppTheme.Dim;
        MouseCautionGlyph.Content = MakeMouseGlyph(AppTheme.Faint, 12);
        DropHint.Foreground = AppTheme.Faint;
        RepoButton.Content = MakeGitHubGlyph(AppTheme.Faint); // 自绘图形，翻主题得重画；
                                                             // 用 Faint 跟同一行的提示文字同级
        SetDarkTitlebar();
        DrawMonitors();       // 重建地图卡片——它们的颜色是 BuildCard 建的时候当场从 AppTheme 读的，不是绑定
        // 动作卡的底色/描边同样是建的时候读死的，翻主题得重新刷一遍——上一版卡片常态全透明，
        // 没有这一步也看不出来；现在它们有了自己的面，漏刷就会留着上一个主题的底色。
        foreach (var row in ActionList.Items.OfType<Border>())
        {
            UpdateRowChrome(row);
            foreach (var label in ((Grid)row.Child).Children.OfType<System.Windows.Controls.TextBlock>())
                label.Foreground = Grid.GetRow(label) == 0 ? AppTheme.Ink : AppTheme.Dim;
        }
        RefreshAllCaps();
        RefreshAllMouseCaps();
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    /// <summary>Win10 只认这个旧编号。20 是 Win11 build 22000 才加的，Win10 上会返回错误码并
    /// **静默**保持浅色——不判返回值的话就是"Win11 好好的、Win10 上窗口边框还是亮的"。</summary>
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_WIN10 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    // ExtendsContentIntoTitleBar 拿掉了原生标题栏，但 DWM 仍然用这个属性决定窗口边框/Snap 布局
    // 悬浮面板走哪套配色——同一个 API，只是判断依据从"永远深色"改成跟 AppTheme 走。SourceInitialized
    // 之前句柄还没有，第一次调用挪到 OnSourceInitialized；ApplyTheme 之后每次主题翻转再补一次。
    private void SetDarkTitlebar()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        int dark = AppTheme.IsDark ? 1 : 0;
        int hr = DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        // 失败只有一个原因：这台系统不认识 20（Win10）。补一次旧编号，Win11 上这条不会走到。
        if (hr != 0)
            DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE_WIN10, ref dark, sizeof(int));
    }

    // §window-bounds 起手式几何全用物理像素直接 SetWindowPos，不假手 WPF 的 DIP 换算——跟
    // OverlayWindow.xaml.cs 顶部那段三轮踩坑的注释同一套纪律：WPF 创建 HWND 时只按系统/主屏 DPI
    // 算了一版初始矩形，等它反应过来这扇窗实际落在哪块屏、该用哪个缩放比，已经晚了一拍（WM_
    // DPICHANGED 补一次是常见做法，但会有一帧可见的"先摆错再纠正"）。这里在 HWND 刚创建、还没
    // 上屏（OnSourceInitialized 在 Show() 真正显形之前触发）的时候就把物理矩形钉死，不留缝隙让
    // WPF 的默认路径插手。
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>纯计算——不摸 HWND，只吃屏幕列表 + 上次存的设置 + 默认/最小 DIP 尺寸，吐物理像素
    /// 矩形。拆出来是为了能测：六档分辨率的夹取结果都能直接断言，不用真的接一块 125%/150% 的屏
    /// （见 tests/.../MainWindowBoundsTests.cs）。
    ///
    /// 有存档、那块屏还在（按矩形中心点落在哪块屏的工作区判断）、且存的尺寸不小于可用下限：原样
    /// 恢复那次的位置/尺寸，只做安全夹取（工作区可能因为任务栏挪动/变了缩放比而比当初小）。三条
    /// 任一不成立：回落到主屏居中、默认 DIP 尺寸。夹取本身留一圈 marginDip 的余量，不顶到工作区边缘。
    ///
    /// 「可用下限」跟 minWidthDip/minHeightDip 是两回事，别混：后者是**拖拽**下限，正在动手调整
    /// 窗口的人想拖多小是他的自由；前者是**恢复**下限，一个连内容都摆不下的尺寸不该被当成"用户偏好"
    /// 在下次启动时重现。两者必须不同，否则就会出现实际踩到的那一幕：某次窗口被弄成正好等于拖拽
    /// 下限（760×480 DIP）并落了盘，此后每次打开都是那个尺寸——动作区退回单列、只露一张卡，
    /// 而"默认高度"改成多少都无所谓，因为存档分支根本轮不到默认值。</summary>
    public static (int X, int Y, int W, int H) ComputeStartupBounds(
        IReadOnlyList<MonitorInfo> monitors, Settings cfg,
        double defaultWidthDip, double defaultHeightDip, double minWidthDip, double minHeightDip)
    {
        var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];

        (int Left, int Top, int Width, int Height)? saved =
            cfg.WindowLeft is int sl && cfg.WindowTop is int st
                && cfg.WindowWidth is int sw && cfg.WindowHeight is int sh
                ? (sl, st, sw, sh) : null;

        var target = primary;
        int x, y, w, h;
        if (saved is { } s && monitors.FirstOrDefault(m => m.WorkArea.Contains(
                new PointPx(s.Left + s.Width / 2, s.Top + s.Height / 2))) is { } found
            && s.Width >= RestoreFloorPx(RestoreMinWidthDip, minWidthDip, found.DpiScale, found.WorkArea.Width)
            && s.Height >= RestoreFloorPx(RestoreMinHeightDip, minHeightDip, found.DpiScale, found.WorkArea.Height))
        {
            target = found;
            (x, y, w, h) = (s.Left, s.Top, s.Width, s.Height);
        }
        else
        {
            w = (int)Math.Round(defaultWidthDip * target.DpiScale);
            h = (int)Math.Round(defaultHeightDip * target.DpiScale);
            x = target.WorkArea.Left + (target.WorkArea.Width - w) / 2;
            y = target.WorkArea.Top + (target.WorkArea.Height - h) / 2;
        }

        int marginPx = (int)Math.Round(MarginDip * target.DpiScale);
        int minWPx = Math.Min((int)Math.Round(minWidthDip * target.DpiScale), target.WorkArea.Width);
        int minHPx = Math.Min((int)Math.Round(minHeightDip * target.DpiScale), target.WorkArea.Height);
        int maxW = Math.Max(target.WorkArea.Width - marginPx * 2, minWPx);
        int maxH = Math.Max(target.WorkArea.Height - marginPx * 2, minHPx);
        w = Math.Clamp(w, minWPx, maxW);
        h = Math.Clamp(h, minHPx, maxH);
        x = Math.Clamp(x, target.WorkArea.Left, target.WorkArea.Left + target.WorkArea.Width - w);
        y = Math.Clamp(y, target.WorkArea.Top, target.WorkArea.Top + target.WorkArea.Height - h);
        return (x, y, w, h);
    }

    private const int MarginDip = 24;

    /// <summary>恢复下限，但**不得超过那块屏实际给得出的最大尺寸**——表达式跟
    /// <see cref="ComputeStartupBounds"/> 末尾那两句 Clamp 同源，两处必须一起改。
    ///
    /// 少了这道「跟着屏幕一起夹」，下限在矮屏上就是一道永远迈不过去的门槛：1920×1080@175% 的
    /// 工作区只有约 617 DIP 高，而 Clamp 会把任何高度压到 maxH 以下——于是每次存盘存进去的高度
    /// 必然小于 RestoreMinHeightDip，下次启动这个分支永远不成立，「记住窗口位置」在这类屏上
    /// 永久失效，而且用户无论怎么拖都够不到那个门槛。原来的 1366×768@100% / 1920×1080@150%
    /// 两组测试都够得着（后者只富余 6px），所以没人发现。</summary>
    private static int RestoreFloorPx(double restoreDip, double minDip, double scale, int workAreaExtent)
    {
        int marginPx = (int)Math.Round(MarginDip * scale);
        int minPx = (int)Math.Round(minDip * scale);
        int maxPx = Math.Max(workAreaExtent - marginPx * 2, minPx);
        return Math.Min((int)Math.Round(restoreDip * scale), maxPx);
    }

    private void ApplyStartupBounds(nint h)
    {
        var monitors = MonitorProbe.GetMonitors();
        if (monitors.Count == 0) return;               // 不该发生，但别在起手这一步崩掉整个启动
        var (x, y, w, hgt) = ComputeStartupBounds(monitors, App.Cfg, Width, Height, MinWidth, MinHeight);
        var target = SwapPlanner.MonitorAt(new PointPx(x + w / 2, y + hgt / 2), monitors);
        MinWidth = Math.Min(MinWidthDip, target.WorkArea.Width / target.DpiScale);
        MinHeight = Math.Min(MinHeightDip, target.WorkArea.Height / target.DpiScale);
        SetWindowPos(h, 0, x, y, w, hgt, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        // 自查（--smoke/--shots）时不要落位：那两个开关已经把窗口停在屏幕外了，再按真实屏幕算一遍
        // 就等于把它搬到用户眼前。
        if (!App.InSelfCheck) ApplyStartupBounds(h);
        SetDarkTitlebar();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowBounds();
        // §10: 关闭按钮"最小化到托盘而非退出"是 CloseToTray 打开时才有的行为。关掉之后，ShutdownMode
        // 是 OnExplicitShutdown（没有主窗口时也不能因为窗口没了就自动退出——托盘图标还得活着），
        // 所以这里必须显式 Shutdown，否则进程会在没有任何窗口、也没有人叫它退出的状态下裸奔在后台。
        // 自查（--smoke/--shots）下两条分支都不能走：CloseToTray 默认是 true，照产品路径走会把
        // 每次 Close() 变成 Hide()——--shots 一轮下来十几扇 MainWindow 全都活着、全都还挂在
        // AppTheme.Changed 上，每翻一次主题就全体重绘一遍，越跑越慢；而 --smoke 声称的
        // 「构造并布局一遍就退出」其实从没真的关掉过主窗口。也不能顺势落到下面的 Shutdown：
        // 那会在截图跑到一半时把自查进程本身关掉。自查就是要 Close() 真的把这扇窗关掉。
        if (!App.InSelfCheck)
        {
            if (App.Cfg.CloseToTray) { e.Cancel = true; Hide(); }
            else Application.Current.Shutdown(0);
        }
        base.OnClosing(e);
    }

    // §window-bounds 只在 Normal 态存：最大化/最小化时的物理矩形不是用户想记住的"大小"，存下来
    // 下次会把窗口诡异地摆成铺满旧屏那么大。跳过这两态时，上一次 Normal 态存的值原样留着——不清空。
    private void SaveWindowBounds()
    {
        // 自查进程绝不写用户配置。这一条是承重的：--shots 会连开十几扇窗，每扇关闭时都会走到这里，
        // 少了它，一次截图就把用户的"上次窗口位置"覆盖成屏幕外的 -32000。
        if (App.InSelfCheck) return;
        if (WindowState != WindowState.Normal) return;
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0 || !GetWindowRect(h, out var r)) return;
        App.Cfg.WindowLeft = r.Left; App.Cfg.WindowTop = r.Top;
        App.Cfg.WindowWidth = r.Right - r.Left; App.Cfg.WindowHeight = r.Bottom - r.Top;
        SettingsStore.Save(SettingsStore.DefaultPath, App.Cfg);
    }

    private void Refresh()
    {
        _monitors = MonitorProbe.GetMonitors();
        _windowCache = null;                    // 用户明确要求"重新看一眼"，缓存必须让路
        DrawMonitors();
    }

    /// <summary>显示器增减时由 App 的 DisplaySettingsChanged 调；任何入口搬完窗也由 App 订阅的
    /// Router.Executed 调（见 App.OnStartup，只在真有窗口被搬动时才刷）。窗口没显示就不用管——
    /// 重新显示时 IsVisibleChanged 会自己刷一次。</summary>
    internal void RefreshMonitors()
    {
        if (IsVisible) Refresh();
    }

    // ---------- 开关与语言 ----------
    private void LoadToggles(bool inspectStartup)
    {
        if (inspectStartup) _ = RefreshStartupAsync();
        SkipFsBox.IsChecked = App.Cfg.SkipFullscreen;
        RescueBox.IsChecked = App.Cfg.RescueOnDisplayChange;
        TrayBox.IsChecked = App.Cfg.CloseToTray;
        UpdateChk.IsChecked = App.Cfg.CheckUpdates;

        LangBox.Items.Add(Strings.Get("Settings_Language_System"));
        foreach (var (native, _) in Languages.All) LangBox.Items.Add(native);
        LangBox.SelectedIndex = App.Cfg.Language is null ? 0
            : Array.FindIndex(Languages.All, x => x.Code == Languages.Normalize(App.Cfg.Language)) + 1;
        _lastLangIndex = LangBox.SelectedIndex;   // 反悔时回退到这里（见 ApplyLangChoice）
    }

    private async void OnToggle(object sender, RoutedEventArgs e)
    {
        if (sender == StartupBox || sender == ElevatedStartupBox)
        {
            if (StartupRepair is not null) UpdateStartupRepair();
            if (!_loaded) return;
            try { await ApplyStartupMode(); }
            catch (Exception ex)
            {
                App.Log("自启设置", ex);
                NotificationOverlay.Show(Strings.Lf("Startup_Failed", ex.Message), isError: true);
            }
            return;
        }
        if (!_loaded) return;
        App.Cfg.SkipFullscreen = SkipFsBox.IsChecked == true;
        App.Cfg.RescueOnDisplayChange = RescueBox.IsChecked == true;
        App.Cfg.CloseToTray = TrayBox.IsChecked == true;
        App.Cfg.CheckUpdates = UpdateChk.IsChecked == true;
        SettingsStore.Save(SettingsStore.DefaultPath, App.Cfg);
    }

    private void OnOpenUpdates(object sender, RoutedEventArgs e)
    {
        var menu = UpdatesMenu.ContextMenu;
        menu.PlacementTarget = UpdatesMenu;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>手动检查更新：拉 GitHub 的最新 Release，比版本，有新版就下载、核对校验值、
    /// 解压，然后**把新程序在哪说清楚**。
    /// <para>结果走提示牌（程序里所有对外消息都走它）。新版本那张卡是可点的：点了直接打开
    /// 那个文件夹——路径不必抄，卡会自己消失。</para>
    /// <para>正在跑的程序**不换**：Windows 锁着运行中的 exe，覆写会撞共享冲突，还会留下半个
    /// 装坏的程序。新版本解压到自己的文件夹里，换不换是用户的事——先把旧的关掉。</para></summary>
    private async void OnCheckUpdateNow(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        var busy = CheckUpdateBtn.Header;
        CheckUpdateBtn.Header = Strings.Get("Update_Checking");
        try
        {
            var outcome = await UpdateService.RunAsync(AppVersion());
            switch (outcome.Status)
            {
                case UpdateStatus.Ready:
                    NotificationOverlay.Show(
                        Strings.Lf("Update_Ready", outcome.Version ?? "", outcome.ExePath ?? ""),
                        actionable: true, isError: false, onClick: () => OpenFolder(outcome.ExePath));
                    break;
                case UpdateStatus.VerifyFailed:
                    // 下载的东西跟发布页给的校验值对不上，已经丢弃了。这件事得说出来：
                    // 静悄悄地什么都不做，读起来就是「没有新版本」。
                    NotificationOverlay.Show(Strings.Get("Update_VerifyFailed"), actionable: false, isError: true);
                    break;
                case UpdateStatus.UpToDate:
                    NotificationOverlay.Show(Strings.Get("Update_Latest"), actionable: false, isError: false);
                    break;
                default:
                    NotificationOverlay.Show(Strings.Get("Update_Failed"), actionable: false, isError: true);
                    break;
            }
        }
        catch
        {
            // 检查失败不是灾难，也绝不该把程序带崩——如实说一句「稍后重试」就收工。
            NotificationOverlay.Show(Strings.Get("Update_Failed"), actionable: false, isError: true);
        }
        finally
        {
            CheckUpdateBtn.Header = busy;
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    /// <summary>打开解压出来的新程序所在的文件夹。internal：开机检查更新那条路也要给同一张
    /// 可点击的提示卡（见 App.CheckForUpdatesOnStartup），两个入口不能一个能点一个不能。</summary>
    internal static void OpenFolder(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>本程序自己的版本号，跟「关于」里显示的一致。</summary>
    internal static string AppVersion()
    {
        var v = typeof(MainWindow).Assembly.GetName().Version;
        return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private bool _applyingStartup;
    private StartupState? _startupState;
    private StartupMode? _startupDraft;
    private readonly Func<StartupState?> _readStartup;
    private readonly Func<StartupOperation, Task<StartupResult>> _changeStartup;

    private StartupMode SelectedStartupMode => StartupBox.IsChecked != true ? StartupMode.Off
        : ElevatedStartupBox.IsChecked == true ? StartupMode.Administrator : StartupMode.Plain;

    private bool CanRepairStartup() => !_applyingStartup &&
        _startupState is { NeedsRepair: true } state && SelectedStartupMode == state.Mode;

    private void UpdateStartupRepair() => StartupRepair.IsEnabled = CanRepairStartup();

    private async Task ReadStartupStateAsync(StartupMode? draft = null)
    {
        ShowStartupState(null, draft);
        StartupRefresh.IsEnabled = false;
        try
        {
            ShowStartupState(await Task.Run(_readStartup), draft);
        }
        catch (Exception ex)
        {
            App.Log("Read startup state", ex);
        }
        finally { StartupRefresh.IsEnabled = true; }
    }

    private void ShowStartupState(StartupState? state, StartupMode? draft = null)
    {
        _startupState = state;
        _startupDraft = state is null ? draft : null;
        var selectedMode = draft ?? state?.Mode ?? StartupMode.Off;
        StartupBox.IsChecked = selectedMode != StartupMode.Off;
        ElevatedStartupBox.IsChecked = selectedMode == StartupMode.Administrator;
        StartupBox.IsEnabled = _startupState is not null;
        ElevatedStartupBox.IsEnabled = StartupBox.IsEnabled && StartupBox.IsChecked == true;
        StartupRefresh.Visibility = _startupState is null ? Visibility.Visible : Visibility.Collapsed;
        StartupRepair.Visibility = _startupState is { NeedsRepair: true } ? Visibility.Visible : Visibility.Collapsed;
        UpdateStartupRepair();
    }

    private async void RefreshStartup_Click(object sender, RoutedEventArgs e) => await RefreshStartupAsync();

    internal async Task RefreshStartupAsync()
    {
        if (_applyingStartup) return;
        var selectedMode = SelectedStartupMode;
        var draft = _startupState is { } confirmed
            ? selectedMode != confirmed.Mode ? selectedMode : (StartupMode?)null
            : _startupDraft;
        _applyingStartup = true;
        try { await ReadStartupStateAsync(draft); }
        finally
        {
            _applyingStartup = false;
            UpdateStartupRepair();
        }
    }

    private async void RepairStartup_Click(object sender, RoutedEventArgs e) => await ApplyStartupMode(repair: true);

    internal async Task ApplyStartupMode(bool repair = false)
    {
        if (_applyingStartup || _startupState is not { } state || (repair && !CanRepairStartup())) return;
        var mode = SelectedStartupMode;
        _applyingStartup = true;
        StartupBox.IsEnabled = ElevatedStartupBox.IsEnabled = StartupRepair.IsEnabled = false;
        try
        {
            var operation = mode switch
            {
                StartupMode.Off => StartupOperation.Uninstall,
                StartupMode.Plain => StartupOperation.Plain,
                _ => repair || state.HasAdministratorTask ? StartupOperation.Repair : StartupOperation.Install
            };
            var result = await _changeStartup(operation);
            if (result.Outcome is StartupOutcome.Failed or StartupOutcome.Uncertain)
            {
                App.Log("Change startup state", new IOException(result.Detail));
                NotificationOverlay.Show(Strings.Lf("Startup_Failed",
                    result.Detail?.Split('\n')[0] ?? ""), isError: true);
            }
            if (result.Outcome == StartupOutcome.Uncertain || result.Failure == StartupFailure.RollbackIncomplete)
            {
                ShowStartupState(null);
            }
            else await ReadStartupStateAsync();
        }
        finally
        {
            _applyingStartup = false;
            UpdateStartupRepair();
        }
    }

    /// <summary>确认框与重启的注入缝：测试替身用（同 <see cref="ApplyStartupMode"/> 把 UAC 结果
    /// 当输入处理的路子）。生产路径就是这两行默认值。</summary>
    internal Func<Window, string, bool> ConfirmBox = (owner, message) => ConfirmDialog.Confirm(owner, message);
    internal Action RestartApp = () => App.RestartSelf();

    private int _lastLangIndex;
    private bool _applyingLang;   // 挡住程序化回退时再进一遍 SelectionChanged

    /// <summary>语言下拉的取舍：**先问，确认了才落盘**。原来反过来——先写
    /// settings.json 再弹「现在重启？」，于是点「取消」的人两头都被骗：下拉框停在新语言上而界面
    /// 还是旧的（看着像没生效），配置却已经改了（下次开机真的换）。跟 UAC 被拒要把复选框拨回
    /// 真实状态是同一条规矩：界面说的必须是系统里真的。</summary>
    internal void ApplyLangChoice(int selectedIndex)
    {
        string? lang = selectedIndex <= 0 ? null : Languages.All[selectedIndex - 1].Code;
        if (lang == App.Cfg.Language) { _lastLangIndex = selectedIndex; return; }
        if (ConfirmBox(this, Strings.Get("Settings_RestartPrompt")))
        {
            App.Cfg.Language = lang;
            SettingsStore.Save(SettingsStore.DefaultPath, App.Cfg);
            _lastLangIndex = selectedIndex;
            RestartApp();
            return;
        }
        _applyingLang = true;
        try { LangBox.SelectedIndex = _lastLangIndex; }   // 反悔 = 什么都没发生过
        finally { _applyingLang = false; }
    }

    private void OnLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _applyingLang) return;
        ApplyLangChoice(LangBox.SelectedIndex);
    }
}
