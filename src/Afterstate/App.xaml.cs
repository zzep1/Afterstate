using System.Windows;
using Afterstate.Core;

namespace Afterstate;

public partial class App : Application
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Afterstate");
    internal static readonly string DataPath = Path.Combine(Root, "Sessions");
    private InstanceSignal? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length > 0 && e.Args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
        {
            // The browser supplies the origin followed by its optional parent-window handle.
            if (e.Args[0] != BrowserSetup.Origin || !Console.IsInputRedirected || !Console.IsOutputRedirected)
            {
                Shutdown(1);
                return;
            }
            int result = TabBridge.ForwardAsync(e.Args[0], Console.OpenStandardInput(),
                Console.OpenStandardOutput(), TabBridge.PipeName).GetAwaiter().GetResult();
            Shutdown(result);
            return;
        }
        base.OnStartup(e);
        _instance = new InstanceSignal(@"Local\Afterstate.SessionLibrary");
        if (!_instance.First)
        {
            if (!_instance.ShowExisting())
                MessageBox.Show("Afterstate уже запущен. Переключитесь на открытое окно.", "Afterstate");
            Shutdown();
            return;
        }

        var window = new MainWindow(new SessionStore(DataPath), Desktop.Open, new PreferenceStore(Root))
        {
            Workspace = new WindowSessions(new WindowDesktop())
        };
        MainWindow = window;
        _instance.Listen(() => Dispatcher.InvokeAsync(window.ShowFromTray));
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}

// Older versions use the same named mutex. An event lets a second launch ask
// the first instance to restore its window, including when it is hidden.
internal sealed class InstanceSignal : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _name;
    private readonly EventWaitHandle? _show;
    private RegisteredWaitHandle? _wait;
    public bool First { get; }

    public InstanceSignal(string name)
    {
        _name = name + ".Show";
        _mutex = new Mutex(false, name, out bool first);
        First = first;
        if (first) _show = new EventWaitHandle(false, EventResetMode.AutoReset, _name);
    }

    public void Listen(Action show)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_show!, (_, _) => show(), null, Timeout.Infinite, false);
    }

    public bool ShowExisting()
    {
        if (!EventWaitHandle.TryOpenExisting(_name, out var signal)) return false;
        using (signal) return signal.Set();
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _show?.Dispose();
        _mutex.Dispose();
    }
}
