using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using WindowShuttle.App.I18n;
using WindowShuttle.Core;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace WindowShuttle.App;

public partial class MainWindow
{
    /// <summary>动作卡的排列顺序：**按用得多少排**，不按枚举定义顺序。
    ///
    /// 原来的顺序是围绕"整屏互换是主打"排的，于是最常用的按方向送屏排在第 5，而它上面两个
    /// （送去主屏、送去下一块屏）出厂根本没绑定——一屏列表里，最该先看见的那个反而在中间。
    ///
    /// 这个顺序还顺带把出厂手势表编码进了两列布局（行优先填充）：
    ///
    ///     按方向送屏   撤销        ← Ctrl+右键 / Ctrl+中键
    ///     对调最前窗口 整屏互换     ← Alt+右键  / Alt+中键
    ///     送去主屏     全部收拢     ← 出厂未绑；而且它俩本来就是同一件事的单扇版和整屏版
    ///     送去下一块屏
    ///
    /// 左列全是"对一扇窗做事"，右列全是"一次动一堆"，跟手势那两个轴是同一件事。所以
    /// 对调最前窗口排在整屏互换前面，不是因为它更常用（多半不是），而是因为拆开这一行会把
    /// 这张对照表打散——两者同在一行，谁都没被埋掉，代价比收益小。
    ///
    /// 出厂没绑定的三个沉到底部：它们不是次要功能，只是"你可以自己加"的那一类。</summary>
    internal static readonly string[] ActionKeys =
        ["ToDirection", "Undo", "SwapTop", "Swap",
         "ToPrimary", "Gather", "ToNext"];

    private readonly Dictionary<string, Border> _caps = [];

    /// <summary>刚成功录到/清空的键位：焦点还留在它上面（Tab 不丢位置），但不再监听新的组合键
    /// （Delete/Backspace 例外，仍可直接清空，见 OnHotkeyRecord）。否则下一次按键会静默改绑；
    /// 点它一下才重新进入录制。</summary>
    private readonly HashSet<Border> _hotkeyRecordingSuppressed = [];

    // 俄语最长动作名实测 260 DIP。每组另留 24 给内边距，两个 116 给键位，
    // 加上取整余量共 520。按滚动条内的实际宽度分组。
    internal const double TwoColumnMinWidth = 1040, ThreeColumnMinWidth = 1560;

    /// <summary>动作卡的列数，由 <see cref="OnActionsResized"/> 按可用宽度写，ItemsPanel 里的
    /// UniformGrid 绑它。做成依赖属性而不是在 SizeChanged 里顺着视觉树去摸那个 UniformGrid：
    /// ItemsPanel 是模板展开出来的，第一次 SizeChanged 触发时它在不在树上取决于布局时序，摸不到
    /// 就只能等下一次 SizeChanged——而尺寸不再变的话根本没有下一次，实测就是这样卡在单列的。
    /// 绑定没有这个时序问题：值先写在这里，模板什么时候展开、什么时候取。</summary>
    public static readonly DependencyProperty ActionColumnsProperty = DependencyProperty.Register(
        nameof(ActionColumns), typeof(int), typeof(MainWindow), new PropertyMetadata(1));

    public int ActionColumns
    {
        get => (int)GetValue(ActionColumnsProperty);
        set => SetValue(ActionColumnsProperty, value);
    }

    private const double IconSize = 34, IconGap = 12;

