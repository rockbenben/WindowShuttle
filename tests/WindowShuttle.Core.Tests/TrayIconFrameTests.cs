using System.IO;
using WindowShuttle.App;

namespace WindowShuttle.Core.Tests;

public sealed class TrayIconFrameTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(40)]
    [InlineData(48)]
    [InlineData(64)]
    [InlineData(128)]
    public void Loads_the_native_small_icon_frame(int pixels)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "assets", "branding", "windowshuttle.ico")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        using var stream = File.OpenRead(Path.Combine(dir!.FullName, "assets", "branding", "windowshuttle.ico"));
        using var icon = TrayService.LoadTrayIcon(stream, pixels, pixels);
        Assert.Equal(pixels, icon.Width);
        Assert.Equal(pixels, icon.Height);
    }
}
