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

    /// <summary>首次启动时给地图、七行动作和侧栏留出空间。小屏由 ComputeStartupBounds 夹取。</summary>
    public const double DefaultWidthDip = 1120, DefaultHeightDip = 900;

    /// <summary>拖拽下限。480 不是随手挑的富余值，是被一块真实屏幕逼出来的硬下限：
    /// 1366×768 @150%（Windows 确实允许，视力不好的人会这么设）的工作区换算成 DIP 只有 480 高。
    ///
    /// 试过提到 560——理由是 480 上这扇窗怎么摆都不体面——当场被 MainWindowBoundsTests 那档
    /// "1366x768@150%" 顶回来：下限比该屏能给出的最大高度还大，Clamp 的 min 超过 max 直接抛。
    /// 小屏减少总览高度，为录制区留出至少两行。</summary>
    public const double MinWidthDip = 760, MinHeightDip = 480;

    /// <summary>恢复上次尺寸的下限，比拖拽下限高，见 ComputeStartupBounds。</summary>
    public const double RestoreMinWidthDip = 860, RestoreMinHeightDip = 620;

    private const double SettingsWidth = 332, PanelGap = 20;
    // Allow for one action column, the window margins and a vertical scrollbar.
    private bool FitsSidebar => ActualWidth >= SettingsWidth + PanelGap + TwoColumnMinWidth / 2 + 90;

    private void UpdateSettingsView()
    {
        bool narrow = !FitsSidebar;
        bool open = SettingsToggle.IsChecked == true;
        bool replace = narrow && open;
        if ((replace && ActionsPane.IsKeyboardFocusWithin) || (!open && SettingsBody.IsKeyboardFocusWithin))
            SettingsToggle.Focus();
        var workspace = replace ? Visibility.Collapsed : Visibility.Visible;
        MapHeader.Visibility = LayoutCanvas.Visibility = ActionsPane.Visibility = ActionsHint.Visibility = workspace;
        var back = FlowDirection == FlowDirection.RightToLeft ? SymbolRegular.ArrowRight20 : SymbolRegular.ArrowLeft20;
        SettingsIcon.Symbol = replace ? back : SymbolRegular.Settings20;
        PanelIndicator.Visibility = workspace;
        ActionsTitle.Text = Strings.Get(replace ? "Settings_Title" : "Main_Actions");
        SettingsLabel.Text = Strings.Get(replace ? "Main_Actions" : "Settings_Title");
        System.Windows.Automation.AutomationProperties.SetName(SettingsToggle, SettingsLabel.Text);
        PanelIndicator.Symbol = open ? SymbolRegular.Dismiss16 : SymbolRegular.ChevronDown16;
        GestureHint.Visibility = replace || WindowsExpanded ? Visibility.Collapsed : Visibility.Visible;
        // Leave room for two complete rows at minimum height and seven at the default size.
        LayoutCanvas.Height = WindowsExpanded ? Math.Clamp(ActualHeight * .36, 150, 420)
            : Math.Clamp(90 + (ActualHeight - MinHeightDip) * .38, 90, 300);
        SettingsBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(SettingsBody, narrow ? 0 : 1);
        SettingsBody.Width = narrow ? double.NaN : SettingsWidth;
        SettingsBody.Margin = new Thickness(narrow ? 0 : PanelGap, 0, 0, 0);

        // The compact page uses both columns without reparenting the controls or losing edits.
        StartupColumn.Width = replace ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(StartupGroup, replace ? 1 : 0);
        Grid.SetRow(StartupGroup, replace ? 0 : 1);
        Grid.SetRowSpan(StartupGroup, replace ? 2 : 1);
        StartupGroup.Margin = new Thickness(replace ? PanelGap : 0, 0, 0, 10);
        Grid.SetRow(LanguageGroup, replace ? 1 : 2);
    }

    private void OnSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        UpdateSettingsView();
    }

    private void OnSettingsKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || SettingsToggle.IsChecked != true) return;
        SettingsToggle.IsChecked = false;
        SettingsToggle.Focus();
        e.Handled = true;
    }

    private List<MonitorInfo> _monitors = [];
    private readonly DispatcherTimer _cursorTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<int, MonitorCard> _cards = [];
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
        // The hint shares the remaining space with localized header controls.
        DropHint.SizeChanged += (_, e) => DropHint.Visibility =
            e.NewSize.Width < 120 ? Visibility.Hidden : Visibility.Visible;
        SetMapMode();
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
        SizeChanged += (_, _) => { UpdateSettingsView(); ArrangeBindings(); };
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
        foreach (var panel in new[] { ActionSurface, WindowGroup, StartupGroup, LanguageGroup })
        {
            panel.Background = AppTheme.Panel;
            panel.BorderBrush = AppTheme.Rule;
        }
        TableHeaders.SetValue(System.Windows.Controls.TextBlock.ForegroundProperty, AppTheme.Dim);
        StartupTie.BorderBrush = AppTheme.Rule;
        PanelIndicator.Foreground = AppTheme.Live;
        GestureIcon.Foreground = AppTheme.Live;
        GestureText.Foreground = AppTheme.Dim;
        ActionsHint.Foreground = AppTheme.Dim;
        MouseChordCaution.Foreground = AppTheme.Faint;
        UpdatesMenu.Foreground = AppTheme.Dim;
        MouseCautionGlyph.Content = MakeMouseGlyph(AppTheme.Faint, 12);
        DropHint.Foreground = AppTheme.Faint;
        RepoButton.Content = MakeGitHubGlyph(AppTheme.Faint); // 自绘图形，翻主题得重画；
                                                             // 用 Faint 跟同一行的提示文字同级
        SetDarkTitlebar();
        // 隐藏到托盘的窗口会在 IsVisibleChanged 里刷新，切主题时不必再枚举窗口和重建地图。
        if (IsVisible) DrawMonitors();
        // 动作行的分隔线和图标使用创建时的画刷，切换主题时要和面板同步。
        foreach (var row in ActionList.Items.OfType<Border>())
        {
            UpdateRowChrome(row);
            var children = ((Grid)row.Child).Children;
            foreach (var icon in children.OfType<Wpf.Ui.Controls.SymbolIcon>())
                icon.Foreground = AppTheme.Live;
            foreach (var label in children.OfType<System.Windows.Controls.TextBlock>())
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
        // 记住窗口位置是关窗的旁路，不是关窗本身。写不进去（目录只读、盘满、同步盘/杀软短暂占住文件）
        // 必须只是这一次没记住：异常从 OnClosing 逃出去时 WPF 已经把"正在关闭"的标记置上了，这扇窗
        // 从此再也关不掉——实测第一次 Close 抛、第二次连 OnClosing 都不再抬，用户只能走托盘退出或重启。
        // 失败写进 crash.log，跟地图刷新、通知这些旁路失败同一个去处。
        try { SettingsStore.Save(SettingsStore.DefaultPath, App.Cfg); }
        catch (Exception ex) { App.Log("窗口位置", ex); }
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
