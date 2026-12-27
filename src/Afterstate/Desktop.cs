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
    public static void Open(SessionItem item)
    {
        if (item.Kind == ItemKind.Application && PackagePath.Family(item.Target) is { } family)
            item = PackagePath.Resolve(family, AppCatalog.Packages());
        if (item.Kind == ItemKind.PackagedApp)
        {
            PackagedApp.Activate(item.Target);
            return;
        }

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = item.Target,
            UseShellExecute = true,
            ErrorDialog = false
        });
    }

    // Only top-level app windows. Do not retain window titles or command lines.
    public static SessionItem[] Applications()
    {
        var seen = new HashSet<int> { Environment.ProcessId };
        var programs = new Dictionary<string, SessionItem>(StringComparer.OrdinalIgnoreCase);
        var packages = new Lazy<SessionItem[]>(AppCatalog.Packages);
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindowTextLengthW(window) == 0 ||
                GetWindow(window, 4 /* GW_OWNER */) != 0 ||
                (DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) == 0 && cloaked != 0))
                return true;

            GetWindowThreadProcessId(window, out int pid);
            if (pid <= 0 || !seen.Add(pid)) return true;
            using var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (process.IsInvalid) return true;
            var buffer = new StringBuilder(1024);
            var length = buffer.Capacity;
            var path = QueryFullProcessImageNameW(process, 0, buffer, ref length) ? buffer.ToString() : "";
            if (Path.GetFileNameWithoutExtension(path) is "ApplicationFrameHost" or "ShellExperienceHost"
                or "TextInputHost" or "StartMenuExperienceHost" or "SearchHost" or "LockApp" or "SystemSettings")
                return true;

            var id = PackagedApp.IdForProcess(process);
            if (id != null || PackagePath.Family(path) != null)
            {
                try
                {
                    var app = id == null ? null : packages.Value.FirstOrDefault(entry =>
                        entry.Target.Equals(id, StringComparison.OrdinalIgnoreCase));
                    if (app == null && PackagePath.Family(path) is { } family)
                        app = PackagePath.Resolve(family, packages.Value);
                    if (app != null) programs.TryAdd(app.Target, app);
                }
                catch (Exception ex) when (ex is ExternalException or IOException or InvalidOperationException
                    or UnauthorizedAccessException)
                {
                    // A missing or ambiguous package can still be selected manually in Installed.
                }
            }
            else if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                programs.TryAdd(path, new(ItemKind.Application, path));
            return true;
        }, 0);

        return programs.Values
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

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

    private delegate bool WindowCallback(nint window, nint state);

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);
}
