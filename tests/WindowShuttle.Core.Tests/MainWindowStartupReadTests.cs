using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using WindowShuttle.App;

namespace WindowShuttle.Core.Tests;

[Collection(MainWindowWpfCollection.Name)]
public class MainWindowStartupReadTests(WpfTestHost host)
{
    [Theory]
    [InlineData(false, StartupOperation.Install)]
    [InlineData(true, StartupOperation.Plain)]
    public async Task Repair_rejects_a_different_selection_and_the_loaded_toggle_applies_it(
        bool elevated, StartupOperation expectedSwitch)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var cancellation = TestContext.Current.CancellationToken;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var change = new TaskCompletionSource<StartupResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new List<StartupOperation>();
        bool readUnavailable = false;
        var confirmed = new StartupState(elevated ? StartupMode.Administrator : StartupMode.Plain, true, elevated);
        var switched = new StartupState(elevated ? StartupMode.Plain : StartupMode.Administrator, true, !elevated);
        var window = host.Invoke(() =>
        {
            global::WindowShuttle.App.App.Cfg = new Settings();
            var w = new MainWindow(inspectStartup: false,
                () => readUnavailable ? null : change.Task.IsCompletedSuccessfully ? switched : confirmed,
                operation =>
                {
                    operations.Add(operation);
                    return loaded.Task.IsCompleted ? change.Task : Task.FromResult(new StartupResult(StartupOutcome.Unchanged));
                }) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            w.Loaded += (_, _) => loaded.TrySetResult();
            w.StartupRepair.IsEnabledChanged += (_, _) =>
            {
                if (w.StartupRepair.IsEnabled && change.Task.IsCompletedSuccessfully) refreshed.TrySetResult();
            };
            return w;
        });