    // ---------- 动作行 + 快捷键/鼠标手势录制 ----------
    private void BuildActionRows()
    {
        foreach (var key in ActionKeys)
        {
            var icon = new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = key switch
                {
                    "ToDirection" => SymbolRegular.ArrowMove20,
                    "Undo" => SymbolRegular.ArrowUndo20,
                    "SwapTop" => SymbolRegular.WindowMultipleSwap20,
                    "Swap" => SymbolRegular.ArrowSwap20,
                    "ToPrimary" => SymbolRegular.Home20,
                    "Gather" => SymbolRegular.ArrowMoveInward20,
                    "ToNext" => SymbolRegular.DesktopArrowRight20,
                    _ => throw new ArgumentOutOfRangeException(nameof(key)),
                },
                FontSize = 20, Foreground = AppTheme.Live, Margin = new Thickness(0, 0, IconGap, 0),
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            };
            // 底色跟着图标切主题，透明度只作用在底色上。
            var tile = new Rectangle
            {
                Width = IconSize, Height = IconSize, RadiusX = 8, RadiusY = 8,
                Margin = icon.Margin, Opacity = 0.11, IsHitTestVisible = false,
            };
            tile.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(icon.Foreground)) { Source = icon });
            var mouseCap = BuildMouseCap(key);

            var name = new TextBlock
            {
                Text = Strings.Get($"Action_{ShortKey(key)}"),
                FontSize = 14, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            };
            // 描述用 Dim 而不是 Faint：它是这一行的正文（说明这个动作做什么），不是页脚提示。
            // 这个值必须跟 ApplyTheme 里翻主题时那一遍重刷保持一致——两边原来一支写 Faint、一支写
            // Dim，于是对比度测试按 Faint 解的那条"动作卡的描述"量的是一块屏幕上根本不出现的颜色。
            var desc = new TextBlock
            {
                Text = Strings.Get($"Action_{ShortKey(key)}_Desc"),
                FontSize = 11.5, Foreground = AppTheme.Dim,
                Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap,
            };

            var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRowSpan(tile, 2); Grid.SetRowSpan(icon, 2);
            Grid.SetColumn(name, 1);
            Grid.SetRow(desc, 1); Grid.SetColumn(desc, 1); Grid.SetColumnSpan(desc, 3);
            Grid.SetColumn(mouseCap, 3);
            grid.Children.Add(tile); grid.Children.Add(icon);
            grid.Children.Add(name);
            if (SettingsStore.AllowsHotkey(key))
            {
                var cap = BuildCap(key);
                Grid.SetColumn(cap, 2);
                grid.Children.Add(cap);
            }
            else
            {
                // 方向只能用手势表达。让动作名解释原因，避免显示无法录制的键位。
                var tip = Strings.Get("Hotkey_GestureOnly");
                var only = new TextBlock
                {
                    Text = Strings.Get("Table_GestureOnly"), FontSize = 12, Opacity = .72,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap, ToolTip = tip,
                };
                Grid.SetColumn(only, 2);
                grid.Children.Add(only);
                name.ToolTip = tip;
                AutomationProperties.SetHelpText(name, tip);
            }
            grid.Children.Add(mouseCap);
            grid.Children.Add(desc);

            var row = new Border
            {
                MinHeight = 55, Padding = new Thickness(12, 6, 12, 6),
                BorderThickness = new Thickness(0, 0, 0, 1), Child = grid,
            };
            row.MouseEnter += (_, _) => { UpdateRowChrome(row); ShowActionPreview(key); };
            row.MouseLeave += (_, _) => { UpdateRowChrome(row); ShowActionPreview(null); };
            row.GotFocus += (_, _) => { UpdateRowChrome(row); ShowActionPreview(key); };
            row.LostFocus += (_, _) => { UpdateRowChrome(row); ShowActionPreview(null); };
            UpdateRowChrome(row);
            ActionList.Items.Add(row);
        }
        ActionList.SizeChanged += OnActionsResized;
    }

    private static void UpdateRowChrome(Border row)
    {
        bool lit = row.IsMouseOver || row.IsKeyboardFocusWithin;
        row.Background = lit ? AppTheme.HoverBrush : Brushes.Transparent;
        row.BorderBrush = row.IsKeyboardFocusWithin ? AppTheme.Live : lit ? AppTheme.Edge : AppTheme.Rule;
    }

    private void OnActionsResized(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ArrangeBindings();
    }

    // On short screens repeat the header over each group. Measure inside the
    // scrollbar so adding a scrollbar never shifts the headings off the slots.
    private void ArrangeBindings()
    {
        if (ActionList.ActualWidth <= 0) return;
        ActionColumns = ActualHeight >= 760 ? 1 : ActionList.ActualWidth >= ThreeColumnMinWidth ? 3
            : ActionList.ActualWidth >= TwoColumnMinWidth ? 2 : 1;
        double width = ActionList.ActualWidth / ActionColumns;
        bool compact = ActualHeight < 590;
        bool roomy = compact || width >= 650;
        bool icons = width >= TwoColumnMinWidth / 2 + IconSize + IconGap;
        var slot = new GridLength(Math.Clamp((width - 288 - (icons ? IconSize + IconGap : 0)) / 2, 116, Math.Clamp(width * .235, 116, 242)));
        TableHeaders.Children.Clear();
        TableHeaders.Width = ActionList.ActualWidth;
        for (int i = 0; i < ActionColumns; i++)
        {
            var header = new Grid { Margin = new Thickness(12, 5, 12, 4) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = slot });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = slot });
            foreach (string label in new[] { "Table_Action", "Table_Keyboard", "Table_Mouse" })
            {
                var text = new TextBlock
                {
                    Text = Strings.Get(label), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = header.Children.Count == 0 ? TextAlignment.Left : TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(text, header.Children.Count);
                header.Children.Add(text);
            }
            TableHeaders.Children.Add(header);
        }
        foreach (var row in ActionList.Items.OfType<Border>())
        {
            var grid = (Grid)row.Child;
            row.MinHeight = compact ? 42 : 55;
            row.Padding = new Thickness(12, compact ? 3 : 6, 12, compact ? 3 : 6);
            grid.ColumnDefinitions[2].Width = grid.ColumnDefinitions[3].Width = slot;
            foreach (UIElement child in grid.Children)
            {
                if (Grid.GetColumn(child) == 0) child.Visibility = icons ? Visibility.Visible : Visibility.Collapsed;
                else if (Grid.GetColumn(child) >= 2) Grid.SetRowSpan(child, roomy ? 2 : 1);
                else if (Grid.GetRow(child) == 1)
                {
                    child.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                    Grid.SetColumnSpan(child, roomy ? 1 : 3);
                    row.ToolTip = compact ? ((TextBlock)child).Text : null;
                }
            }
        }
    }

    private static string ShortKey(string actionKey)
        => actionKey == "FixStraddling" ? "Fix" : actionKey;   // resx 键名映射

    /// <summary>键位壳。Border 自己不会造 AutomationPeer，读屏 Tab 进来只会听到空白——动作区的
    /// 键位格和手势格都是自绘的（键帽、虚线占位、鼠标记号全是图形），没有任何可读的名字。换成这
    /// 个子类只为一件事：让每一格各有一个按钮角色的 peer；视觉、悬停、点击进入录制、三态重画、
    /// Tab 顺序一律不动。</summary>
    private sealed class ActionSlot : Border
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new ActionSlotAutomationPeer(this);
    }

    private sealed class ActionSlotAutomationPeer(ActionSlot slot) : FrameworkElementAutomationPeer(slot)
    {
        protected override string GetClassNameCore() => nameof(ActionSlot);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }

    /// <summary>键位格/手势格的读屏名：动作名 + 当前绑定（空 = 未绑定）。键帽和鼠标记号是自绘
    /// 图形，读屏读不到；不拼上绑定的话，七个动作的键位格在 Tab 序列里会读成同一个动作名。
    /// HelpText 说这一格能做什么（按下组合键 / 点击录制手势），录制态的提示由
    /// <see cref="EnterRecordingChrome"/> 换成正在等按键的那句。</summary>
    private static void SetSlotAutomation(Border slot, string actionKey, string binding, string helpKey)
    {
        string bound = string.IsNullOrEmpty(binding) ? Strings.Get("Hotkey_Unbound") : binding;
        AutomationProperties.SetName(slot, $"{Strings.Get($"Action_{ShortKey(actionKey)}")}: {bound}");
        AutomationProperties.SetHelpText(slot, Strings.Get(helpKey));
    }

    private Border BuildCap(string actionKey)
    {
        var cap = NewCapShell(actionKey, new Thickness(2, 0, 2, 0));
        cap.PreviewKeyDown += OnHotkeyRecord;
        // 成功录到后焦点留在这格、但不再监听；再点它一下才是“我要重录”，不能靠焦点自动再武装。
        cap.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!cap.IsKeyboardFocusWithin) cap.Focus();
            else if (_hotkeyRecordingSuppressed.Remove(cap)) EnterRecording(cap);
        };
        // §hotkey-visibility 悬停态："这里能改"的提示，但录制态（聚焦）更响，悬停不能盖过它。
        cap.MouseEnter += (_, _) => { if (!cap.IsKeyboardFocusWithin) RenderCap(cap, actionKey); };
        cap.MouseLeave += (_, _) => { if (!cap.IsKeyboardFocusWithin) RenderCap(cap, actionKey); };
        cap.GotFocus += (_, _) => EnterRecording(cap);
        cap.LostFocus += (_, _) => { _hotkeyRecordingSuppressed.Remove(cap); ExitRecording(cap, actionKey); };
        _caps[actionKey] = cap;
        RenderCap(cap, actionKey);
        return cap;
    }

    // 三态渲染（+ 悬停变体）。未绑定不是错误状态——默认就有五个动作是空的，全标红会让首次启动看起来
    // 像坏了：未绑定画成虚线空位，冲突画成红色键帽（仍显示实际按了什么组合，不是笼统一个"冲突"字）。
    private void RenderCap(Border cap, string actionKey)
    {
        string raw = App.Cfg.Hotkeys.GetValueOrDefault(actionKey, "");
        var state = App.HotkeyStates.GetValueOrDefault(actionKey, HotkeyState.Unbound);
        cap.ToolTip = state == HotkeyState.Conflict ? Strings.Get("Hotkey_Conflict") : null;   // §9 不静默失效
        bool hover = cap.IsMouseOver;                  // §hotkey-visibility：悬停只提亮键位区自己的描边/文字
        // 读屏只看得到 AutomationProperties：键帽是自绘的，没有这些属性，Tab 到这一格只有空白。
        // 冲突态把 ToolTip 那句话也搬进 HelpText——鼠标用户能悬停读到，读屏用户悬停不了。
        SetSlotAutomation(cap, actionKey, raw,
            state == HotkeyState.Conflict ? "Hotkey_Conflict" : "Hotkey_Recording");

        if (string.IsNullOrEmpty(raw) || state == HotkeyState.Unbound)
        {
            cap.Child = MakeUnboundPill(hover);
            return;
        }
        var panel = new WrapPanel();
        // §a11y 冲突态之前只靠红色跟正常键帽区分——色觉障碍用户在余光里（不是凑近看 ToolTip 的
        // 时候）分不出"绑好了"和"被占用了"。加一个不掉色也认得出的字形标记，跟 ToolTip/颜色
        // 三条线一起说同一件事，不是单靠颜色这一条。
        if (state == HotkeyState.Conflict)
            panel.Children.Add(new TextBlock
            {
                Text = "!", FontWeight = FontWeights.Bold, FontSize = 11.5,
                Foreground = AppTheme.ConflictFg, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0),
            });
        foreach (var token in raw.Split('+'))
            panel.Children.Add(MakeKeycap(token, state == HotkeyState.Conflict, hover));
        cap.Child = panel;
    }

    // ---------- 以下几件由键盘和鼠标两个录制器共用。抽出来不是为了省这几十行，是为了让两个录制态
    // 在视觉上**无法**漂移：它们是同一个交互的两种输入源，用户看到的"正在录制"必须是同一个东西。
    // 真正不同的部分（三态 vs 两态渲染、键盘 vs 鼠标的输入解析、成功后键盘保留焦点而鼠标清焦点）
    // 各自留在自己文件里。 ----------

    /// <summary>键位区的空壳：常态全透明，录制态才由 <see cref="EnterRecordingChrome"/> 点亮。
    /// 固定 BorderThickness 是为了聚焦/失焦时外形不跳；Background=Transparent（不是 null）让整块
    /// 区域都能吃到点击和悬停，而不只是键帽/虚线圈那几笔描边。</summary>
    private static ActionSlot NewCapShell(string actionKey, Thickness margin = default) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 72, Tag = actionKey, Focusable = true, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
        Margin = margin, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        BorderBrush = Brushes.Transparent, Background = Brushes.Transparent,
    };

    /// <summary>录制态外观。文案键由调用方给（键盘/鼠标提示不同），其余一切必须一致。</summary>
    private static void EnterRecordingChrome(Border cap, string promptKey)
    {
        cap.ToolTip = null;
        // 视觉换成"正在等按键"的提示，读屏也得跟着换，否则它还在念常态那句用途说明。
        AutomationProperties.SetHelpText(cap, Strings.Get(promptKey));
        cap.BorderBrush = AppTheme.Live;
        cap.Effect = new DropShadowEffect { Color = AppTheme.LiveColor, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.55 };
        cap.Child = new TextBlock
        {
            // 录制态文案可能是中文（"按下组合键…"），绝不能喂 Bahnschrift/Cascadia——留给默认正文字体继承。
            Text = Strings.Get(promptKey), TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = AppTheme.Ink,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 4, 9, 4),
        };
    }

    /// <summary>只复原外壳，不负责重画内容——调用方紧接着调自己那套 Render。</summary>
    private static void ExitRecordingChrome(Border cap)
    {
        cap.Effect = null;
        cap.BorderBrush = Brushes.Transparent;
    }

    private static Grid MakeUnboundPill(bool hover)
    {
        // Border 不支持虚线边框，用一个带 StrokeDashArray 的 Rectangle 垫底代替。
        var rect = new Rectangle
        {
            Stroke = hover ? AppTheme.CapHoverEdgeBrush : AppTheme.Edge, StrokeThickness = 1,
            StrokeDashArray = [2, 2], RadiusX = 4, RadiusY = 4,
        };
        var content = new TextBlock
        {
            Text = "+ " + Strings.Get("Table_Add"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = hover ? AppTheme.Live : AppTheme.Dim,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 4, 9, 4),
        };
        return new Grid { Children = { rect, content } };
    }

    /// <summary>鼠标记号，画出来而不是找一个字体码位：MDL2/emoji 在缺字形的机器上会掉成豆腐块，
    /// 动作行和列表下方的警告都使用这个记号，保证两处的含义一致。
    ///
    /// 三笔缺一不可：圆角外框 + 横向的按键分界 + 上半段的左右分界。第一版只画了外框和一条竖线，
    /// 实测在这个尺寸下读出来是个"0"——一个圆角矩形加一条竖线，本来就既像鼠标也像数字零，只有把
    /// 上半段横切出来、露出"两个按键"这个特征，它才只能是鼠标。</summary>
    private static Canvas MakeMouseGlyph(Brush stroke, double height = 14)
    {
        double w = Math.Round(height * 0.68), r = w * 0.42, split = Math.Round(height * 0.4);
        var body = new Rectangle
        {
            Width = w, Height = height, RadiusX = r, RadiusY = r,
            Stroke = stroke, StrokeThickness = 1.1,
        };
        var buttons = new Line { X1 = 0.5, Y1 = split, X2 = w - 0.5, Y2 = split, Stroke = stroke, StrokeThickness = 1.1 };
        var divide = new Line { X1 = w / 2, Y1 = 1, X2 = w / 2, Y2 = split, Stroke = stroke, StrokeThickness = 1.1 };
        return new Canvas { Width = w, Height = height, Children = { body, buttons, divide } };
    }

    private static Border MakeKeycap(string token, bool conflict, bool hover) => new()
    {
        Background = conflict ? AppTheme.ConflictBg : AppTheme.KeycapBg,
        BorderBrush = conflict ? AppTheme.ConflictBorder : hover ? AppTheme.CapHoverKeycapBorder : AppTheme.KeycapBorder,
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), MinWidth = 22,
        Padding = new Thickness(4, 4, 4, 4), Margin = new Thickness(0, 0, 3, 0),
        Child = new TextBlock
        {
            Text = token, FontFamily = SignFont, FontSize = 11.5,
            Foreground = conflict ? AppTheme.ConflictFg : AppTheme.Ink, HorizontalAlignment = HorizontalAlignment.Center,
        },
    };

    // §hotkey-visibility 录制态：聚焦就得看得出来在等按键，否则用户按了组合键却毫无反馈，
    // 完全不知道刚才发生了什么。实边框 + DropShadowEffect 的柔光，跟未绑定的虚线圈、已绑定的键帽
    // 都不一样，三态之外单独一个"活着"的状态。
    private void EnterRecording(Border cap) => EnterRecordingChrome(cap, "Hotkey_Recording");

    // 失焦即退出录制态；成功/清空由 FinishHotkeyRecording 主动收摊（焦点留下）。不管是 Tab 走的、
    // 点别处走的，还是 Esc 取消——一律回落到三态渲染，绑定本身在这里绝不会被改动
    // （改没改绑定由 OnHotkeyRecord 决定，这里只管界面复原）。
    private void ExitRecording(Border cap, string actionKey)
    {
        ExitRecordingChrome(cap);
        RenderCap(cap, actionKey);
    }

    private void OnHotkeyRecord(object sender, KeyEventArgs e)
    {
        var cap = (Border)sender;
        var actionKey = (string)cap.Tag!;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Tab / Shift+Tab 必须放行；录制时其余按键一律吞掉，已收摊的格子
        // （_hotkeyRecordingSuppressed）则放行，让全局热键和窗口继续收到它（Delete/Backspace 例外，见下）。
        //
        // 这是一个真实的键盘陷阱（WCAG 2.1.2）：这个处理器挂的是 **PreviewKeyDown**，而 WPF 的 Tab
        // 导航发生在之后的冒泡 KeyDown 上——原来第一句就无条件 e.Handled = true，等于把导航整个吃掉。
        // 于是键盘焦点一旦落进任意一个键位区，就再也 Tab 不出去；唯一的出路是 Esc，而界面从没说过
        // 有这条路（录制提示只写着"按下组合键…"）。WCAG 允许非标准的退出键，前提是**告知用户**，
        // 而这里没有告知。
        //
        // Tab 本来也永远录不成绑定：下面的 keyName 过滤只收 F1–F24 / A–Z / 0–9，Tab 走到那儿就返回了
        // ——只是那时 Handled 已经设过，导航已经死了。
        //
        // 鼠标那一侧的 OnMouseChordKeyDown 从一开始就是对的：它只给自己消费的键（Esc、Delete）设
        // Handled。两个录制器共用外观（见 NewCapShell 上面那段），键处理却漂移了，这条修回来。
        if (key is Key.Tab) return;

        // Esc 取消录制：不碰绑定，只把焦点交出去——界面复原交给 LostFocus -> ExitRecording。
        // 单叫 Keyboard.ClearFocus() 不够：GotFocus/LostFocus 跟的是 FocusManager 的"逻辑焦点"，
        // 不是键盘焦点本身——纯清键盘焦点会让 IsKeyboardFocusWithin 变 false，但 LostFocus 事件
        // 不一定跟着触发，录制态的边框/文案会卡住不退。逻辑焦点也要一起清掉。
        if (key == Key.Escape)
        {
            e.Handled = true;
            EndHotkeyRecording(cap);
            return;
        }

        // 刚成功录到/刚清空的这一格保留了焦点，但已经不在录制。让按键照常往下走（全局热键、
        // 父窗口或别的控件），而不是把用户的快捷键当成第二次录制。点它才会重新武装。
        //
        // Delete / Backspace 是唯一的例外，理由不是手感而是**那句提示**：动作区标题右边写着
        // 「Delete 清除」，而刚录完、后悔了的那一刻正是最想按它的时候。原先这里连它也挡掉，
        // 于是按 Delete 毫无反应；再按一个想换的组合同样没反应（这一格在等下一次点击），
        // 用户只会得出「录进去就撤不回来」，那条不想要的全局热键则继续从所有程序手里抢着组合。
        // 放行它不破坏上面那条规矩：Delete/Backspace 本来就不可能被录成快捷键（下面的 keyName
        // 只收 F1–F24 / A–Z / 0–9），所以它不可能是「第二次录制」。
        if (_hotkeyRecordingSuppressed.Contains(cap) && key is not (Key.Delete or Key.Back)) return;

        e.Handled = true;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;

        // 一个全局热键会从所有应用手里夺走这个组合键；能绑上就必须能释放回去，否则唯一的退路是
        // 手改 settings.json。Delete/Backspace 清空绑定——跟录制一样立即落盘、重新注册、刷新三态，
        // 然后退出录制态并保留焦点（FinishHotkeyRecording）。
        if (key is Key.Delete or Key.Back)
        {
            App.Cfg.Hotkeys[actionKey] = "";
            SettingsStore.Save(SettingsStore.DefaultPath, App.Cfg);
            ((App)Application.Current).ReapplyHotkeys();
            RefreshAllCaps();
            FinishHotkeyRecording(cap, actionKey);
            return;
        }

        var parts = new List<string>();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        string keyName = key >= Key.F1 && key <= Key.F24 ? key.ToString()
            : key >= Key.A && key <= Key.Z ? key.ToString()
            : key >= Key.D0 && key <= Key.D9 ? key.ToString()[1..]
            : "";
        if (keyName == "") return;
        parts.Add(keyName);

        var gesture = HotkeyGesture.TryParse(string.Join("+", parts));
        if (gesture is null) return;                          // 无修饰键等非法组合

        // 同一个组合只能挂在**一个**动作上：录到这一格，就等于从原来那一格手里收走（见
        // SettingsStore.AssignHotkey 里"为什么不能让它留成两份"的说明）。直接写字典会让
        // HotkeyService.Apply 按枚举顺序挑一个赢家，用户刚录的那格显示成"被其他程序占用"，
        // 按下去跑的却是另一个动作。
        SettingsStore.AssignHotkey(App.Cfg.Hotkeys, actionKey, gesture.ToString());
        SettingsStore.Save(SettingsStore.DefaultPath, App.Cfg);
        ((App)Application.Current).ReapplyHotkeys();
        // ReapplyHotkeys 返回全部动作的新三态——这次改动可能把另一行从 Registered 撞成 Conflict，
        // 只刷被编辑的那一行会让那一行停在旧状态，直到重启才会显形。
        RefreshAllCaps();
        // 录到了就退出录制态，但把键盘焦点留在这格——Tab 从这里的下一个元素继续，不回到窗口开头。
        // 鼠标手势那侧 OnChordCaptured 直接收摊；键盘的输入源是 Tab/焦点，不能照搬那套。
        FinishHotkeyRecording(cap, actionKey);
    }

    /// <summary>Esc / 失焦把焦点交出去；LostFocus 会把录制态的外壳复原成普通键位。</summary>
    private void EndHotkeyRecording(Border cap)
    {
        _hotkeyRecordingSuppressed.Remove(cap);
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(cap), null);
        Keyboard.ClearFocus();
    }

    /// <summary>录到/清空后退出录制态，但保留焦点；登记“不再监听”，下一次按键不会静默改绑。</summary>
    private void FinishHotkeyRecording(Border cap, string actionKey)
    {
        _hotkeyRecordingSuppressed.Add(cap);
        ExitRecordingChrome(cap);
        RenderCap(cap, actionKey);
        cap.BorderBrush = AppTheme.Live;   // 焦点还在：留一个安静的焦点环，不是录制光圈
    }

    private void RefreshAllCaps()
    {
        foreach (var (key, cap) in _caps) RenderCap(cap, key);
    }
}
