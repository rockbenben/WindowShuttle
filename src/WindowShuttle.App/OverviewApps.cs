using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using WindowShuttle.Core;

namespace WindowShuttle.App;

internal sealed record OverviewApp(string? Path, int Count);
internal sealed record AppArtwork(string Name, BitmapSource? Icon);

// Only the map needs process metadata. Keep it out of the desktop-wide move and hook paths.
internal sealed class OverviewApps
{
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string className, string? title);

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        StringBuilder path, ref int size);

    private readonly Dictionary<uint, string?> _paths = [];
    private readonly Dictionary<string, Task<AppArtwork>> _art = new(StringComparer.OrdinalIgnoreCase);

    // Process IDs may be recycled between snapshots. Artwork is reusable by executable path.
    public void BeginSnapshot()
    {
        _paths.Clear();
        if (_art.Count > 128) _art.Clear();
    }

    private static string? Executable(uint pid)
    {
        using var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process.IsInvalid) return null;
        int size = 1024;
        var path = new StringBuilder(size);
        return QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString() : null;
    }

    public (string? Path, uint Pid) Resolve(WindowFacts window, IReadOnlyDictionary<nint, string>? samples)
    {
        if (samples != null) return (samples.GetValueOrDefault(window.Hwnd), 0);

        var hwnd = window.Hwnd;
        // Several packaged apps can share ApplicationFrameHost.
        if (window.ClassName == "ApplicationFrameWindow")
        {
            var child = FindWindowExW(hwnd, 0, "Windows.UI.Core.CoreWindow", null);
            if (child != 0) hwnd = child;
        }
        GetWindowThreadProcessId(hwnd, out var pid);
        if (!_paths.TryGetValue(pid, out var path))
            _paths[pid] = path = pid == 0 ? null : Executable(pid);
        return (path, pid);
    }

    public OverviewApp[] Group(WindowFacts[] windows, IReadOnlyDictionary<nint, string>? samples = null)
    {
        var groups = new Dictionary<string, OverviewApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var window in windows)
        {
            var (path, pid) = Resolve(window, samples);

            // Never merge unrelated inaccessible windows just because their display names match.
            var key = path ?? (pid == 0 ? $"hwnd:{window.Hwnd}" : $"pid:{pid}");
            groups[key] = new(path, (groups.GetValueOrDefault(key)?.Count ?? 0) + 1);
        }
        return groups.Values.ToArray();
    }

    public Task<AppArtwork> Artwork(string path, bool synchronous)
    {
        if (!_art.TryGetValue(path, out var task))
            _art[path] = task = synchronous ? Task.FromResult(ReadArtwork(path)) : Task.Run(() => ReadArtwork(path));
        return task;
    }

    internal static string DisplayName(string filename, string? description, string? product)
    {
        // Some Electron builds keep the runtime description but ship their own product name.
        static bool Usable(string? value) => !string.IsNullOrWhiteSpace(value)
            && !value.Equals("Electron", StringComparison.OrdinalIgnoreCase);
        if (Usable(description)) return description!;
        return Usable(product) ? product! : filename;
    }

    private static AppArtwork ReadArtwork(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        BitmapSource? image = null;
        try
        {
            // Do not contact a network share to fill an optional visual.
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return new(name, null);
            var info = FileVersionInfo.GetVersionInfo(path);
            name = DisplayName(name, info.FileDescription?.Trim(), info.ProductName?.Trim());
            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 32);
            if (icon != null)
            {
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                image = bitmap;
            }
        }
        catch (Exception)
        {
            // A protected or just-removed executable still has a usable filename.
        }
        return new(name, image);
    }
}
