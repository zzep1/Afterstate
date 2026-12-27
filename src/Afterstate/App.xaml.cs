using System.Windows;
using Afterstate.Core;

namespace Afterstate;

public partial class App : Application
{
    internal static readonly string DataPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Afterstate", "Sessions");

    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = new Mutex(true, @"Local\Afterstate.SessionLibrary", out bool first);
        if (!first)
        {
            MessageBox.Show("Afterstate уже запущен. Переключитесь на открытое окно.", "Afterstate");
            Shutdown();
            return;
        }
        MainWindow = new MainWindow(new SessionStore(DataPath), Desktop.Open);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
