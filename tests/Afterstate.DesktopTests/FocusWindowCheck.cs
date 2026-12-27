using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Afterstate;
using Afterstate.Core;

internal static class FocusWindowCheck
{
    private const string ChildSwitch = "--afterstate-focus-child";
    private const string Signal = "AfterstateFocus-";

    public static bool HandleChild(string[] args)
    {
        if (args.Length != 2 || args[0] != ChildSwitch || !Guid.TryParseExact(args[1], "N", out _))
            return false;

        using var stop = EventWaitHandle.OpenExisting(Signal + args[1]);
        var app = new Application();
        var window = TestWindow("Окно для восстановления");
        window.ShowActivated = false;
        window.WindowState = WindowState.Minimized;
        app.Startup += async (_, _) =>
        {
            // Also close automatically if the parent is interrupted.
            await Task.Run(() => stop.WaitOne(TimeSpan.FromSeconds(15)));
            app.Shutdown();
        };
        app.Run(window);
        return true;
    }

    public static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = TestWindow("Проверка переключения окон");
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Exercise(new WindowInteropHelper(window).Handle);
                Console.WriteLine("PASS  Restored and activated the minimized child window");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run(window);
    }

    private static Window TestWindow(string message) => new()
    {
        Title = "Afterstate",
        Content = message,
        Width = 280,
        Height = 85,
        WindowStartupLocation = WindowStartupLocation.CenterScreen
    };

    private static async Task Exercise(nint parent)
    {
        var executable = Environment.ProcessPath;
        if (executable == null || Path.GetFileName(executable) != "Afterstate.DesktopTests.exe")
            throw new InvalidOperationException("Run the focus check through the test executable.");

        // Desktop.TryFocus matches by executable and excludes the calling process.
        foreach (var other in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (other)
                if (other.Id != Environment.ProcessId)
                    throw new InvalidOperationException("Run the focus check without other desktop tests.");
        }

        var id = Guid.NewGuid().ToString("N");
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, Signal + id);
        using var child = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { ChildSwitch, id }
        }) ?? throw new InvalidOperationException("Could not start the child window.");
        try
        {
            // Wait for a real top-level minimized window on the interactive desktop.
            var elapsed = Stopwatch.StartNew();
            nint target;
            while (true)
            {
                if (child.HasExited) throw new InvalidOperationException("The child window closed before the check.");
                target = WindowInfo.Visible().Find(w => w.FramePid == child.Id && w.ProcessId == child.Id).Frame;
                if (target != 0 && IsIconic(target)) break;
                if (elapsed.Elapsed > TimeSpan.FromSeconds(8))
                    throw new TimeoutException("The minimized child was not found in WindowInfo.Visible().");
                await Task.Delay(50);
            }
            if (GetForegroundWindow() != parent)
                throw new InvalidOperationException("Run --focus-window from an active terminal and keep the test in front.");
            if (!Desktop.TryFocus(new SessionItem(ItemKind.Application, executable)))
                throw new InvalidOperationException("Desktop.TryFocus missed the child executable.");

            elapsed.Restart();
            while (GetForegroundWindow() != target || IsIconic(target))
            {
                if (child.HasExited || elapsed.Elapsed > TimeSpan.FromSeconds(3))
                    throw new InvalidOperationException("The child was not restored to the foreground.");
                await Task.Delay(25);
            }
        }
        finally
        {
            stop.Set();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
}
