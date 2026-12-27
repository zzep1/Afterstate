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
        var programs = new Dictionary<string, SessionItem>(StringComparer.OrdinalIgnoreCase);
        var packages = new Lazy<SessionItem[]>(AppCatalog.Packages);
        foreach (var pid in VisibleProcesses())
        {
            using var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (process.IsInvalid) continue;
            var buffer = new StringBuilder(1024);
            var length = buffer.Capacity;
            var path = QueryFullProcessImageNameW(process, 0, buffer, ref length) ? buffer.ToString() : "";
            if (Path.GetFileNameWithoutExtension(path) is "ApplicationFrameHost" or "ShellExperienceHost"
                or "TextInputHost" or "StartMenuExperienceHost" or "SearchHost" or "LockApp" or "SystemSettings")
                continue;

            var id = PackagedApp.IdForProcess(process);
            var family = PackagePath.Family(path);
            if (id == null && family == null)
            {
                if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    programs.TryAdd(path, new(ItemKind.Application, path));
                continue;
            }

            try
            {
                var app = id == null ? null : packages.Value.FirstOrDefault(entry =>
                    entry.Target.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (app == null && family != null) app = PackagePath.Resolve(family, packages.Value);
                if (app != null) programs.TryAdd(app.Target, app);
            }
            catch (Exception ex) when (ex is ExternalException or IOException or InvalidOperationException
                or UnauthorizedAccessException)
            {
                // An unavailable or ambiguous package must not hide unrelated windows.
            }
        }

        return programs.Values
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static HashSet<int> VisibleProcesses()
    {
        // Keep native callbacks short. Query files and the shell only after enumeration.
        var pids = new HashSet<int>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindowTextLengthW(window) == 0 ||
                GetWindow(window, 4 /* GW_OWNER */) != 0 ||
                (DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) == 0 && cloaked != 0))
                return true;

            var name = new StringBuilder(128);
            GetClassNameW(window, name, name.Capacity);
            if (name.ToString() == "ApplicationFrameWindow")
            {
                // Older Store apps draw a child window inside ApplicationFrameHost.
                EnumChildWindows(window, (child, state) =>
                {
                    GetClassNameW(child, name, name.Capacity);
                    if (name.ToString() == "Windows.UI.Core.CoreWindow")
                    {
                        GetWindowThreadProcessId(child, out int childId);
                        pids.Add(childId);
                    }
                    return true;
                }, 0);
            }
            else
            {
                GetWindowThreadProcessId(window, out int pid);
                pids.Add(pid);
            }
            return true;
        }, 0);
        pids.Remove(Environment.ProcessId);
        pids.Remove(0);
        return pids;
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);
}
