using System.Runtime.InteropServices;
using System.Text;
using Afterstate.Core;
using Screen = System.Windows.Forms.Screen;

namespace Afterstate;

internal sealed record WindowProcess(int Id, long Created, string Executable, string? AppId)
{
    internal bool Matches(string? target) => target != null &&
        (target.Equals(Executable, StringComparison.OrdinalIgnoreCase) || target.Equals(AppId, StringComparison.OrdinalIgnoreCase));

    internal bool CanClose => Id != Environment.ProcessId &&
        !Executable.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(Executable).ToLowerInvariant() is not ("explorer.exe" or "applicationframehost.exe" or
            "shellexperiencehost.exe" or "startmenuexperiencehost.exe" or "searchhost.exe" or "systemsettings.exe");
}

internal sealed record AppWindow(WindowInfo Handle, WindowProcess Process);

internal interface IWindowDesktop
{
    WorkArea[] Screens();
    AppWindow[] Scan();
    string? Target(SessionItem item);
    WindowProcess? Start(SessionItem item);
    WindowLayout? Read(AppWindow window);
    bool Place(AppWindow window, WindowLayout layout);
    bool Activate(AppWindow window);
    bool RequestClose(AppWindow window);
}

internal sealed class WindowDesktop : IWindowDesktop
{
    private static WorkArea Area(Screen screen) =>
        new(screen.DeviceName, screen.WorkingArea.Width, screen.WorkingArea.Height);

    public WorkArea[] Screens() => Screen.AllScreens.OrderByDescending(s => s.Primary).Select(Area).ToArray();

    public AppWindow[] Scan()
    {
        var seen = new Dictionary<int, WindowProcess?>();
        var windows = new List<AppWindow>();
        foreach (var handle in WindowInfo.Visible())
        {
            if (!seen.TryGetValue(handle.ProcessId, out var process))
                seen[handle.ProcessId] = process = Desktop.Inspect(handle.ProcessId);
            if (process != null && Manageable(handle.Frame)) windows.Add(new(handle, process));
        }
        return windows.ToArray();
    }

    public WindowProcess? Start(SessionItem item)
    {
        // Guard against a pre-existing process even on clocks with coarse precision.
        int[]? running = item.CanPosition ? new int[4096] : null;
        int bytes = 0;
        bool listed = running != null && K32EnumProcesses(running, running.Length * sizeof(int), out bytes) &&
            bytes < running.Length * sizeof(int);
        long before = DateTime.UtcNow.ToFileTimeUtc();
        var pid = Desktop.Start(item);
        // Shell activation can hand a request to an old process or a short-lived launcher.
        if (!listed || pid is not > 0 || running.AsSpan(0, bytes / sizeof(int)).Contains(pid.Value)) return null;
        var process = Desktop.Inspect(pid.Value);
        return process?.Created >= before ? process : null;
    }

    public string? Target(SessionItem item)
    {
        try
        {
            if (item.Kind == ItemKind.PackagedApp) return item.Target;
            if (item.Kind == ItemKind.Application)
            {
                if (PackagePath.Family(item.Target) is { } family)
                    return PackagePath.Resolve(family, AppCatalog.Packages()).Target;
                return Path.GetFullPath(item.Target);
            }
            if (item.Kind == ItemKind.Shortcut && File.Exists(item.Target))
                return ShortcutTarget(item.Target);
            if (item.Kind == ItemKind.File) return Association(Path.GetExtension(item.Target));
            if (item.Kind == ItemKind.SteamGame) return Association("steam", protocol: true);
            if (item.Kind == ItemKind.Link)
                return BrowserLaunch.Find(item.Browser) ?? Association(new Uri(item.Target).Scheme, protocol: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or
            ArgumentException or InvalidOperationException or NotSupportedException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Keep normal launch behavior even when an association cannot be resolved.
        }
        return null;
    }

    private static string? ShortcutTarget(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return null;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic? shortcut = null;
        try
        {
            // Only read an existing link. Never run or rewrite the stored arguments.
            shortcut = shell.CreateShortcut(path);
            string? target = shortcut.TargetPath;
            return !string.IsNullOrEmpty(target) && Path.IsPathFullyQualified(target) &&
                target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(target) : null;
        }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject((object)shortcut);
            Marshal.FinalReleaseComObject((object)shell);
        }
    }

