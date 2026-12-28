using System.Runtime.InteropServices;
using System.Text;

namespace Afterstate;

// For a hosted Store app the frame and the application's content have different owners.
internal readonly record struct WindowInfo(nint Frame, int FramePid, nint Content, int ProcessId)
{
    public static List<WindowInfo> Visible()
    {
        // Keep native callbacks short. Query files and the shell only after enumeration.
        var windows = new List<WindowInfo>();
        EnumWindows((window, _) =>
        {
            if (!IsVisibleApp(window)) return true;
            GetWindowThreadProcessId(window, out int framePid);
            if (framePid == 0 || framePid == Environment.ProcessId) return true;

            var name = new StringBuilder(128);
            GetClassNameW(window, name, name.Capacity);
            if (name.ToString() == "ApplicationFrameWindow")
            {
                EnumChildWindows(window, (child, state) =>
                {
                    GetClassNameW(child, name, name.Capacity);
                    if (name.ToString() == "Windows.UI.Core.CoreWindow")
                    {
                        GetWindowThreadProcessId(child, out int childPid);
                        if (childPid != 0 && childPid != Environment.ProcessId)
                            windows.Add(new(window, framePid, child, childPid));
                    }
                    return true;
                }, 0);
            }
            else windows.Add(new(window, framePid, window, framePid));
            return true;
        }, 0);
        return windows;
    }

    // Window handles can be reused between enumeration and an operation.
    public bool Current => IsVisibleApp(Frame) && BelongsTo(Frame, FramePid) &&
        (Content == Frame || (IsChild(Frame, Content) && BelongsTo(Content, ProcessId)));

    public bool Activate()
    {
        if (!Current) return false;
        if (IsIconic(Frame) && !ShowWindowAsync(Frame, 9 /* SW_RESTORE */)) return false;
        return GetForegroundWindow() == Frame || SetForegroundWindow(Frame);
    }

    private static bool BelongsTo(nint window, int pid) =>
        GetWindowThreadProcessId(window, out int current) != 0 && current == pid;

    private static bool IsVisibleApp(nint window) =>
        IsWindowVisible(window) && GetWindowTextLengthW(window) != 0 &&
        GetWindow(window, 4 /* GW_OWNER */) == 0 &&
        (DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) != 0 || cloaked == 0);

    private delegate bool WindowCallback(nint window, nint state);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);
}
