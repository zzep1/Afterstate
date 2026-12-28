using System.Diagnostics;
using System.IO;
using System.Windows;
using Afterstate;
using Afterstate.Core;
using static Program;

// Optional integration check. Run only the two temporary copies of this test program.
internal static class WorkspaceWindowCheck
{

    internal static bool Child()
    {
        if (Path.GetFileName(Environment.ProcessPath) is not ("AfterstateStudySample.exe" or "AfterstateOfficeSample.exe"))
            return false;
        string marker = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-id"));
        if (!Guid.TryParseExact(marker, "N", out _)) throw new InvalidDataException("Invalid test id");
        using var stop = EventWaitHandle.OpenExisting("Afterstate-End-" + marker);
        using var veto = EventWaitHandle.OpenExisting("Afterstate-Veto-" + marker);
        var app = new Application();
        var window = new Window
        {
            Title = "Afterstate · проверка расположения",
            Content = "Тестовое окно Afterstate",
            Width = 340, Height = 170, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        bool editor = string.Equals(Path.GetFileName(Environment.ProcessPath), "AfterstateStudySample.exe", StringComparison.OrdinalIgnoreCase);
        bool done = false;
        window.Closing += (_, e) =>
        {
            if (editor && !done) { e.Cancel = true; veto.Set(); }
        };
        window.Loaded += async (_, _) =>
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, Path.GetFileName(Environment.ProcessPath) + ".ready"), "ready");
            await Task.Run(() => stop.WaitOne(TimeSpan.FromSeconds(35)));
            done = true;
            window.Close();
        };
        app.Run(window);
        return true;
    }

    internal static async Task Run()
    {
        if (Path.GetFileName(Environment.ProcessPath) != "Afterstate.DesktopTests.exe")
            throw new InvalidOperationException("Run the workspace test through its apphost.");
        var temp = Directory.CreateTempSubdirectory("Afterstate-Workspace-");
        string marker = Guid.NewGuid().ToString("N");
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, "Afterstate-End-" + marker);
        using var veto = new EventWaitHandle(false, EventResetMode.AutoReset, "Afterstate-Veto-" + marker);
        var processes = new List<Process>();
        try
        {
            foreach (var file in new[] { "Afterstate.DesktopTests.dll", "Afterstate.DesktopTests.runtimeconfig.json",
                "Afterstate.DesktopTests.deps.json", "Afterstate.dll", "Afterstate.Core.dll" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(temp.FullName, file));
            var desktop = new WindowDesktop();
            var workspace = new WindowSessions(desktop, 36);
            var screen = desktop.Screens()[0];
            var left = WindowLayout.Fit(screen, 65, 80, 455, 265);
            var right = WindowLayout.Fit(screen, screen.Width - 490, 65, 470, 305);
            SessionItem TestApp(string name, WindowLayout layout)
            {
                string path = Path.Combine(temp.FullName, name);
                File.Copy(Environment.ProcessPath!, path);
                return new SessionItem(ItemKind.Application, path) { Layout = layout };
            }
            var editor = TestApp("AfterstateStudySample.exe", left);
            var second = TestApp("AfterstateOfficeSample.exe", right);
            File.WriteAllText(Path.Combine(temp.FullName, "test-id"), marker);
            var session = new Session { Title = "Два окна", Items = [editor, second] };
            var batch = workspace.Begin(true);
            foreach (var item in session.Items) batch.Open(item);
            var detail = await batch.FinishAsync(session, session.Items, true, CancellationToken.None);
            AppWindow Find(SessionItem item) => desktop.Scan().Single(w => w.Process.Matches(item.Target));
            var a = Find(editor);
            var b = Find(second);
            foreach (var window in new[] { a, b }) processes.Add(Process.GetProcessById(window.Process.Id));
            Assert(processes.All(child => !child.HasExited && child.Responding), "Both test processes are running");
            Assert(session.Items.All(item => File.Exists(Path.Combine(temp.FullName, Path.GetFileName(item.Target) + ".ready"))),
                "Only real GUI windows are selected after both test hosts have started");
            await Until(() => desktop.Read(a) == left && desktop.Read(b) == right, "Initial positions. " + detail);
            Assert(true, "Two newly launched test windows take their exact sizes and positions");
            var captured = workspace.Capture(session.Items);
            Assert(captured.Select(row => row.Layout).SequenceEqual([left, right]), "Real positions can be captured without taking screenshots");
            var maximized = left with { Maximized = true };
            Assert(desktop.Place(a, maximized), "Windows accepted the maximize request");
            await Until(() => desktop.Read(a)?.Maximized == true, "Maximized window");
            Assert(desktop.Place(a, left), "Windows accepted the normal placement");
            await Until(() => desktop.Read(a) == left, "Return from maximized state");

            var next = new Session { Title = "Второе окно", Items = [second] };
            batch = workspace.Begin(true);
            Assert(batch.Reuse(second), "The shared test window is recognized without relaunching it");
            detail = await batch.FinishAsync(next, next.Items, true, CancellationToken.None);
            var observed = await Task.Run(() => veto.WaitOne(TimeSpan.FromSeconds(4)));
            Assert(observed,
                "The old test window receives a standard close request");
            Assert(Find(editor) == a && Find(second) == b && detail.Contains("закрытие"),
                "A close veto is respected and the shared window stays open");

            var last = new Session { Title = "Возврат", Items = [editor] };
            batch = workspace.Begin(true);
            Assert(batch.Reuse(editor), "A placement can reuse the only visible window");
            await batch.FinishAsync(last, last.Items, true, CancellationToken.None);
            await Until(() => processes[1].HasExited, "Normal close of the remaining tracked test program");
            Assert(Find(editor) == a && !veto.WaitOne(0), "Switching again closes only the second test window");
        }
        finally
        {
            stop.Set();
            foreach (var child in processes)
            {
                using (child) await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            }
            // Let the test apphost release its executable even if startup failed during the check.
            for (int i = 0; i < 40 && temp.Exists; i++)
            {
                try { temp.Delete(true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
            }
        }
    }

    private static async Task Until(Func<bool> ready, string condition)
    {
        for (int i = 0; i < 60; i++) { if (ready()) return; await Task.Delay(60); }
        throw new TimeoutException(condition);
    }
}
