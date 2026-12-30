using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WindowShuttle.App.I18n;
using WindowShuttle.Core;
using WindowShuttle.Core.Native;

namespace WindowShuttle.App;

public partial class MainWindow
{
    private int? _dragSourceMonitor;
    private Border? _dropMarker;
    private readonly Dictionary<int, UIElement> _cursorBadges = [];

    // ---------- 布局画布 ----------
    private void OnRefresh(object s, RoutedEventArgs e) => Refresh();

    private void OnIdentify(object s, RoutedEventArgs e) => OverlayWindow.ShowAll(shutdownAfter: false);

    /// <summary>项目仓库地址。ToolTip 的第二行和 OnOpenRepo 都从这里取——URL 字符串只有一个出处。</summary>
    public const string RepoUrl = "https://github.com/rockbenben/WindowShuttle";

    /// <summary>用系统默认浏览器打开仓库。UseShellExecute=true 是必须的：.NET 的 Process.Start
    /// 默认不走 shell，直接喂一个 http URL 会抛 Win32Exception（"系统找不到指定的文件"）。
    ///
    /// 包一层 try：浏览器关联坏掉、或者组策略禁掉了 shell 执行，都不该把整个应用带走——
    /// 打不开一个链接是小事，为它崩掉不是。</summary>
    private void OnOpenRepo(object s, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(RepoUrl)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception) { /* 打不开就算了 */ }
    }

    /// <summary>GitHub 的猫爪标记，自绘路径。不引字体图标包也不塞位图：这是全应用唯一一处需要
    /// 品牌图形的地方，为它多一个依赖或多一个资源文件都不划算；矢量路径还能跟着主题换色。</summary>
    private static System.Windows.Shapes.Path MakeGitHubGlyph(Brush fill) => new()
    {
        Width = 16, Height = 16, Fill = fill, Stretch = Stretch.Uniform,
        Data = Geometry.Parse(
            "M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49"
            + "-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82"
            + ".72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15"
            + "-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82"
            + ".44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48"
            + " 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.01 8.01 0 0 0 16 8c0-4.42-3.58-8-8-8z"),
    };

    private void OnCanvasSized(object s, SizeChangedEventArgs e) => DrawMonitors();

    internal readonly record struct DisplayArea(MonitorInfo M, double X, double Y, double W, double H);

    /// <summary>用统一物理像素坐标保留屏幕的左右、上下和空隙关系；缩放交给画布统一处理。</summary>
    internal static List<DisplayArea> EffectiveLayout(
        IReadOnlyList<MonitorInfo> monitors)
    {
        int left = monitors.Min(m => m.MonitorRect.Left);
        int top = monitors.Min(m => m.MonitorRect.Top);
        return [.. SwapPlanner.ByPosition(monitors).Select(m => new DisplayArea(
            m, (double)(m.MonitorRect.Left - left), (double)(m.MonitorRect.Top - top),
            (double)m.MonitorRect.Width, (double)m.MonitorRect.Height))];
    }

    private readonly OverviewApps _overviewApps = new();
    private List<WindowFacts>? _windowCache;
    private DateTime _windowCacheAt;
    private static readonly TimeSpan WindowCacheTtl = TimeSpan.FromMilliseconds(300);

    /// <summary>地图上那些窗口条目的数据源，带一个很短的缓存。
    ///
    /// 连续调整窗口大小会反复重画地图，避免每帧都枚举桌面上的所有窗口。
    /// 300ms 是"拖动过程中不重复枚举，但松手后一眼就能看到新窗口"的折中；点「刷新」和显示器变化
    /// 都会主动作废它（见 Refresh），所以用户要的"现在就重新看一眼"永远是准的。</summary>
    private List<WindowFacts> ProbeWindowsCached()
    {
        if (_windowCache is not null && DateTime.UtcNow - _windowCacheAt < WindowCacheTtl) return _windowCache;
        _windowCacheAt = DateTime.UtcNow;
        _overviewApps.BeginSnapshot();
        // 走 SelectMovable 而不是只按 IsMovable 筛：那才是这个应用对"哪些窗口允许搬"的唯一口径，
        // 它比 IsMovable 多两道闸——无响应窗口、以及开着「跳过全屏」时的全屏应用。
        //
        // 少了这两道，地图会把它们画成可拖的卡片，而拖过去必然落空：落点那条路（RunMoveWindowTo）
        // 会照 SelectMovable 把它们滤掉，用户得到的是一句「没有可搬运的窗口」——指着自己眼前那张
        // 卡片说没有窗口。与其事后解释，不如一开始就别画：画出来的每一张卡片都真的搬得动。
        return _windowCache = SwapPlanner.SelectMovable(
            WindowProbe.GetWindows(), _monitors, App.Cfg.SkipFullscreen).Movable;
    }

    private void DrawMonitors()
    {
        if (!_loaded || _monitors.Count == 0 || LayoutCanvas.Visibility == Visibility.Collapsed) return;
        if (LayoutCanvas.ActualWidth >= 50) RenderMap(ProbeWindowsCached());
    }

    // --shots also uses this path with a repeatable set of window titles and locations.
    internal void RenderMap(IReadOnlyList<WindowFacts> windows, IReadOnlyDictionary<nint, string>? samples = null)
    {
        double cw = LayoutCanvas.ActualWidth;

        var layout = EffectiveLayout(_monitors);
        double h = LayoutCanvas.ActualHeight;
        if (h < 20 || cw < 50) return;
        LayoutCanvas.Children.Clear();
        _cards.Clear();
        _cursorBadges.Clear();
        _dropMarker = null;
        _previewGlyph = null;

        var byMonitor = windows.ToLookup(w => SwapPlanner.OwnerIndex(w, _monitors));
        var groups = layout.Select(e => byMonitor[e.M.Index].ToArray()).ToArray();
        var counts = groups.Select(g => g.Length).ToArray();
        var repeatedTitles = WindowsExpanded
            ? windows.CountBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .Where(pair => pair.Value > 1).Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var areas = WindowsExpanded ? CardAreas(layout, counts, cw, h) : OverviewAreas(layout, cw, h);
        for (int i = 0; i < layout.Count; i++)
        {
            var m = layout[i].M;
            var (area, columns) = areas[i];
            var card = WindowsExpanded
                ? BuildCard(m, area.Width, area.Height, groups[i], columns, repeatedTitles, samples)
                : BuildOverview(m, area, groups[i], samples);
            card.Width = area.Width;
            card.Height = area.Height;
            Canvas.SetLeft(card, area.Left);
            Canvas.SetTop(card, area.Top);
            LayoutCanvas.Children.Add(card);
            _cards[m.Index] = card;
        }
        if (WindowsExpanded) ApplyWindowFilter();
        // 零窗口时的空态交代：几张干净的空卡读起来像「这工具不认我的窗口」，
        // 而真相多半是「跳过全屏」把它们滤掉了——这话得此刻在这块画布上说，而不是等用户按下
        // 快捷键换回一句「没有可搬运的窗口」。只在零条目时现身；关掉命中测试，不抢卡片的拖放落点。
        if (WindowsExpanded && windows.Count == 0)
        {
            var emptyNote = new TextBlock
            {
                Text = NoMovableNoteText(App.Cfg.SkipFullscreen),
                FontSize = 11.5, Foreground = AppTheme.Faint, IsHitTestVisible = false,
            };
            emptyNote.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(emptyNote, (cw - emptyNote.DesiredSize.Width) / 2);
            Canvas.SetTop(emptyNote, h - emptyNote.DesiredSize.Height - 4);
            LayoutCanvas.Children.Add(emptyNote);
        }
        HighlightCursorMonitor();
        ShowActionPreview(_previewAction);                     // 重画会清空画布，预览态得自己接回来
    }

    // 总览只用一种比例尺。留出细缝，让共边的屏幕仍然是两个清晰的点击目标。
    internal static (Rect Area, int Columns)[] OverviewAreas(
        IReadOnlyList<DisplayArea> layout, double width, double height)
    {
        double w = layout.Max(e => e.X + e.W), h = layout.Max(e => e.Y + e.H);
        double scale = Math.Min(width / w, height / h);
        double left = (width - scale * w) / 2, top = (height - scale * h) / 2;
        return layout.Select(e =>
        {
            double inset = Math.Min(2, scale * Math.Min(e.W, e.H) / 4);
            return (new Rect(left + scale * e.X + inset, top + scale * e.Y + inset,
                scale * e.W - 2 * inset, scale * e.H - 2 * inset), 1);
        }).ToArray();
    }

    private MonitorCard BuildOverview(MonitorInfo m, Rect area, WindowFacts[] windows,
        IReadOnlyDictionary<nint, string>? samples)
    {
        int position = SwapPlanner.PositionOf(m, _monitors);
        string resolution = $"{m.MonitorRect.Width} × {m.MonitorRect.Height}";
        string scale = $"{m.DpiScale:P0} · {m.RefreshHz} Hz";
        string tip = $"{Strings.Lf("Map_OverviewTip", position, windows.Length)}\n{resolution} · {scale} · {Strings.Lf("Map_SystemIndex", m.Index)}";
        var button = new Wpf.Ui.Controls.Button
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ToolTip = tip, Content = OverviewContent(m, position, resolution, scale, area, windows, samples),
        };
        AutomationProperties.SetName(button, m.IsPrimary ? $"{tip} · {Strings.Get("Badge_Primary")}" : tip);
        AutomationProperties.SetAutomationId(button, $"MonitorOverview_{m.Index}");
        button.Click += (_, _) =>
        {
            WindowsExpanded = true;
            UpdateLayout();
            if (_cards.GetValueOrDefault(m.Index) is ExpandedCard selected)
            {
                FrameworkElement target = selected.Titles.Children.OfType<WindowChip>().FirstOrDefault()
                    ?? (FrameworkElement)selected.Scroll;
                if (IsActive) target.Focus();
                target.BringIntoView();
            }
        };
        return new MonitorCard(m.Index) { Child = button };
    }

    internal static (Rect Area, int Columns)[] CardAreas(
        IReadOnlyList<DisplayArea> layout,
        int[] counts, double width, double height)
    {
        const double gap = 8, padding = 20, minTitleWidth = 184;
        int n = layout.Count;
        // Only redistribute a contiguous row. Scaling each axis uniformly elsewhere
        // keeps gaps, shared edges and staggered or stacked screens in their places.
        bool row = (layout.All(e => e.Y == 0) || layout.All(e => e.Y + e.H == layout[0].Y + layout[0].H))
            && Enumerable.Range(1, n - 1).All(i => layout[i - 1].X + layout[i - 1].W == layout[i].X);
        if (!row || width <= n * (padding + gap))
        {
            double sx = width / layout.Max(e => e.X + e.W);
            double sy = height / layout.Max(e => e.Y + e.H);
            return layout.Select(e => (
                new Rect(e.X * sx, e.Y * sy, e.W * sx, e.H * sy),
                Math.Max(1, (int)((e.W * sx - padding) / minTitleWidth)))).ToArray();
        }

        // Start with one drop target per screen. Add a column only where a list
        // would scroll, and stop before additional columns make titles too short.
        double usable = width - (n - 1) * gap - n * padding;
        var columns = Enumerable.Repeat(1, n).ToArray();
        int total = n;
        // Estimate the visible lines from the header, insets and a single-line title
        // with its gap. The ScrollViewer handles rounding and taller system fonts.
        const double headerAndInsets = 56, titleRow = 29;
        int rows = Math.Max(1, (int)((height - headerAndInsets) / titleRow));
        while ((total + 1) * minTitleWidth <= usable)
        {
            int busiest = Enumerable.Range(0, n).MaxBy(i => (double)counts[i] / columns[i]);
            if (counts[busiest] <= rows * columns[busiest]) break;
            columns[busiest]++;
            total++;
        }

        var areas = new (Rect, int)[n];
        double x = 0;
        for (int i = 0; i < n; i++)
        {
            double w = padding + usable * columns[i] / total;
            areas[i] = (new Rect(x, 0, w, height), columns[i]);
            x += w + gap;
        }
        return areas;
    }

    private class MonitorCard : Border
    {
        public MonitorCard(int index)
        {
            Tag = index;
            Background = AppTheme.Panel;
            CornerRadius = new CornerRadius(7);
            ClipToBounds = true;
        }
    }

    private sealed class ExpandedCard(int index, UniformGrid titles, ScrollViewer scroll, TextBlock count) : MonitorCard(index)
    {
        public UniformGrid Titles => titles;
        public ScrollViewer Scroll => scroll;
        public TextBlock CountLabel => count;
    }

    /// <summary>卡片内容按自己算出来的尺寸逐级降级，而不是画完让 ClipToBounds 去裁。上一版固定画
    /// 标号+分辨率+缩放比+刷新率，卡片一窄就把"2560 × 1440"截成"2560 × 1"——半截数字比没有数字更糟，
    /// 它看起来像一个真实存在的、错的值。</summary>
    private MonitorCard BuildCard(MonitorInfo m, double cardW, double cardH, WindowFacts[] wins, int columns,
        HashSet<string> repeatedTitles, IReadOnlyDictionary<nint, string>? samples)
    {
        var header = new Grid { Margin = new Thickness(10, 7, 8, 5) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 地图上唯一用 Bahnschrift 的地方：屏幕编号。这是 Windows 自带的 DIN 系标牌字，路牌和站台号用的
        // 就是这一类——而屏幕编号恰好就是一个指路用的数字。这块地图只在这一处用它，别处一概不用，
        // 它才保得住"看见这个字形＝这是屏几"的辨识度。ASCII 数字，不存在缺中文字形的问题。
        // （浮层那块大号数字和键帽词条也用同一支字，但那是另两处自有出处，见 MainWindow.xaml.cs
        //  的 SignFont 说明——"同一支字"和"同一处用"是两件事。）
        //
        // 这个数字是**排列位次**（从左到右），不是 Windows 的显示设备编号。全应用寻址都用位次：
        // 命令行的 `--to <n>` 收的是它、「屏幕序号」闪的也是它。系统编号跟屏幕摆在
        // 哪儿没关系（这台机器物理上就是 2 | 1 | 3），拿它当门牌号，用户得先在脑子里做一次翻译。
        // 系统编号没有丢，降到下面那行小字里，方便跟 Windows 显示设置对号。
        var idx = new TextBlock
        {
            Text = SwapPlanner.PositionOf(m, _monitors).ToString(),
            FontFamily = SignFont, FontWeight = FontWeights.SemiBold,
            FontSize = cardH >= 96 ? 30 : 24, Foreground = m.IsPrimary ? AppTheme.Beam : AppTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, 0),
        };
        Grid.SetColumn(idx, 0);
        header.Children.Add(idx);

        // Reserve the badge even when the pointer is elsewhere, so crossing a monitor
        // boundary cannot turn a complete resolution into a misleading partial number.
        var badge = m.IsPrimary
            ? MakeBadge(Strings.Get("Badge_Primary"), AppTheme.Beam)
            : MakeBadge(Strings.Get("Badge_Cursor"), AppTheme.Live);
        var count = new TextBlock
        {
            Text = wins.Length.ToString(), Margin = new Thickness(4, 0, 0, 0),
            Foreground = AppTheme.Dim, FontSize = 12,
        };
        var tally = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 2, 0),
        };
        tally.Children.Add(new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = Wpf.Ui.Controls.SymbolRegular.WindowMultiple20, FontSize = 15, Foreground = AppTheme.Dim,
        });
        tally.Children.Add(count);
        var free = new Size(double.PositiveInfinity, double.PositiveInfinity);
        idx.Measure(free);
        badge.Measure(free);
        tally.Measure(free);
        double remaining = cardW - header.Margin.Left - header.Margin.Right - idx.DesiredSize.Width - 4;
        if (badge.DesiredSize.Width <= remaining)
        {
            remaining -= badge.DesiredSize.Width;
            if (!m.IsPrimary)
            {
                badge.Visibility = Visibility.Collapsed;
                _cursorBadges[m.Index] = badge;
            }
            Grid.SetColumn(badge, 2);
            header.Children.Add(badge);
        }

        var meta = new StackPanel { Margin = new Thickness(9, 2, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var resolution = new TextBlock
        {
            Text = $"{m.MonitorRect.Width} × {m.MonitorRect.Height}",
            FontFamily = MonoFonts, FontSize = 11, Foreground = AppTheme.Ink,
        };
        resolution.Measure(free);
        double specWidth = resolution.DesiredSize.Width + meta.Margin.Left + meta.Margin.Right;
        // Resolution has priority over the count, and the count over secondary specs.
        double roomForCount = remaining >= specWidth ? remaining - specWidth : remaining;
        if (roomForCount >= tally.DesiredSize.Width)
        {
            remaining -= tally.DesiredSize.Width;
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(tally, 3);
            header.Children.Add(tally);
        }
        if (remaining >= specWidth)
        {
            meta.Children.Add(resolution);
            var detail = new TextBlock
            {
                Text = $"{m.DpiScale:P0} · {m.RefreshHz} Hz · {Strings.Lf("Map_SystemIndex", m.Index)}",
                FontFamily = MonoFonts, FontSize = 10, Foreground = AppTheme.Faint,
                Margin = new Thickness(0, 1, 0, 0),
            };
            detail.Measure(free);
            if (cardH >= 88 && detail.DesiredSize.Width + meta.Margin.Left + meta.Margin.Right <= remaining)
                meta.Children.Add(detail);
            Grid.SetColumn(meta, 1);
            header.Children.Add(meta);
        }

        var chips = new UniformGrid { Columns = columns, VerticalAlignment = VerticalAlignment.Top };
        foreach (var win in wins) chips.Children.Add(BuildChip(win, m.Index, samples, repeatedTitles.Contains(win.Title)));
        var chipsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = chips, Padding = new Thickness(9, 0, 7, 7),
        };

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(chipsScroll);

        var card = new ExpandedCard(m.Index, chips, chipsScroll, count) { AllowDrop = true, Child = body };
        card.PreviewDragOver += (_, e) =>
        {
            bool accepts = _dragSourceMonitor is int source && source != m.Index;
            ShowDropTarget(accepts ? card : null);
            e.Effects = accepts ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        card.PreviewDragLeave += (_, _) => ShowDropTarget(null);
        card.PreviewDrop += OnCardDrop;
        // Border has no automation peer of its own by default; an AutomationId lets an external,
        // DPI-aware UIA harness find each card and read its real screen bounds for a layout check
        // (see docs/manual-checks.md) without adding any test-only UI or behaviour.
        AutomationProperties.SetAutomationId(card, $"MonitorCard_{m.Index}");
        return card;
    }

    private static Border MakeBadge(string text, SolidColorBrush color)
    {
        return new Border
        {
            Background = AppTheme.Tint(color, 0x24),
            // 0xB3 而不是更淡的 alpha：低 alpha 的染色边框混到 Panel 底色里会退回背景，两个主题下
            // 实测都到不了 3:1 的非文本底线。
            BorderBrush = AppTheme.Tint(color, 0xB3),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(99),
            Padding = new Thickness(7, 2, 7, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontSize = 10, Foreground = color },
        };
    }

    /// <summary>Enter 键在窗口条目上的动作：把那扇窗带到前台。测试缝——
    /// 真按 SetForegroundWindow 会在测试里抢走跑测试的人的前台。生产路径能成，恰因为
    /// 按下那一刻前台是我们自己的窗口：前台锁只罚后台进程。Core 的 Win32 是 internal，
    /// 这里自带一份 P/Invoke（本类已有 DWM/user32 的先例）。</summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    internal static Func<nint, bool> RaiseWindow = SetForegroundWindow;

    private sealed class WindowChip(nint hwnd, string title, string processName) : Border
    {
        internal string AppName { get; set; } = "";

        internal bool Matches(string query) =>
            title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            processName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            AppName.Contains(query, StringComparison.OrdinalIgnoreCase);

        internal void ActivateWindow() => RaiseWindow(hwnd);

        protected override AutomationPeer OnCreateAutomationPeer() => new WindowChipAutomationPeer(this);
    }

    private sealed class WindowChipAutomationPeer(WindowChip chip) : FrameworkElementAutomationPeer(chip), IInvokeProvider
    {
        protected override string GetClassNameCore() => nameof(WindowChip);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;

        public override object GetPattern(PatternInterface pattern)
            => pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);

        public void Invoke()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            chip.Dispatcher.BeginInvoke(chip.ActivateWindow);
        }
    }

    internal Border BuildChip(WindowFacts w, int sourceMonitor, IReadOnlyDictionary<nint, string>? samples = null,
        bool repeatedTitle = false)
    {
        string? path = _overviewApps.Resolve(w, samples).Path;
        string processName = System.IO.Path.GetFileName(path) ?? "";
        var appLabel = repeatedTitle ? new TextBlock
        {
            FontSize = 11, Foreground = AppTheme.Dim, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 0, 0),
        } : null;
        var grip = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,1 V11 M5,1 V11"),
            StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 1, 1 },
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = w.ShowState == ShowState.Maximized ? AppTheme.Beam : AppTheme.Faint,
        };
        var text = new TextBlock
        {
            Text = ClipChipTitle(w.Title), VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12, Foreground = w.ShowState == ShowState.Minimized ? AppTheme.Dim : AppTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var chip = new WindowChip(w.Hwnd, w.Title, processName)
        {
            Background = AppTheme.Room, BorderBrush = AppTheme.ChipBorder,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 4, 4), Cursor = Cursors.Hand,
            Tag = w.Hwnd,
            Focusable = true,
            ToolTip = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
        };
        AutomationProperties.SetName(chip, w.Title);
        var icon = AppIcon(path, SetAppName, samples != null);
        // Keep the full-title tooltip and drag target on the row, including over the icon.
        icon.IsHitTestVisible = false;
        icon.Focusable = false;
        icon.Margin = new Thickness(0, 0, 6, 0);
        chip.Child = MakeChipContent(grip, icon, text, appLabel);

        void SetAppName(string name)
        {
            chip.AppName = name;
            if (appLabel != null) appLabel.Text = name;
            string app = processName.Length == 0 ? name : $"{name} · {processName}";
            AutomationProperties.SetHelpText(chip, app);
            ((TextBlock)chip.ToolTip).Text = $"{w.Title}\n{app}\n{Strings.Get("Chip_EnterTip")}";

            // A description can arrive after typing. Only reveal matches in the current map.
            if (chip.Visibility == Visibility.Collapsed && chip.Matches(WindowSearch.Text.Trim()) &&
                LayoutCanvas.IsAncestorOf(chip))
                ApplyWindowFilter(resetScroll: false);
        }

        Point press = default;
        chip.MouseLeftButtonDown += (_, e) =>
        {
            press = e.GetPosition(chip);
            chip.CaptureMouse();
        };
        chip.MouseLeftButtonUp += (_, _) => chip.ReleaseMouseCapture();
        chip.MouseMove += (_, e) =>
        {
            if (!chip.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(chip) - press;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            chip.ReleaseMouseCapture();
            _dragSourceMonitor = sourceMonitor;
            try { DragDrop.DoDragDrop(chip, new DataObject("windowshuttle-hwnd", w.Hwnd), DragDropEffects.Move); }
            finally
            {
                _dragSourceMonitor = null;
                ShowDropTarget(null);
            }
        };
        // 焦点光圈复用键位区录制态的词汇（Live 实描边 + 柔光）：Border 没有 Control 自带的
        // FocusVisualStyle，不自绘的话键盘焦点就完全不可见（实测）。用键盘焦点而不是逻辑焦点——
        // 鼠标点出来的焦点不该亮键盘的环。
        void Chrome()
        {
            bool on = chip.IsKeyboardFocused;
            chip.BorderBrush = on || chip.IsMouseOver ? AppTheme.Live : AppTheme.ChipBorder;
            chip.Effect = on ? new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = AppTheme.LiveColor, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.55,
            } : null;
        }
        chip.MouseEnter += (_, _) => Chrome();
        chip.MouseLeave += (_, _) => Chrome();
        chip.GotKeyboardFocus += (_, _) => Chrome();
        chip.LostKeyboardFocus += (_, _) => Chrome();
        // Enter = 带到前台；搬不搬、往哪搬仍归热键/手势管——这里不发明第二套搬运词汇。
        chip.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            chip.ActivateWindow();
        };
        return chip;
    }

    // Star columns give both labels a finite width for ellipsis, even for long CJK titles.
    private static Grid MakeChipContent(FrameworkElement grip, FrameworkElement icon, TextBlock text, TextBlock? appLabel)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(text, 2);
        grid.Children.Add(grip);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        if (appLabel != null)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(appLabel, 3);
            grid.Children.Add(appLabel);
        }
        return grid;
    }

    /// <summary>条目最多印 40 个字符；悬停提示给的是完整标题（见 ToolTip）。切的时候按
    /// **text element**（字素簇）数，不能按 UTF-16 下标切：代理对和组合字符会被劈成半个，
    /// 窗口标题里的 emoji（浏览器、编辑器、聊天工具都会带）正好卡在这一刀上，界面上留下一个
    /// 替换字形。标题短于 40 个单位时直接原样返回。</summary>
    private static string ClipChipTitle(string title)
    {
        if (title.Length <= 40) return title;
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(title);
        return starts.Length <= 40 ? title : title[..starts[40]] + "…";
    }

    // A non-interactive overlay keeps drag events on the destination, even over a title.
    internal void ShowDropTarget(Border? card)
    {
        if (ReferenceEquals(_dropMarker?.Tag, card)) return;
        if (_dropMarker is not null) LayoutCanvas.Children.Remove(_dropMarker);
        _dropMarker = null;
        if (card is null) return;
        var label = new Border
        {
            Background = AppTheme.Room, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Strings.Get("Map_DropHere"), Foreground = AppTheme.Live, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FlowDirection = Strings.Flow,
            },
        };
        _dropMarker = new Border
        {
            Tag = card, Width = card.Width, Height = card.Height, CornerRadius = card.CornerRadius,
            BorderBrush = AppTheme.Live, BorderThickness = new Thickness(3),
            Background = AppTheme.Tint(AppTheme.Live, 0x35), IsHitTestVisible = false,
            Child = label, ClipToBounds = true,
        };
        Canvas.SetLeft(_dropMarker, Canvas.GetLeft(card));
        Canvas.SetTop(_dropMarker, Canvas.GetTop(card));
        Panel.SetZIndex(_dropMarker, 20);
        LayoutCanvas.Children.Add(_dropMarker);
    }

    private void OnCardDrop(object sender, DragEventArgs e)
    {
        var card = (Border)sender;
        ShowDropTarget(null);
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_dragSourceMonitor is not int source || source == (int)card.Tag ||
            e.Data.GetData("windowshuttle-hwnd") is not nint hwnd) return;
        e.Effects = DragDropEffects.Move;
        // 带上自己的句柄：搬过去的窗该露出来，但不能盖住用户此刻还拖着的这张地图（MovePlan.KeepBelow）。
        App.Router.MoveWindowTo(hwnd, (int)card.Tag,
            new System.Windows.Interop.WindowInteropHelper(this).Handle);
        // 搬运之后的地图重画由 App 订阅 Router.Executed 负责（见 App.OnStartup，只在真有窗口搬动时）；
        // 显示器增减那条由 OnDisplaySettingsChanged 负责。这里不再自己调 Refresh。
    }

    /// <summary>零窗口时地图上的那句空态交代。「全屏被跳过」这半句只在开关真的
    /// 开着时才接上——把不存在的原因讲出来也是谎。</summary>
    internal static string NoMovableNoteText(bool skipFullscreen)
        => Strings.Get("Main_NoMovableChips") + (skipFullscreen ? Strings.Get("Main_NoMovableChips_Skip") : "");

    private void HighlightCursorMonitor()
    {
        if (_cards.Count == 0) return;
        var cur = SwapPlanner.MonitorAt(WindowProbe.GetCursor(), _monitors);
        _cursorMonitorIndex = cur.Index;
        foreach (var (idx, card) in _cards)
        {
            var m = _monitors.First(mm => mm.Index == idx);
            bool isCursor = idx == cur.Index;
            card.BorderBrush = isCursor ? AppTheme.Live : m.IsPrimary ? AppTheme.PrimaryEdgeBrush : AppTheme.Edge;
            card.BorderThickness = new Thickness(isCursor ? 2 : m.IsPrimary ? 1.5 : 1);
            if (_cursorBadges.TryGetValue(idx, out var badge))
                badge.Visibility = isCursor ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
