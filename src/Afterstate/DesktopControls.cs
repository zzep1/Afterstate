using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Afterstate;

// One registered chord, one optional tray icon. No keyboard hook, polling or
// window enumeration is needed while Afterstate is idle.
internal sealed class DesktopControls : IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource _source;
    private readonly MainWindow _window;
    private int _registration;
    private QuickShortcut? _registered;
    private TrayIcon? _tray;

    public DesktopControls(MainWindow window)
    {
        _window = window;
        _source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!;
        _source.AddHook(Receive);
    }

    public bool InTray => _tray != null;

    public void Notify(string message) => _tray?.Notify(message);

    public void Apply(Preferences next, Action persist)
    {
        if (!next.Shortcut.Valid) throw new InvalidDataException("Проверьте сочетание клавиш.");
        var replacement = next.SystemWide && _registered != next.Shortcut;
        int newId = _registration == 1 ? 2 : 1;
        if (replacement && !RegisterHotKey(_source.Handle, newId,
            (uint)next.Shortcut.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(next.Shortcut.Key)))
        {
            var reason = new Win32Exception(Marshal.GetLastWin32Error());
            throw new InvalidOperationException($"Не удалось назначить {next.Shortcut}. Сочетание может быть занято. Выберите другое.", reason);
        }

        // Keep the old registration and icon alive until the new settings reach disk.
        TrayIcon? icon = null;
        try
        {
            if (next.KeepInTray && _tray == null) icon = new TrayIcon(_window);
            persist();
        }
        catch
        {
            if (replacement) UnregisterHotKey(_source.Handle, newId);
            icon?.Dispose();
            throw;
        }

        if (_registered != null && (replacement || !next.SystemWide))
        {
            UnregisterHotKey(_source.Handle, _registration);
            _registered = null;
        }
        if (replacement) { _registration = newId; _registered = next.Shortcut; }
        if (!next.KeepInTray) { _tray?.Dispose(); _tray = null; }
        else _tray ??= icon;
    }

    private nint Receive(nint hwnd, int message, nint id, nint keys, ref bool handled)
    {
        if (message == HotkeyMessage && _registered != null && id == _registration)
        {
            handled = true;
            _window.Dispatcher.InvokeAsync(_window.RequestQuickSave);
        }
        return 0;
    }

    public void Dispose()
    {
        if (!_source.IsDisposed)
        {
            if (_registered != null) UnregisterHotKey(_source.Handle, _registration);
            _source.RemoveHook(Receive);
        }
        _registered = null;
        _tray?.Dispose();
        _tray = null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    private sealed class TrayIcon : IDisposable
    {
        private readonly Forms.NotifyIcon _icon = new();
        private readonly TrayMenu _menu;
        private readonly Drawing.Icon _image;

        public TrayIcon(MainWindow owner)
        {
            _menu = new TrayMenu(owner);
            _image = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
                ?? (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
            try
            {
                _icon.Icon = _image;
                _icon.Text = "Afterstate";
                _icon.ContextMenuStrip = _menu;
                _icon.BalloonTipClicked += (_, _) => owner.ShowFromTray();
                _icon.MouseClick += (_, e) =>
                {
                    if (e.Button == Forms.MouseButtons.Left) owner.ShowFromTray();
                };
                _icon.Visible = true;
            }
            catch { Dispose(); throw; }
        }

        public void Notify(string message)
        {
            try { _icon.ShowBalloonTip(5000, "Afterstate", message, Forms.ToolTipIcon.Warning); }
            catch (ExternalException) { } // The report remains accessible even if Explorer is unavailable.
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
            _image.Dispose();
        }
    }
}
