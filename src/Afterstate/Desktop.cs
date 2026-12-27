using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Afterstate.Core;

namespace Afterstate;

internal static class Desktop
{
    public static void Open(SessionItem item)
    {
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
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindowTextLengthW(window) == 0 ||
                GetWindow(window, 4 /* GW_OWNER */) != 0 ||
                (DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) == 0 && cloaked != 0))
                return true;

            GetWindowThreadProcessId(window, out int pid);
            if (pid <= 0 || !seen.Add(pid)) return true;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.ProcessName is "ApplicationFrameHost" or "ShellExperienceHost" or "TextInputHost"
                    or "StartMenuExperienceHost" or "SearchHost" or "LockApp" or "SystemSettings")
                    return true;
                var path = process.MainModule?.FileName;
                if (path != null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) paths.Add(path);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                // A window can disappear mid-enumeration or belong to an elevated process.
            }
            return true;
        }, 0);

        return paths.Select(p => new SessionItem(ItemKind.Application, p))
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

    private delegate bool WindowCallback(nint window, nint state);

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);
}
