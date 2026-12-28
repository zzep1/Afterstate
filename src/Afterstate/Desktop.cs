using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using Afterstate.Core;

namespace Afterstate;

internal static class Desktop
{
    public static void Open(SessionItem item) => Start(item);

    internal static int? Start(SessionItem item)
    {
        if (item.Kind == ItemKind.File && InternetShortcut.IsShortcut(item.Target))
            throw new InvalidDataException("Сначала проверьте тип интернет-ярлыка.");
        if (item.Kind == ItemKind.PackagedApp)
        {
            return (int)PackagedApp.Activate(item.Target);
        }

        using var process = Process.Start(item.Kind == ItemKind.Link ? BrowserLaunch.Request(item) : new ProcessStartInfo
        {
            FileName = item.Kind == ItemKind.SteamGame ? SteamAddress(item.Target) : item.Target,
            UseShellExecute = true,
            ErrorDialog = false
        });
        return process?.Id;
    }

    internal static string SteamAddress(string id) => SessionItem.IsSteamId(id)
        ? "steam://rungameid/" + id
        : throw new InvalidDataException("Проверьте идентификатор игры Steam.");

    public static SessionItem[] Applications() => QuickSave.Candidates(ScanApplications().Running);

    internal static (SessionItem[] Running, SessionItem[] Packages) ScanApplications()
    {
        var packages = new Lazy<SessionItem[]>(AppCatalog.Packages);
        var running = RunningWindows(packages).Select(entry => entry.App).ToArray();
        // Reuse this scan's catalog for old WindowsApps paths without another shell query.
        return (running, packages.IsValueCreated ? packages.Value : []);
    }

    internal static bool TryFocus(SessionItem item) =>
        TryFocus(item, RunningWindows(new(AppCatalog.Packages), item), window => window.Activate());

    internal static bool TryFocus(SessionItem item, IEnumerable<(WindowInfo Window, SessionItem App)> windows,
        Func<WindowInfo, bool> activate)
    {
        // A shortcut may encode a profile or game. Documents must each get their own request.
        if (item.Kind is not (ItemKind.Application or ItemKind.PackagedApp)) return false;
        foreach (var (window, app) in windows)
        {
            if (item.Kind != app.Kind || !item.Matches(app)) continue;
            if (activate(window)) return true;
            throw new InvalidOperationException("Не удалось переключиться на найденное окно. " +
                "Откройте его вручную или повторите запуск без переключения.");
        }
        return false;
    }

    // Only retain process identities during one scan. Do not retain titles or command lines.
    private static IEnumerable<(WindowInfo Window, SessionItem App)> RunningWindows(
        Lazy<SessionItem[]> packages, SessionItem? target = null)
    {
        var programs = new Dictionary<int, SessionItem?>();
        foreach (var window in WindowInfo.Visible())
        {
            if (!programs.TryGetValue(window.ProcessId, out var app))
                programs[window.ProcessId] = app = ReadProgram(window.ProcessId, packages, target);
            if (app != null) yield return (window, app);
        }
    }

    private static SessionItem? ReadProgram(int pid, Lazy<SessionItem[]> packages, SessionItem? target)
    {
        using var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process.IsInvalid) return null;
        var buffer = new StringBuilder(1024);
        var length = buffer.Capacity;
        var path = QueryFullProcessImageNameW(process, 0, buffer, ref length) ? buffer.ToString() : "";
        if (Path.GetFileNameWithoutExtension(path) is "ApplicationFrameHost" or "ShellExperienceHost"
            or "TextInputHost" or "StartMenuExperienceHost" or "SearchHost" or "LockApp" or "SystemSettings")
            return null;

        return IdentifyProgram(path, PackagedApp.IdForProcess(process), packages, target);
    }

    internal static SessionItem? IdentifyProgram(string path, string? id, Lazy<SessionItem[]> packages, SessionItem? target)
    {
        try
        {
            // With a known AUMID only the picker needs a localized name from the Start menu.
            if (id != null)
                return target != null ? new(ItemKind.PackagedApp, id) : packages.Value.FirstOrDefault(entry =>
                    entry.Target.Equals(id, StringComparison.OrdinalIgnoreCase));

            if (PackagePath.Family(path) is { } family)
            {
                if (target != null && (target.Kind != ItemKind.PackagedApp ||
                    !target.Target.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase))) return null;
                return PackagePath.Resolve(family, packages.Value);
            }

            return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new(ItemKind.Application, path) : null;
        }
        catch (Exception ex) when (ex is ExternalException or IOException or InvalidOperationException
            or UnauthorizedAccessException)
        {
            // An unavailable or ambiguous package must not hide unrelated windows.
            return null;
        }
    }

    internal static WindowProcess? Inspect(int pid)
    {
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle.IsInvalid || !GetProcessTimes(handle, out long started, out _, out _, out _)) return null;
        var path = new StringBuilder(2048);
        var length = path.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length)) return null;
        return new(pid, started, path.ToString(), PackagedApp.IdForProcess(handle));
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created,
        out long exited, out long kernelTime, out long userTime);

    public static byte[] CapturePrimaryScreen()
    {
        var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException("Основной монитор недоступен.");
        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var desktop = Graphics.FromImage(full))
            desktop.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

        int width = Math.Min(960, bounds.Width);
        int height = Math.Max(1, (int)Math.Round(width * (double)bounds.Height / bounds.Width));
        using var scaled = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(full, 0, 0, width, height);
        }
        using var buffer = new MemoryStream();
        scaled.Save(buffer, ImageFormat.Jpeg);
        return buffer.ToArray();
    }

    public static BitmapSource? Preview(string? file)
    {
        if (file is null) return null;
        try
        {
            using var stream = File.OpenRead(file);
            return Decode(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or FileFormatException or ArgumentException or COMException)
        {
            return null;
        }
    }

    public static BitmapSource Decode(Stream stream)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 540;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref int length);
}
