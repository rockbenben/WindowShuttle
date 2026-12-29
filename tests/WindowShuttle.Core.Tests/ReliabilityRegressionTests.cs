using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using WindowShuttle.App;
using WindowShuttle.Core;
using WindowShuttle.Core.Native;

namespace WindowShuttle.Core.Tests;

[Collection(MainWindowWpfCollection.Name)]
public class ReliabilityRegressionTests(WpfTestHost host)
{
    [Theory]
    [InlineData("--smoke")]
    [InlineData("--shots")]
    public void Self_checks_use_a_fresh_home_unless_explicitly_isolated(string argument)
    {
        var original = SettingsStore.HomeOverride;
        var fakeUser = Directory.CreateTempSubdirectory("windowshuttle-test-live-");
        try
        {
            SettingsStore.HomeOverride = fakeUser.FullName;
            string live = SettingsStore.DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(live)!);
            File.WriteAllText(live, "{broken");
            SettingsStore.IsolateSelfCheckHome(["--tray"]);
            Assert.Equal(live, SettingsStore.DefaultPath);
            SettingsStore.IsolateSelfCheckHome([argument]);
            Assert.Equal(live, SettingsStore.DefaultPath); // test harness already redirected the home

            SettingsStore.HomeOverride = null;
            string normalPath = SettingsStore.DefaultPath; // no file is read
            SettingsStore.IsolateSelfCheckHome(["--tray"]);
            Assert.Equal(normalPath, SettingsStore.DefaultPath);

            SettingsStore.IsolateSelfCheckHome([argument]);
            string isolated = SettingsStore.DefaultPath;
            Assert.NotEqual(normalPath, isolated);
            Assert.NotEqual(live, isolated);
            Assert.StartsWith(Path.GetTempPath(), isolated, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Ctrl+Alt+1", SettingsStore.Load(isolated).Hotkeys["Swap"]);
            Assert.Equal("{broken", File.ReadAllText(live));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(live)!));
            SettingsStore.HomeOverride = null; // a new process has no prior override
            SettingsStore.IsolateSelfCheckHome([argument]);
            Assert.NotEqual(isolated, SettingsStore.DefaultPath);
        }
        finally
        {
            SettingsStore.HomeOverride = original;
            fakeUser.Delete(true);
        }
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("bogus")]
    [InlineData("to-next --to 9999")]
    [InlineData("list")]
    public void Closed_cli_streams_do_not_escape_the_entry_point(string args)
        => WithClosedStreams(() => Assert.Equal(3, WindowShuttle.App.Program.Main(args.Split(' '))));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Completed_command_keeps_its_exit_code_when_output_fails(int code)
    {
        var result = code == 1
            ? new ExecResult(code, MovePlan.NoOpPlan(NoOpReason.NothingToDo), null)
            : new ExecResult(code, new MovePlan([], 0, 0, null, null), new CommitResult(1, 0, code == 2 ? 1 : 0, 0));
        WithClosedStreams(() => Assert.Equal(code, App.App.ReportCommandResult(result)));
    }

    private static void WithClosedStreams(Action check)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var closed = new ClosedWriter();
        try
        {
            Console.SetOut(closed);
            Console.SetError(closed);
            check();
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    private sealed class ClosedWriter : StringWriter
    {
        public override void WriteLine(string? value) => throw new IOException("closed");
    }

    [Theory]
    [InlineData("undo", 3)]
    [InlineData("swap --to 2", 2)]
    [InlineData("to-next", 0)]
    public void Relay_sends_the_exact_command_once_and_never_requests_local_replay(string command, int code)
    {
        var received = new List<string>();
        nint Receive(nint hwnd, int message, nint wParam, nint data, ref bool handled)
        {
            if (message != 0x004A) return 0;
            handled = true;
            int bytes = Marshal.ReadInt32(data, nint.Size);
            if (App.App.ValidCommandData(Marshal.ReadIntPtr(data), bytes))
                received.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(data, 2 * nint.Size), bytes / 2)!);
            return code;
        }

        using var mutex = new Mutex();
        var sink = host.Invoke(() => new HwndSource(new HwndSourceParameters("Test relay")
        {
            ParentWindow = new nint(-3), HwndSourceHook = Receive
        }));
        try
        {
            var handle = host.Invoke(() => sink.Handle);
            int? result = App.App.RelayToInstance(mutex, () => handle, command.Split(' '), false);
            Assert.Equal(code, result);
            Assert.Equal(command, Assert.Single(received));
        }
        finally { host.Invoke(sink.Dispose); }
    }

    [Fact]
    public void Disconnected_target_fails_without_replacing_undo()
    {
        var previous = MonitorProbe.Override;
        var settings = App.App.Cfg;
        var home = SettingsStore.HomeOverride;
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            SettingsStore.HomeOverride = temp.FullName;
            App.App.Cfg = new Settings();
            MonitorProbe.Override = [TestData.Mon(1, 0, 0, 1920, 1080, primary: true)];
            var path = SettingsStore.UndoPath;
            UndoStore.Save(path, new([new(99, ShowState.Normal, new(1, 2, 30, 40))]));
            string before = File.ReadAllText(path);
            var router = new CommandRouter();
            var result = router.Execute(WindowShuttleAction.ToNext, toMonitor: 2);
            Assert.Equal(3, result.ExitCode);
            Assert.Null(result.Commit);
            Assert.Equal(before, File.ReadAllText(path));
            Assert.False(File.Exists(path + ".pending"));
            Assert.Equal(1, router.Execute(WindowShuttleAction.Undo, null).ExitCode);
            Assert.Equal(before, File.ReadAllText(path));
        }
        finally
        {
            MonitorProbe.Override = previous;
            App.App.Cfg = settings;
            SettingsStore.HomeOverride = home;
            temp.Delete(true);
        }
    }

    [Fact]
    public void Query_session_reprobes_the_desktop_after_an_invalid_request()
    {
        var original = MonitorProbe.Override;
        try
        {
            var bounds = new RectPx(0, 0, 1600, 900);
            MonitorProbe.Override = [new MonitorInfo(7, "first", bounds, bounds, true, 1, 60)];
            using var input = new ChangingDesktopReader();
            using var output = new StringWriter();
            DesktopQuery.Serve(input, output, skipFullscreen: true);

            using var replies = new StringReader(output.ToString());
            using var first = JsonDocument.Parse(replies.ReadLine()!);
            Assert.Equal("first", first.RootElement.GetProperty("monitors")[0].GetProperty("device").GetString());
            Assert.Equal("""{"error":"expected list"}""", replies.ReadLine());
            using var last = JsonDocument.Parse(replies.ReadLine()!);
            Assert.Equal("second", last.RootElement.GetProperty("monitors")[0].GetProperty("device").GetString());
            Assert.Null(replies.ReadLine());
        }
        finally { MonitorProbe.Override = original; }
    }

    private sealed class ChangingDesktopReader() : StringReader("list\nundo\nlist\n")
    {
        public override string? ReadLine()
        {
            string? line = base.ReadLine();
            if (line == "undo")
            {
                var monitors = MonitorProbe.Override!;
                monitors[0] = monitors[0] with { DeviceName = "second" };
            }
            return line;
        }
    }

    [Fact]
    public void Instance_startup_waits_for_readiness_or_actual_mutex_ownership()
    {
        using var mutex = new Mutex(false, "Local\\WindowShuttle.Tests." + Guid.NewGuid().ToString("N"));
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            mutex.WaitOne();
            held.Set();
            release.Wait();
            mutex.ReleaseMutex();
        }) { IsBackground = true };
        owner.Start();
        try
        {
            Assert.True(held.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            var timeout = App.App.AwaitInstance(mutex, () => 0, TimeSpan.FromMilliseconds(60));
            Assert.False(timeout.Acquired);
            Assert.Equal(0, timeout.Sink);
            int polls = 0;
            var ready = App.App.AwaitInstance(mutex, () => ++polls == 3 ? 42 : 0, TimeSpan.FromSeconds(1));
            Assert.False(ready.Acquired);
            Assert.Equal(42, ready.Sink);
        }
        finally { release.Set(); owner.Join(); }
        var acquired = App.App.AwaitInstance(mutex, () => 0, TimeSpan.FromSeconds(1));
        Assert.True(acquired.Acquired);
        mutex.ReleaseMutex();
    }

    [Fact]
    public void Press_target_must_still_belong_to_its_captured_process()
        => host.Invoke(() =>
        {
            var window = new System.Windows.Window();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            Assert.Equal(hwnd, MouseChordService.ValidateTarget(hwnd, (uint)Environment.ProcessId));
            Assert.Equal(0, MouseChordService.ValidateTarget(hwnd, 0));
            Assert.Equal(0, MouseChordService.ValidateTarget(hwnd, uint.MaxValue));
            window.Close();
        });

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("42")]
    public void Non_object_settings_recover_without_changing_the_source(string json)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Assert.Equal("Ctrl+Alt+1", SettingsStore.Load(path).Hotkeys["Swap"]);
            Assert.Equal(json, File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(1366, 696, 1.5)]
    [InlineData(759, 479, 1.0)]
    public void Startup_bounds_fit_work_areas_smaller_than_nominal_minimum(int width, int height, double dpi)
    {
        var monitor = TestData.Mon(1, -200, -100, width, height, primary: true, taskbar: 0, dpi: dpi);
        var (x, y, w, h) = MainWindow.ComputeStartupBounds([monitor], new Settings(), 1120, 900, 760, 480);
        Assert.InRange(w, 1, width);
        Assert.InRange(h, 1, height);
        Assert.True(x >= -200 && y >= -100 && x + w <= -200 + width && y + h <= -100 + height);
    }

    [Theory]
    [InlineData(WindowShuttleAction.Swap)]
    [InlineData(WindowShuttleAction.SwapTop)]
    public void New_primary_cannot_be_its_own_swap_partner(WindowShuttleAction action)
    {
        var a = TestData.Mon(1, 0, 0, 1000, 800, primary: true);
        var b = TestData.Mon(2, 1000, 0, 1000, 800);
        var win = TestData.Win(11, RectPx.FromLTWH(10, 10, 300, 300));
        var result = SwapPlanner.Plan(new([a, b], [win], action, new(20, 20), null, 1, true));
        Assert.Single(result.Moves);
        Assert.True(result.Moves[0].Target.Left >= b.WorkArea.Left);
    }

    [Fact]
    public void Gather_rescues_a_fully_offscreen_window_with_only_one_monitor()
    {
        var monitor = TestData.Mon(1, 0, 0, 1000, 800, primary: true);
        var win = TestData.Win(11, RectPx.FromLTWH(1800, 10, 300, 300));
        var plan = SwapPlanner.Plan(new([monitor], [win], WindowShuttleAction.Gather, default, null, null, true));
        Assert.Single(plan.Moves);
        Assert.Equal(plan.Moves[0].Target.Area, RectPx.OverlapArea(plan.Moves[0].Target, monitor.WorkArea));
    }

    [Fact]
    public void Vertical_map_preserves_alignment_and_order()
    {
        var layout = MainWindow.EffectiveLayout([
            TestData.Mon(2, 0, 800, 1000, 800),
            TestData.Mon(1, 0, 0, 1000, 800, primary: true)]);
        Assert.Equal(layout[0].X, layout[1].X);
        Assert.Equal(layout[0].Y + layout[0].H, layout[1].Y);
    }

    [Theory]
    [InlineData(1, 10, true)]
    [InlineData(0, 10, false)]
    [InlineData(1, -1, false)]
    [InlineData(1, 513, false)]
    [InlineData(1, 9, false)]
    public void Ipc_rejects_unknown_protocol_and_invalid_lengths(int protocol, int length, bool valid)
        => Assert.Equal(valid, App.App.ValidCommandData(protocol, length));

    [Fact]
    public void Failed_move_preserves_previous_undo_bytes()
    {
        string root = Path.Combine(Path.GetTempPath(), "ws-undo-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "undo.json");
        try
        {
            UndoStore.Save(path, new([new(99, ShowState.Normal, new(1, 2, 30, 40))]));
            string old = File.ReadAllText(path);
            var facts = TestData.Win(11, new(10, 10, 100, 100));
            var plan = new MovePlan([new(11, ShowState.Normal, new(200, 10, 290, 100), new(0, 0, 1000, 800))], 0, 0, null, null);
            var result = CommandRouter.CommitWithUndo(plan, [facts], _ => new(0, 0, 1, 0), path: path);
            Assert.Equal(2, result.ExitCode);
            Assert.Equal(old, File.ReadAllText(path));
            Assert.False(File.Exists(path + ".pending"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Final_save_failure_retains_changed_result_and_recoverable_snapshot()
    {
        string root = Path.Combine(Path.GetTempPath(), "ws-recovery-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "undo.json");
        try
        {
            UndoStore.Save(path, new([new(99, ShowState.Normal, new(1, 2, 30, 40))]));
            var facts = TestData.Win(11, new(10, 10, 100, 100));
            var plan = new MovePlan([new(11, ShowState.Normal, new(200, 10, 290, 100), new(0, 0, 1000, 800))], 0, 0, null, null);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = CommandRouter.CommitWithUndo(plan, [facts],
                    _ => new CommitResult(1, 0, 0, 0) { ChangedWindows = new HashSet<nint> { 11 } }, path: path);
                Assert.Equal(3, result.ExitCode);
                Assert.Equal(1, result.Commit!.Moved);
                Assert.Equal(facts.WindowRect, Assert.Single(UndoStore.Load(path)!.Entries).Target);
            }
            CommandRouter.CommitWithUndo(plan, [facts], _ => new(0, 0, 1, 0), path: path);
            Assert.False(File.Exists(path + ".pending"));
            Assert.Equal(11, Assert.Single(UndoStore.Load(path)!.Entries).Hwnd);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void A_throwing_result_subscriber_does_not_skip_later_subscribers()
    {
        var router = new CommandRouter();
        bool notified = false;
        router.Executed += (_, _) => throw new InvalidOperationException("subscriber");
        router.Executed += (_, _) => notified = true;
        router.Execute((WindowShuttleAction)999, null);
        Assert.True(notified);
    }

    /// <summary>落盘窗口位置是关窗的旁路，不是关窗本身：写不进去（目录只读、盘满、同步盘/杀软短暂
    /// 占住文件）时，这一次只是没记住，关窗必须照常发生。
    ///
    /// 不兜住的话异常会从 OnClosing 逃出去，而 WPF 在抬事件之前已经把窗口内部"正在关闭"的标记置上——
    /// 实测（隔离探针）第一次 Close() 抛、第二次连 OnClosing 都不再抬：这扇窗从此再也关不掉，用户只能
    /// 从托盘退出或重启。这里把落地根目录指到一个**文件**下面（CreateDirectory 必失败），断言
    /// Close() 不抛、窗口按 CloseToTray 的约定隐藏。</summary>
    [Fact]
    public void A_failed_window_bounds_save_still_closes_the_window()
        => host.Invoke(() =>
        {
            var original = SettingsStore.HomeOverride;
            string blocker = Path.Combine(Path.GetTempPath(), "ws-home-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(blocker, "not a directory");
            try
            {
                SettingsStore.HomeOverride = blocker;
                App.App.Cfg = new Settings { CloseToTray = true };
                var window = new MainWindow { Opacity = 0, ShowInTaskbar = false };
                window.Show();
                window.Close();
                Assert.False(window.IsVisible, "设置写不进去时，关窗（最小化到托盘）也必须照常发生");
            }
            finally
            {
                SettingsStore.HomeOverride = original;
                File.Delete(blocker);
            }
        });

    [Fact]
    public void Explicit_press_target_disappearing_never_selects_the_window_now_under_the_pointer()
    {
        var a = TestData.Mon(1, 0, 0, 1000, 800, primary: true);
        var b = TestData.Mon(2, 1000, 0, 1000, 800);
        var replacement = TestData.Win(22, new(1010, 10, 1200, 200));
        var plan = SwapPlanner.Plan(new([a, b], [replacement], WindowShuttleAction.ToPrimary,
            new(1050, 50), null, null, true, (nint)11));
        Assert.Empty(plan.Moves);
    }

    [Fact]
    public void Partial_undo_keeps_failed_and_deferred_targets()
    {
        var original = new UndoSnapshot([new(1, ShowState.Normal, new(10, 10, 100, 100)),
            new(2, ShowState.Normal, new(20, 20, 110, 110))]);
        var before = new UndoSnapshot([new(1, ShowState.Normal, new(300, 10, 390, 100)),
            new(2, ShowState.Normal, new(400, 10, 490, 100))]);
        var merged = CommandRouter.MergeUndo(before, original, new HashSet<nint> { 1 });
        Assert.Equal(before.Entries[0], merged.Entries.Single(e => e.Hwnd == 1));
        Assert.Equal(original.Entries[1], merged.Entries.Single(e => e.Hwnd == 2));
    }

    [Fact]
    public void A_launcher_argument_does_not_make_its_command_ours()
    {
        string exe = @"C:\Apps\WindowShuttle.exe";
        Assert.Throws<ArgumentException>(() => ElevatedStartup.NormalizePath("\"C:\\launcher.exe\" \"" + exe + "\""));
        Assert.Equal(exe, ElevatedStartup.NormalizePath("\"" + exe + "\""));
    }

    [Fact]
    public async Task Release_policy_rejects_executable_tags_existing_tags_and_version_regression()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "WindowShuttle.sln")))
            root = Directory.GetParent(root)!.FullName;
        string publisher = Path.Combine(root, "tools", "publish-release.ps1").Replace("'", "''");
        string script = """
            $ErrorActionPreference = 'Stop'
            $env:GITHUB_REPOSITORY = 'test/test'
            $commit = 'a' * 40
            $sandbox = [IO.Directory]::CreateTempSubdirectory('windowshuttle-release-policy-').FullName
            function gh {
                $global:LASTEXITCODE = 0
                if ($args[1] -ceq "repos/test/test/commits/refs/tags/$($case.tag)") {
                    @{sha=($case.sourceCommit ?? $commit)} | ConvertTo-Json -Compress
                    return
                }
                if ($args[1] -notlike '*/releases?per_page=100' -or
                    $args -notcontains '--paginate' -or $args -notcontains '--slurp') { throw "Unexpected gh request: $args" }
                $releases
            }
            function sha256sum {
                if (($args -join ' ') -cne '--strict -c SHA256SUMS.txt') { throw "Unexpected checksum command: $args" }
                $global:LASTEXITCODE = 0
            }
            try {
                $suffixes = 'setup.exe', 'win-x64.zip', 'win-x64-needs-dotnet10.zip', 'win-arm64.zip', 'win-arm64-needs-dotnet10.zip'
                foreach ($case in @(
                    @{tag='v1.2.3$(throw 1)'; error='ParameterArgumentValidationError*'},
                    @{tag='v2.0.0'; error='*already public*'},
                    @{tag='v1.0.0'; error='*newer stable version*'},
                    @{tag='v2.0.1'; error=''},
                    @{tag='v2.0.1'; sourceCommit=('b' * 40); error='*no longer points to the verified commit*'},
                    @{tag='v1.0.0'; error=''; releases='[[]]'}
                )) {
                    $releases = $case.releases ?? '[[],[{"tag_name":"v2.0.0","draft":false,"prerelease":false}]]'
                    $directory = (New-Item -ItemType Directory -Path (Join-Path $sandbox ([guid]::NewGuid()))).FullName
                    $rows = foreach ($suffix in $suffixes) {
                        $name = "WindowShuttle-$($case.tag)-$suffix"
                        $file = Join-Path $directory $name
                        [IO.File]::WriteAllText($file, $name)
                        "$((Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant())  $name"
                    }
                    [IO.File]::WriteAllText((Join-Path $directory 'SHA256SUMS.txt'), ($rows -join [char]10) + [char]10)
                    $failure = $null
                    try { & '__PUBLISHER__' -Phase Guard -AppName WindowShuttle -Tag $case.tag -Commit $commit -AssetDirectory $directory }
                    catch { $failure = $_ }
                    if ($case.error) {
                        if (!$failure -or $failure.Exception.Message -notlike $case.error -and $failure.FullyQualifiedErrorId -notlike $case.error) { throw "Expected $($case.error) for $($case.tag), got $failure" }
                    } elseif ($failure) { throw $failure }
                }
            } finally {
                $resolved = [IO.Path]::GetFullPath($sandbox)
                if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
                    throw 'Unexpected release test cleanup directory'
                }
                Remove-Item -LiteralPath $resolved -Recurse -Force
            }
            """.Replace("__PUBLISHER__", publisher);
        var info = new System.Diagnostics.ProcessStartInfo("pwsh") {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        using var process = System.Diagnostics.Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(15000)) { process.Kill(true); Assert.Fail("Release policy timed out"); }
        Assert.True(process.ExitCode == 0, (await error) + (await output));
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class HeadersOnlyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });
    }

    [Fact]
    public async Task Download_body_obeys_cancellation_after_headers_arrive()
    {
        using var client = new HttpClient(new HeadersOnlyHandler());
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        string path = Path.GetTempFileName();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                UpdateService.DownloadFileAsync("https://example.invalid/package", path, timeout.Token, client));
        }
        finally { File.Delete(path); }
    }
}
