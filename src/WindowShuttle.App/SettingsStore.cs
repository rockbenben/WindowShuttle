using System.IO;
using System.Text.Json;
using WindowShuttle.Core;

namespace WindowShuttle.App;

public sealed class Settings
{
    public string? Language { get; set; }              // null = 跟随系统（§12）
    public bool SkipFullscreen { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    /// <summary>拔屏后把"与所有屏零交叠"的窗口自动拉回主屏（见 SwapPlanner.PlanRescue / App 的显示器监听）。
    ///
    /// **默认关**。Windows 自己在你拔掉显示器时就会把那块屏上的窗口挪到剩下的屏上，主场景它接住了；
    /// 这条通路真正覆盖的只是残余——最小化的窗口被还原到记住的那个屏外矩形、应用启动时按存档坐标摆回
    /// 屏外、分辨率变小之后留在原坐标的窗口。为这点残余付的代价却不小：**在用户没按任何键的情况下移动
    /// 他的窗口**，还弹一张卡。无人触发的窗口移动是这个程序里意外感最强的一类动作，不该是所有人的默认。
    ///
    /// 功能保留，不是删掉：残余是真实存在的，撞上的人打开即可；而 `全部收拢` 本来就能按需干同一件事，
    /// 托盘菜单和命令行都够得着。</summary>
    public bool RescueOnDisplayChange { get; set; } = false;
    public Dictionary<string, string> Hotkeys { get; set; } = [];
    // 空串表示用户清除了手势。只有缺失的动作才需要从旧版开关或出厂表补回。
    public Dictionary<string, string> MouseChords { get; set; } = [];

    // 主窗口最后一次的位置与尺寸，物理像素——跟 MonitorInfo.WorkArea 同一套坐标系（§window-bounds，
    // 见 MainWindow.xaml.cs 的 ApplyStartupBounds）。四个都是 null：从没存过（首次启动）或者手改
    // 配置删掉了，一律回落到"主屏居中、默认 DIP 尺寸"。只在窗口处于 Normal 态时落盘——最大化/
    // 最小化时的物理矩形不是用户想记住的"大小"。
    public int? WindowLeft { get; set; }
    public int? WindowTop { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }

    // 开机检查更新：**默认关**，而且是本程序**唯一**会联网的行为——其余一切都在本机完成。
    //
    // 开启后每次启动问一次 GitHub 有没有新版本；有就把自包含的那份 zip 下载下来、核对发布页
    // 附的 SHA-256，再解压到 %LOCALAPPDATA%\WindowShuttle\Updates\<架构>\<版本>\（x64 或 arm64），
    // 然后告诉用户新程序在哪。**不覆盖正在运行的自己**：Windows 锁着运行中的 exe，覆写会撞共享冲突，还会留下
    // 半个装坏的程序。换不换是用户的事，得先把旧的那个关掉。
    public bool CheckUpdates { get; set; } = false;
}

public static class SettingsStore
{
    /// <summary>测试/harness 用的落地根目录改写口。生产永远是 null，走 %APPDATA%。
    ///
    /// 不是可有可无的洁癖：任何真的建过 MainWindow 的测试，关窗时都会走 OnClosing → SaveWindowBounds
    /// → Save(DefaultPath, App.Cfg)，而测试里的 App.Cfg 是一份 <c>new Settings()</c>——于是开发机上
    /// 每跑一次 dotnet test，本机那份真配置就被测试状态覆盖一次，快捷键和鼠标手势绑定全丢（实测踩到，
    /// 覆盖后的文件里 Hotkeys 是空对象、窗口矩形正好是测试那扇 960×760 DIP 窗口的物理值）。
    /// 测试没法在自己这边绕开：写盘发生在生产代码的关窗路径里。</summary>
    internal static string? HomeOverride { get; set; }

    internal static void IsolateSelfCheckHome(IEnumerable<string> args)
    {
        if (!args.Contains("--smoke") && !args.Contains("--shots")) return;
        // Windows known-folder resolution ignores process-local APPDATA overrides.
        // Self-checks must neither load live settings nor write their backups/crash logs.
        // An explicitly injected test home is already isolated; leave it intact.
        HomeOverride ??= Path.Combine(Path.GetTempPath(), $"windowshuttle-selfcheck-{Guid.NewGuid():N}");
    }