    private static string? Association(string extension, bool protocol = false)
    {
        if (string.IsNullOrEmpty(extension)) return null;
        var path = new StringBuilder(2048);
        int length = path.Capacity;
        return AssocQueryStringW(protocol ? 0x1000u : 0u, 2 /* ASSOCSTR_EXECUTABLE */, extension, null, path, ref length) == 0
            ? path.ToString() : null;
    }

    private static bool Current(AppWindow window) => window.Handle.Current && Manageable(window.Handle.Frame) &&
        IsWindowEnabled(window.Handle.Frame) && Desktop.Inspect(window.Handle.ProcessId) == window.Process;

    private static bool Manageable(nint hwnd)
    {
        if ((GetWindowLongW(hwnd, -20 /* GWL_EXSTYLE */) & 0x80) != 0) return false;
        // A console can appear before the main GUI. Neither consoles nor transient
        // dialogs are suitable targets for automatic movement or closure.
        var name = new StringBuilder(160);
        return GetClassNameW(hwnd, name, name.Capacity) != 0 &&
            name.ToString() is not ("ConsoleWindowClass" or "#32770" or "SplashScreenClass");
    }

    public WindowLayout? Read(AppWindow window)
    {
        if (!Current(window)) return null;
        var hwnd = window.Handle.Frame;
        var placement = Placement.Empty();
        if (!GetWindowPlacement(hwnd, ref placement)) return null;
        var screen = Screen.FromHandle(hwnd);
        var bounds = screen.Bounds;
        var rect = placement.Normal;
        // A snapped window's current bounds may differ from its restore rectangle.
        if (placement.Show == 1 && GetWindowRect(hwnd, out var actual))
        {
            rect = actual;
            bounds = screen.WorkingArea;
        }
        if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return null;
        return WindowLayout.Fit(Area(screen), rect.Left - bounds.Left, rect.Top - bounds.Top,
            rect.Right - rect.Left, rect.Bottom - rect.Top, placement.Show == 3);
    }

    public bool Place(AppWindow window, WindowLayout layout)
    {
        if (!layout.IsValid() || !Current(window)) return false;
        var hwnd = window.Handle.Frame;
        var screen = Screen.AllScreens.FirstOrDefault(s =>
            s.DeviceName.Equals(layout.Area.Device, StringComparison.OrdinalIgnoreCase)) ?? Screen.PrimaryScreen;
        if (screen == null) return false;
        WindowLayout fit = layout.On(Area(screen));
        // WINDOWPLACEMENT uses workspace coordinates: the taskbar offset is already subtracted.
        int x = screen.Bounds.Left + fit.X, y = screen.Bounds.Top + fit.Y;
        var placement = Placement.Empty();
        if (!GetWindowPlacement(hwnd, ref placement) || !Current(window)) return false;
        placement.Flags = 4; // WPF_ASYNCWINDOWPLACEMENT
        placement.Show = fit.Maximized ? 3 : 1;
        placement.Normal = new(x, y, x + fit.Width, y + fit.Height);
        return SetWindowPlacement(hwnd, ref placement);
    }

    public bool Activate(AppWindow window) => Current(window) && window.Handle.Activate();

    public bool RequestClose(AppWindow window) => window.Process.CanClose && Current(window) &&
        PostMessageW(window.Handle.Frame, 0x0010 /* WM_CLOSE */, 0, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect(int left, int top, int right, int bottom)
    {
        public int Left = left, Top = top, Right = right, Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Size, Flags, Show;
        public int MinX, MinY, MaxX, MaxY;
        public Rect Normal;
        public static Placement Empty() => new() { Size = Marshal.SizeOf<Placement>() };
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool K32EnumProcesses([Out] int[] ids, int capacity, out int used);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint hwnd, ref Placement value);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint hwnd, ref Placement value);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryStringW(uint flags, uint kind, string value, string? extra, StringBuilder path, ref int size);
}
