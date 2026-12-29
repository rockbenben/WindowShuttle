using System.IO;
using System.Text.Json;
using WindowShuttle.Core;
using WindowShuttle.Core.Native;

namespace WindowShuttle.App;

internal static class DesktopQuery
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static void Serve(TextReader input, TextWriter output, bool skipFullscreen)
    {
        while (input.ReadLine() is string request)
        {
            // Never dispatch arbitrary input through the action router.
            output.WriteLine(request == "list"
                ? ListJson(skipFullscreen, compact: true)
                : """{"error":"expected list"}""");
            output.Flush();
        }
    }

    /// <summary>`list`：显示器与可搬窗口，JSON、恒英文（§12）。</summary>
    public static string ListJson(bool skipFullscreen, bool compact = false)
    {
        var monitors = MonitorProbe.GetMonitors();
        // 跟地图、跟每一个动作同一个口径：`list` 对外声称输出的是"可搬运的窗口"，那就必须是
        // SelectMovable 说的那一批，而不是只过了 IsMovable 的那一批。差别是无响应窗口和（开着
        // 「跳过全屏」时的）全屏应用——它们会被每一个动作静默跳过，却出现在这份 JSON 里。
        // 脚本照着它去 gather，那几扇窗纹丝不动，退出码还是 0，JSON 里没有任何线索。
        var windows = SwapPlanner.SelectMovable(
            WindowProbe.GetWindows(), monitors, skipFullscreen).Movable;
        return JsonSerializer.Serialize(new
        {
            monitors = monitors.Select(m => new
            {
                position = SwapPlanner.PositionOf(m, monitors),   // --to 收的是这个（从左到右，1 起）
                index = m.Index, device = m.DeviceName, primary = m.IsPrimary,
                rect = new[] { m.MonitorRect.Left, m.MonitorRect.Top, m.MonitorRect.Width, m.MonitorRect.Height },
                workArea = new[] { m.WorkArea.Left, m.WorkArea.Top, m.WorkArea.Width, m.WorkArea.Height },
                dpiScale = m.DpiScale, refreshHz = m.RefreshHz,
            }),
            // position 跟 monitors 那边同一个口径（从左到右，1 起），monitor 仍是系统 index。
            // 两个都给：脚本要拿 `--to` 用的那个号，本来得自己拿 monitor 去 join monitors 表——
            // 而这个应用对外只承诺一套编号（位次），偏偏窗口这边只报了另一套，等于逼调用方做
            // 一次它不该知道的换算。
            windows = windows.Select(w => new
            {
                hwnd = (long)w.Hwnd, title = w.Title, className = w.ClassName,
                position = SwapPlanner.PositionOf(
                    monitors.First(m => m.Index == SwapPlanner.OwnerIndex(w, monitors)), monitors),
                monitor = SwapPlanner.OwnerIndex(w, monitors), state = w.ShowState.ToString(),
            }),
        }, compact ? JsonSerializerOptions.Default : Indented);
    }
}
