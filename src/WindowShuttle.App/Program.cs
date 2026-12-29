using System.IO;
using System.Runtime.InteropServices;
using WindowShuttle.Core;
using WindowShuttle.Core.Native;

namespace WindowShuttle.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The helper must return before constructing WPF or taking the resident instance's mutex.
        if (ElevatedStartup.TryHandleHelper(args, ElevatedStartup.Options, LogStartupHelperError, out int code))
            return code;
        if (args is ["--prepare-uninstall"])
        {
            if (ElevatedStartup.Options.UseStartupShortcut) return 4;
            var result = ElevatedStartup.ChangeAsync(StartupOperation.UninstallInstalled, ElevatedStartup.Options)
                .GetAwaiter().GetResult();
            if (result.Outcome is StartupOutcome.Applied or StartupOutcome.Unchanged) return 0;
            if (result.Outcome != StartupOutcome.Cancelled)
                try { LogStartupHelperError(new IOException(result.Detail)); } catch { }
            return 4;
        }
        var cli = args.Where(a => a != "--tray").ToArray();
        if (cli.Length == 0) return RunDesktop();
        AttachConsole(-1);
        if (cli.Contains("--smoke") || cli.Contains("--shots")) return RunDesktop();

        try
        {
            if (CliParser.IsHelp(cli))
            {
                Console.WriteLine(CliParser.Usage);
                return 0;
            }
            if (CliParser.IsQuerySession(cli)) return RunQuery(session: true);
            var command = CliParser.Parse(cli);
            if (command is null)
            {
                Console.Error.WriteLine(CliParser.Usage);
                return 3;
            }
            // Validate before IPC so the caller gets the same diagnostic with or without a tray instance.
            if (command.ToMonitor is int target)
            {
                var monitors = MonitorProbe.GetMonitors();
                if (SwapPlanner.AtPosition(monitors, target) is null)
                {
                    var valid = string.Join(", ", Enumerable.Range(1, monitors.Count));
                    Console.Error.WriteLine($"error: no monitor at position {target}; valid positions: {valid}");
                    return 3;
                }
            }
            if (command.Action == WindowShuttleAction.List) return RunQuery(session: false);
            if (command.Action != WindowShuttleAction.Identify) return App.RunCommand(command, cli);
        }
        catch (Exception ex) { return App.ReportCommandError(ex); }
        return RunDesktop(identifyOnly: true);
    }

    private static int RunQuery(bool session)
    {
        try
        {
            var settings = SettingsStore.Load(SettingsStore.DefaultPath);
            if (session) DesktopQuery.Serve(Console.In, Console.Out, settings.SkipFullscreen);
            else Console.WriteLine(DesktopQuery.ListJson(settings.SkipFullscreen));
            return 0;
        }
        catch (Exception ex)
        {
            return App.ReportCommandError(ex, "query failed; see crash.log");
        }
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    private static int RunDesktop(bool identifyOnly = false)
    {
        var app = new App { IdentifyOnly = identifyOnly };
        app.InitializeComponent();
        return app.Run();
    }

    internal static string StartupLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowShuttle", "Startup");

    internal static void LogStartupHelperError(Exception error)
    {
        if (!Path.IsPathFullyQualified(StartupLogDirectory)) return;
        Directory.CreateDirectory(StartupLogDirectory);
        // Create a new diagnostic file instead of opening an existing file from an elevated process.
        using var file = File.Open(Path.Combine(StartupLogDirectory, $"startup-{Guid.NewGuid():N}.log"),
            FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(file);
        writer.WriteLine(DateTimeOffset.Now.ToString("O"));
        writer.WriteLine(error);
    }
}