    private static string AppDir => Path.Combine(
        HomeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowShuttle");
    public static string DefaultPath => Path.Combine(AppDir, "settings.json");
    public static string UndoPath => Path.Combine(AppDir, "undo.json");   // §11

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Dictionary<string, string> DefaultHotkeys() => new()
    {
        // 默认只绑两个。一个全局热键是从所有应用手里夺走一个组合——Ctrl+Alt+<字母> 尤其糟，
        // Word 的 ©、IntelliJ 的 Extract Constant 都会静默失效。默认圈地越少越好，其余留空
        // ("" = 未绑定)，用户在设置页自己录。撤销必须默认可用：搬错了退不回去是最坏的第一印象。
        ["Swap"] = "Ctrl+Alt+1",
        ["SwapTop"] = "",
        ["ToPrimary"] = "",
        ["ToNext"] = "",
        ["ToDirection"] = "",
        ["Gather"] = "",
        ["Undo"] = "Ctrl+Alt+2",
    };

    /// <summary>只有划动类动作可以绑裸按钮。点击类绑了裸右键 = 全系统右键菜单当场消失，没有任何理由
    /// 值得这个代价；而划动有两条归还路径——没划出方向就把那次点击原样补发，按住不动超时就把按下交还，
    /// 两条都不吃菜单。</summary>
    public static bool AllowsBareButton(string actionKey) => actionKey == "ToDirection";

    /// <summary>这个动作能不能绑键盘快捷键。只有「按方向送屏」不能——**一个热键携带不了方向**。
    ///
    /// 这不是洁癖，是修一个真缺陷：它先前在快捷键表里是可录的，而 <see cref="SwapPlanner.Plan"/>
    /// 的 switch 根本没有它的分支（手势路径在钩子层就把方向换算成了 ToNext+目标屏，压根到不了
    /// Plan）。于是给它录一个快捷键、按下去，Plan 抛 ArgumentOutOfRangeException，被 CommandRouter
    /// 的兜底 catch 接成退出码 3，用户看到的是一张红色错误卡——一个明明列在界面上的动作，绑了就报错。
    ///
    /// 挡在两处，不是一处：界面上只显示手势，不提供快捷键录制格，
    /// <see cref="HotkeyService.Apply"/> 也拒绝注册——后者管的是手改 settings.json 那条路，
    /// 光靠界面挡不住。</summary>
    public static bool AllowsHotkey(string actionKey) => actionKey != "ToDirection";

    /// <summary>出厂只绑四个手势——{Ctrl, Alt} × {右键, 中键} 那半张网格，Shift 整行留白。
    ///
    ///                        右键 = 这一扇窗          中键 = 一次动一堆窗
    ///     Ctrl  = 搬这一下     按方向送屏               撤销
    ///     Alt   = 两边对调     对调最前窗口              整屏互换
    ///     Shift = —          （留白）                 （留白）
    ///
    /// **最好的那一格给按方向送屏。** 它是日常使用里出现次数最多的动作：指着一扇窗，往目标屏的方向
    /// 划一下，连"那是第几块屏"都不用想。这样一个动作原来待在"其余"那一行——而那一行的定义就是
    /// "剩下的、凑不出统一语义的"，把主力放进去是本末倒置。
    ///
    /// 三个修饰键里 Ctrl+右键 抢走的东西最少，所以它归主力：Shift+右键 是资源管理器"复制为路径"
    /// 那套扩展菜单，Alt+右键 是 AltSnap 的默认缩放手势，而 Ctrl+右键 没有对得上号的通用约定。
    ///
    /// **撤销紧挨着它，同一个修饰键。** 用划的搬窗，迟早会划错一次；那一刻还要伸手去够键盘的话，
    /// 整个流程就断了。所以 Ctrl 这一行读作"我正在搬窗户"——右键搬出去，中键收回来。
    ///
    /// 两条线索仍然成立，而且比原来更干净：
    ///   · **按钮说「管多少」**——右键在手指下面，管光标下那一扇；中键要专门按一下，一次动一堆。
    ///     中键那一列现在三格全部如此（撤销退的往往正是整屏互换那种大动作），不再需要"撤销是唯一
    ///     不属于任何一个轴的例外"那段解释。误触代价最大的动作也因此都落在必须专门按一下的键上。
    ///   · **修饰键说「做什么」**——Ctrl 是"搬 / 收回来"，Alt 是"两边对调"（一扇 ↔ 整屏两个版本）。
    ///
    /// **Shift 整行留白，既是给你的，也是给资源管理器和浏览器的。** Shift+右键（复制为路径那套扩展
    /// 菜单）和 Shift+中键（浏览器前台开标签页）都是有人天天在用的东西，出厂不去动。想加自己的手势，
    /// 这一行是现成的干净格子。
    ///
    /// **送去主屏 / 全部收拢 / 送去下一块屏 出厂不给手势**——不是它们不好用，是**已经有别的路**：
    /// 送去主屏 ＝ 往主屏那个方向划一下；全部收拢 的主战场（拔屏之后窗口流落到屏外）可由开启后的自动救援
    /// 接管，手动那次是兜底；送去下一块屏 ＝ 往右划。三个都在托盘菜单和命令行里，想要手势自己录一格，
    /// 一次点击的事。多绑一格的代价是从别的程序手里再拿走一个组合，而收益是一条已经有的路。
    ///
    /// 剩下这四格仍然是在抢东西——Ctrl+中键 是浏览器的后台开标签页，Alt+右键 是 AltSnap。这是明摆着的
    /// 取舍，不是疏忽：我们装的是全局低级鼠标钩子，命中就 return 1，事件根本到不了任何应用——**必然
    /// 抢赢**。所以"被某某程序占了"从来不是技术障碍，只是要不要拿走。哪一格不想要，点它按 Delete
    /// 清掉即可，一次按键的事。
    ///
    /// 仍然不碰的：
    ///   · 裸按键——**出厂一个都不用**。点击类绑了就是彻底吞掉，全系统右键菜单/中键自动滚动当场消失；
    ///     划动类虽然有归还路径（AllowsBareButton 因此只对 ToDirection 放行，实测记录在
    ///     DefaultMouseChords 里），但那是留给用户自己选的能力，不是出厂该替他冒的险；
    ///   · Win+任意键——**技术上就不成立**，不是取舍：系统在点击落地前就把 Win 的按下状态收走了，
    ///     录制和触发读到的都是"没按"（见 MouseChordService.BeginCapture 的实测记录）；
    ///   · 侧键 X1/X2——很多鼠标根本没有，不能进出厂默认（用户自己录随意）。
    ///
    /// 代价没有变，所以动作列表下方始终显示手势警告：低级鼠标钩子没有 RegisterHotKey 那种注册期冲突信号，
    /// 绑上就静默拿走这个组合，界面上没法像快捷键那样标红。</summary>
    public static Dictionary<string, string> DefaultMouseChords() => new()
    {
        // 主力动作，拿抢得最少的那一格（理由见类注释）。
        //
        // 用的是 Ctrl+右键 而**不是**裸右键——尽管裸右键才是手势类软件的通行形态，而且在作者机器上是
        // 验过能用的，不是没敢试：判据取应用自己收到的消息，而不是"屏幕上看着有没有菜单"——挂一扇
        // 自建 Win32 窗口读它 WndProc 里的 WM_CONTEXTMENU（Win11 的菜单是 XAML，不是经典 #32768 类，
        // 数弹出窗口数不出来）。对照（本程序未运行）与实验（本程序运行中）都得到完整的
        // WM_RBUTTONDOWN → WM_RBUTTONUP → WM_CONTEXTMENU，落点与按下点逐像素一致，9 次里 8 次
        // （唯一一次失败是测试当中真人挪了鼠标，按下点已经不在探针窗上）。
        //
        // 不做默认是因为**代价与收益不对等**：省下的是一个修饰键，赌上的是全系统右键菜单——补发那条
        // 路一旦在某台机器上不成立（另一个低级钩子把补发吞了、某个程序只认真实输入），用户失去的是所有
        // 程序的右键菜单，而他多半不会想到是这个搬窗小工具干的。
        //
        // 能力保留：AllowsBareButton 仍然只对这个动作放行，想要的人自己把这一格录成裸右键即可。
        // 那条路上的两道兜底也都还在——没划出方向就原样补发那次点击，按住不动超过 HoldMs 就把按下
        // 交还给应用（HoldMs 只对裸按钮武装，带修饰键的组合不受影响）。
        ["ToDirection"] = "Ctrl+Right",   // 一扇窗 → 你划向的那块屏
        ["Undo"] = "Ctrl+Middle",         // 划错了就地收回来，不必去够键盘
        ["SwapTop"] = "Alt+Right",        // 一扇窗 ↔ 对调
        ["Swap"] = "Alt+Middle",          // 整屏  ↔ 对调
        // 下面三个出厂不给手势：都已经有别的路了，见类注释最后一段。
        ["ToPrimary"] = "",
        ["Gather"] = "",
        ["ToNext"] = "",
    };

    /// <summary>把一个手势判给某个动作，并从原主人那里收走——手势表里同一个组合只能出现一次。
    ///
    /// 重复的后果不是"两个动作都响应"，而是排在后面的那个**彻底不响应**：MouseChordService.Apply
    /// 按 Actions 的固定顺序把这张表灌进一个新字典，MouseChordGesture.Resolve 取第一个命中的，
    /// 后者永远轮不到。而它的键位区照样画着已绑定的键帽——鼠标钩子拿不到"这个组合已被占用"的信号，
    /// 所以这一侧根本没有冲突态可标（键盘那侧有，因为 RegisterHotKey 当场就会失败）。用户看到的是：
    /// 我给「整屏互换」录了 Alt+右键，结果我压根没碰过的「对调最前窗口」从此不动了，两边都显示正常。
    ///
    /// 收走而不是拒绝录制：旧的那格当场变回未绑定，用户看得见发生了什么，也知道该去哪儿重录。</summary>
    public static void AssignMouseChord(Dictionary<string, string> chords, string actionKey, string gesture)
    {
        if (!string.IsNullOrEmpty(gesture))
        {
            var recorded = MouseChordGesture.TryParse(gesture);
            foreach (var (owner, binding) in chords)
            {
                if (owner == actionKey || string.IsNullOrEmpty(binding)) continue;
                if (binding == gesture || (recorded is not null && MouseChordGesture.TryParse(binding) == recorded))
                    chords[owner] = "";
            }
        }
        chords[actionKey] = gesture;
    }

    /// <summary>把一个快捷键判给某个动作，并从原主人那里收走——跟 <see cref="AssignMouseChord"/> 同一条
    /// 规矩，理由更直接：注册期确实会失败，但那个失败来得太晚、也太不诚实。</summary>
    ///
    /// <see cref="HotkeyService.Apply"/> 按 <see cref="HotkeyService.Actions"/> 的固定顺序注册，于是两份
    /// 重复的绑定里赢的一律是枚举靠前的动作，跟用户刚才在哪一格录的无关。输的那一格画成"被其他程序
    /// 占用"的红色键帽（<see cref="HotkeyState.Conflict"/>），托盘菜单里一片空白——两条信息都是假的；
    /// 用户按下自己刚录的组合，跑的是**另一个动作**。收走而不是拒绝录制：旧的那格当场变回未绑定，
    /// 用户看得见发生了什么，也知道该去哪儿重录（跟手势那侧的处理同一个取舍）。</summary>
    public static void AssignHotkey(Dictionary<string, string> hotkeys, string actionKey, string gesture)
    {
        if (!string.IsNullOrEmpty(gesture))
        {
            var recorded = HotkeyGesture.TryParse(gesture);
            foreach (var (owner, binding) in hotkeys)
            {
                if (owner == actionKey || string.IsNullOrEmpty(binding)) continue;
                if (binding == gesture || (recorded is not null && HotkeyGesture.TryParse(binding) == recorded))
                    hotkeys[owner] = "";
            }
        }
        hotkeys[actionKey] = gesture;
    }

    public static Settings Load(string path)
    {
        Settings s;
        string? raw = null;
        try
        {
            raw = File.Exists(path) ? File.ReadAllText(path) : null;
            s = raw is not null ? JsonSerializer.Deserialize<Settings>(raw) ?? new Settings() : new Settings();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // 读坏（手改了一个逗号、同步盘/杀软短暂锁住）时回落默认没错，但**不能让它成为唯一一份**：
            // 下一次保存（关窗就会写窗口位置）会把 settings.json 覆盖成默认值，用户手改的内容从此无门可寻。
            // 所以先把原文件原样留一份，再回落。
            PreserveUnreadableCopy(path);
            s = new Settings();
        }

        s.Hotkeys ??= [];                              // 显式 null（如手改配置）也回落到可补默认的状态
        foreach (var (k, v) in DefaultHotkeys())      // 老配置缺新动作时补默认
            s.Hotkeys.TryAdd(k, v);

        DropUnknownBindings(s.Hotkeys, HotkeyService.Actions);
        s.MouseChords = LoadMouseChords(s.MouseChords, raw);
        return s;
    }

    /// <summary>把读不出来的配置另存一份 <c>settings.json.corrupt-&lt;时间戳&gt;</c>。
    /// 备份本身失败（文件正被独占、目录只读）不能挡住启动——它只是最后一条退路，不是启动前提。</summary>
    private static void PreserveUnreadableCopy(string path)
    {
        try
        {
            if (!File.Exists(path)) return;   // "没有配置"是正常首启，不是损坏
            File.Copy(path, $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmssfff}", overwrite: false);
        }
        catch (Exception) { /* 备份失败就退回"只有默认值"，至少不要连累启动 */ }
    }

    private static Dictionary<string, string> LoadMouseChords(Dictionary<string, string>? saved, string? raw)
    {
        var chords = new Dictionary<string, string>();
        var claimed = new HashSet<MouseChordGesture>();

        void AddMissing(string name, string? binding)
        {
            if (!chords.TryAdd(name, binding ?? "") || string.IsNullOrWhiteSpace(binding)) return;
            // 保留手写文本供用户修正。只有能装载的绑定才占用这个组合。
            if (MouseChordGesture.TryParse(binding) is { } gesture
                && (!MouseChordService.Installable(name, gesture) || !claimed.Add(gesture)))
                chords[name] = "";
        }

        // 已保存的绑定先占位。同一份配置内的冲突按钩子的动作顺序处理，与 JSON 字段顺序无关。
        foreach (var name in MouseChordService.Actions)
            if (saved is not null && saved.TryGetValue(name, out var binding))
                AddMissing(name, binding);
        MigrateLegacyMouseChordBooleans(raw, AddMissing);
        foreach (var (name, binding) in DefaultMouseChords())
            AddMissing(name, binding);
        return chords;
    }

    /// <summary>删掉配置里那些**已经不存在的动作**留下的绑定。
    ///
    /// 动作表是会缩的（这一版把 `Identify`、`FixStraddling` 从可绑列表里拿掉了，前者改由托盘菜单
    /// 提供）。TryAdd 只补缺失的键、从不删多余的，于是老配置里那几条会一直留着——**绑定还写在文件里，
    /// 却永远不会被注册**（Apply 只遍历 Actions），设置页上也没有对应的那一格可以让用户看见或改掉它。
    /// 用户按下 Ctrl+Alt+3 什么都不发生，翻遍界面找不到它录在哪儿。
    ///
    /// 删掉不能让那个快捷键复活——动作真的没了。但它让配置文件不再**声称**一件不成立的事：
    /// 那一格从此干干净净，用户再录别的组合也不会撞上一个看不见的旧主人。
    /// 顺带也清掉手改配置时写错的动作名。</summary>
    private static void DropUnknownBindings(Dictionary<string, string> table, string[] known)
    {
        foreach (var orphan in table.Keys.Where(k => !known.Contains(k)).ToList())
            table.Remove(orphan);
    }

    /// <summary>旧版用两个独立开关保存手势，Settings 反序列化会忽略它们。打开过的开关需要参与补全。</summary>
    private static void MigrateLegacyMouseChordBooleans(string? raw, Action<string, string> addMissing)
    {
        if (raw is null) return;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            if (doc.RootElement.TryGetProperty("MouseChordToPrimary", out var ctrl)
                && ctrl.ValueKind == JsonValueKind.True)
                addMissing("ToPrimary", "Ctrl+Right");
            if (doc.RootElement.TryGetProperty("MouseChordSwapTop", out var alt)
                && alt.ValueKind == JsonValueKind.True)
                addMissing("SwapTop", "Alt+Right");
        }
        catch (JsonException) { /* 坏 JSON 已经在上面的 Load 里回落到默认，这里静默跳过迁移 */ }
    }

    public static void Save(string path, Settings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";                       // 同目录 = 同卷，Move 是原子的
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Opts));
        File.Move(tmp, path, overwrite: true);
    }
}