        try
        {
            await host.Invoke(() => window.RefreshStartupAsync());
            host.Invoke(() =>
            {
                Assert.True(window.StartupRepair.IsEnabled);
                // Before Loaded, a selection change does not run the immediate-apply handler.
                window.ElevatedStartupBox.IsChecked = !elevated;
                Assert.False(window.StartupRepair.IsEnabled);
            });
            readUnavailable = true;
            await host.Invoke(() => window.RefreshStartupAsync());
            await host.Invoke(() => window.ApplyStartupMode(repair: true));
            await host.Invoke(() => window.ApplyStartupMode());
            host.Invoke(() =>
            {
                Assert.True(window.StartupBox.IsChecked);
                Assert.Equal(!elevated, window.ElevatedStartupBox.IsChecked);
                Assert.False(window.ElevatedStartupBox.IsEnabled);
                Assert.False(window.StartupRepair.IsEnabled);
                Assert.Empty(operations);
            });
            readUnavailable = false;
            await host.Invoke(() => window.RefreshStartupAsync());
            host.Invoke(() =>
            {
                Assert.Empty(operations);
                Assert.Equal(!elevated, window.ElevatedStartupBox.IsChecked);
                Assert.True(window.ElevatedStartupBox.IsEnabled);
                Assert.False(window.StartupRepair.IsEnabled);
                window.ElevatedStartupBox.IsChecked = elevated;
                Assert.True(window.StartupRepair.IsEnabled);
                window.Show();
            });
            await loaded.Task.WaitAsync(timeout, cancellation);

            host.Invoke(() =>
            {
                ((IToggleProvider)new CheckBoxAutomationPeer(window.ElevatedStartupBox)).Toggle();
                Assert.Equal(expectedSwitch, Assert.Single(operations));
                Assert.False(window.StartupRepair.IsEnabled);
            });
            await host.Invoke(() => window.ApplyStartupMode(repair: true)).WaitAsync(timeout, cancellation);
            host.Invoke(() => Assert.Single(operations));
            change.SetResult(new(StartupOutcome.Applied));
            await refreshed.Task.WaitAsync(timeout, cancellation);
            host.Invoke(() =>
            {
                Assert.Equal(!elevated, window.ElevatedStartupBox.IsChecked);
                Assert.True(window.StartupRepair.IsEnabled);
                Assert.Single(operations);
            });
        }
        finally
        {
            change.TrySetResult(new(StartupOutcome.Cancelled));
            host.Invoke(window.Close);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_read_allows_an_ordinary_save_and_only_confirmed_mode_can_be_repaired(bool elevated)
    {
        var confirmed = new StartupState(elevated ? StartupMode.Administrator : StartupMode.Plain, true, elevated);
        var started = new TaskCompletionSource();
        using var release = new ManualResetEventSlim();
        var change = new TaskCompletionSource<StartupResult>();
        var operations = new List<StartupOperation>();
        int reads = 0;
        var window = host.Invoke(() =>
        {
            global::WindowShuttle.App.App.Cfg = new Settings { SkipFullscreen = true };
            SettingsStore.Save(SettingsStore.DefaultPath, global::WindowShuttle.App.App.Cfg);
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var w = new MainWindow(inspectStartup: false, () =>
            {
                if (dispatcher.CheckAccess()) throw new InvalidOperationException("Reading startup on the UI thread");
                switch (Interlocked.Increment(ref reads))
                {
                    case 1: return confirmed;
                    case 2:
                        started.SetResult();
                        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                        return confirmed;
                    case 3: return null;
                    case 4: return confirmed;
                    default: return confirmed with { NeedsRepair = false };
                }
            }, operation => { operations.Add(operation); return change.Task; })
            { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            w.Show();
            return w;
        });
        try
        {
            await host.Invoke(() => window.RefreshStartupAsync());
            host.Invoke(() => Assert.True(window.StartupRepair.IsEnabled));
            var pending = host.Invoke(() => window.RefreshStartupAsync());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            host.Invoke(() =>
            {
                Assert.False(window.StartupRepair.IsEnabled);
                window.SettingsToggle.IsChecked = true;
                window.UpdateLayout();
                Assert.True(window.SkipFsBox.IsVisible && window.SkipFsBox.IsEnabled);
                Assert.True(window.SkipFsBox.IsChecked);
                ((IToggleProvider)new CheckBoxAutomationPeer(window.SkipFsBox)).Toggle();
                Assert.False(SettingsStore.Load(SettingsStore.DefaultPath).SkipFullscreen);
            });
            await host.Invoke(() => window.ApplyStartupMode(repair: true))
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
            Assert.Empty(operations);

            release.Set();
            await pending;
            host.Invoke(() =>
            {
                Assert.True(window.StartupRepair.IsEnabled);
                Assert.Equal(elevated, window.ElevatedStartupBox.IsChecked);
            });
            Assert.Empty(operations);

            // An unknown result must also keep direct repair calls from changing startup.
            await host.Invoke(() => window.RefreshStartupAsync());
            await host.Invoke(() => window.ApplyStartupMode(repair: true));
            Assert.Empty(operations);

            await host.Invoke(() => window.RefreshStartupAsync());
            var repairing = host.Invoke(() => window.ApplyStartupMode(repair: true));
            Assert.Equal(elevated ? StartupOperation.Repair : StartupOperation.Plain, Assert.Single(operations));
            // A refresh during a write must not start a competing read of the previous mode.
            await host.Invoke(() => window.RefreshStartupAsync());
            Assert.Equal(4, reads);
            change.SetResult(new(StartupOutcome.Applied));
            await repairing;
            host.Invoke(() =>
            {
                Assert.True(window.StartupBox.IsChecked);
                Assert.Equal(elevated, window.ElevatedStartupBox.IsChecked);
                Assert.False(window.StartupRepair.IsEnabled);
            });
            await host.Invoke(() => window.ApplyStartupMode(repair: true));
            Assert.Single(operations);
        }
        finally
        {
            release.Set();
            change.TrySetResult(new(StartupOutcome.Cancelled));
            host.Invoke(window.Close);
        }
    }
}
