using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Afterstate.Core;

namespace Afterstate;

public partial class PreferencesPanel : UserControl
{
    private readonly MainWindow _owner;
    private QuickShortcut _shortcut;
    private bool _recording;

    internal PreferencesPanel(MainWindow owner)
    {
        _owner = owner;
        InitializeComponent();
        StorageHint.Text = $"Для каждой сессии хранится до {SessionStore.DefaultHistoryLimit} предыдущих версий. " +
            $"Для их обложек выделено {SessionStore.DefaultPreviewBudget / (1024 * 1024)} МиБ на всю библиотеку. " +
            "Активные обложки хранятся отдельно. Снимки экрана создаются только по кнопке в редакторе.";
        Display(_owner.Options);
    }

    private Preferences Draft => new()
    {
        Shortcut = _shortcut,
        SystemWide = SystemWide.IsChecked == true,
        KeepInTray = KeepInTray.IsChecked == true,
        ClosePrevious = ClosePrevious.IsChecked == true
    };
    internal bool Changed => Draft != _owner.Options;

    private void Display(Preferences options)
    {
        _shortcut = options.Shortcut;
        SystemWide.IsChecked = options.SystemWide;
        KeepInTray.IsChecked = options.KeepInTray;
        ClosePrevious.IsChecked = options.ClosePrevious;
        Recording(false);
        Error.Visibility = Visibility.Collapsed;
    }

    private void Recording(bool enabled)
    {
        _recording = enabled;
        RecordButton.Content = enabled ? "Нажмите клавиши…" : _shortcut.ToString();
        RecordHint.Text = enabled
            ? "Удерживайте Ctrl и Shift или Alt, затем нажмите букву, цифру или F1–F11. Esc отменяет ввод."
            : "Нажмите на сочетание справа, чтобы изменить его. По умолчанию оно работает в библиотеке.";
        SaveButton.IsEnabled = !enabled;
    }

    private void RecordClick(object sender, RoutedEventArgs e)
    {
        Error.Visibility = Visibility.Collapsed;
        Recording(!_recording);
    }

    private void StopRecording(object sender, KeyboardFocusChangedEventArgs e) => Recording(false);

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (!_recording)
        {
            if (key == Key.Escape) Back();
            else if (key == Key.S && modifiers == ModifierKeys.Control) Save();
            else return false;
            return true;
        }

        if (key == Key.Escape) { Recording(false); Error.Visibility = Visibility.Collapsed; return true; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)
            return true;
        var candidate = new QuickShortcut(modifiers, key);
        if (!candidate.Valid)
        {
            Fail("Выберите Ctrl + Shift или Ctrl + Alt вместе с буквой, цифрой или клавишей F1–F11.");
            return true;
        }
        _shortcut = candidate;
        Recording(false);
        Error.Visibility = Visibility.Collapsed;
        return true;
    }

    private void Save()
    {
        if (_recording) return;
        try
        {
            _owner.ApplyPreferences(Draft);
            _owner.FinishEdit(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or
            InvalidDataException or ExternalException or ArgumentException or NotSupportedException)
        {
            Fail(ex.Message);
        }
    }

    private void Back()
    {
        if (Changed) _owner.Dialog("Отменить изменения?", "Новые настройки не сохранятся.",
            "Выйти без сохранения", () => _owner.FinishEdit(false));
        else _owner.FinishEdit(false);
    }

    private void Fail(string message)
    {
        Error.Text = message;
        Error.ToolTip = message;
        Error.Visibility = Visibility.Visible;
    }

    private void DefaultClick(object sender, RoutedEventArgs e) => Display(new());
    private void BackClick(object sender, RoutedEventArgs e) => Back();
    private void SaveClick(object sender, RoutedEventArgs e) => Save();
}
