using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace Afterstate;

public partial class MainWindow
{
    private readonly PreferenceStore? _preferences;
    private DesktopControls? _desktop;
    private WindowState _visibleState = WindowState.Normal;
    private bool _exiting;
    private bool _closed;
    private bool _exitAfterLaunch;
    private string? _preferenceWarning;

    internal Preferences Options { get; private set; } = new();

    private void ReadPreferences()
    {
        if (_preferences == null) return;
        try { Options = _preferences.Read(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _preferenceWarning = "Настройки недоступны. Используются исходные значения. " + ex.Message;
        }
        UpdateShortcutHint();
    }

    private void UpdateShortcutHint()
    {
        LibraryQuick.ToolTip = WelcomeQuick.ToolTip = Options.Shortcut.ToString();
        CloseButton.ToolTip = Options.KeepInTray ? "Свернуть в трей" : "Закрыть";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_preferences == null) return;
        _desktop = new(this);
        try { _desktop.Apply(Options, () => { }); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ExternalException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A shortcut taken by another app should not prevent startup or disable the tray.
            _preferenceWarning = ex.Message;
            Options = Options with { SystemWide = false };
            if (Options.KeepInTray)
            {
                try { _desktop.Apply(Options, () => { }); }
                catch (Exception trayError) when (trayError is InvalidOperationException or IOException or ExternalException
                    or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Options = Options with { KeepInTray = false };
                    _preferenceWarning = "Фоновый режим недоступен. " + trayError.Message;
                }
            }
            ShowWarning(_preferenceWarning, "Проверьте настройки Afterstate.");
        }
    }

    internal void ApplyPreferences(Preferences next)
    {
        if (!next.Shortcut.Valid) throw new InvalidDataException("Проверьте сочетание клавиш.");
        void Save() => _preferences?.Save(next);
        if (_desktop != null) _desktop.Apply(next, Save);
        else if (next.SystemWide || next.KeepInTray)
            throw new InvalidOperationException("Сначала откройте окно приложения.");
        else Save();
        if (!next.ClosePrevious) Workspace?.Forget();
        Options = next;
        UpdateShortcutHint();
        if (_preferenceWarning != null)
        {
            _preferenceWarning = null;
            Reload();
        }
    }

    private void PreferencesClick(object sender, RoutedEventArgs e) => ShowPage(new PreferencesPanel(this));

    internal void ShowFromTray()
    {
        if (_closed || Editor is { Capturing: true }) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = _visibleState;
        Activate();
    }

    internal void RequestQuickSave()
    {
        if (_closed || Editor is { Capturing: true }) return;
        ShowFromTray();
        if (_running != null || Overlay.Visibility == Visibility.Visible || DetailSlot.Content != null) return;
        if (Quick is { } quick) _ = quick.ScanAsync();
        else if (EditorSlot.Content is HistoryPanel history) _ = QuickSaveAsync(history.Current);
        else if (EditorSlot.Content == null) _ = QuickSaveAsync();
        else if (EditorSlot.Content is not PreferencesPanel)
            Dialog("Закончите редактирование", "Сохраните изменения или вернитесь к библиотеке, затем откройте быстрое сохранение.");
    }

    internal bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        if (Options.Shortcut != new QuickShortcut(modifiers, key)) return false;
        RequestQuickSave();
        return true;
    }

    private bool HasUnsavedChanges => DetailSlot.Content is IDraftPage { Changed: true } ||
        Editor is { Changed: true } || Settings is { Changed: true } ||
        Quick is { Changed: true } || EditorSlot.Content is PreferencesPanel { Changed: true };

    internal void ExitApplication()
    {
        if (_closed || Editor is { Capturing: true }) return;
        // WPF disallows Show during OnClosing. Reveal the draft before starting the close.
        if (HasUnsavedChanges) ShowFromTray();
        _exiting = true;
        try { Close(); }
        finally { _exiting = false; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (DetailSlot.Content is IDisposable disposable) disposable.Dispose();
        _desktop?.Dispose();
        base.OnClosed(e);
    }
}
