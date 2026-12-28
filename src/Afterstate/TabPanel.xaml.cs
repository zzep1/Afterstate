using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Afterstate.Core;

namespace Afterstate;

public partial class TabPanel : UserControl, IDraftPage, IDisposable
{
    private readonly MainWindow _owner;
    private readonly BrowserSetup _setup;
    private readonly string _pipe;
    private readonly Action<SessionItem[]> _apply;
    private readonly HashSet<string> _seen;
    private readonly ObservableCollection<TabChoice> _rows = [];
    private CancellationTokenSource? _listening;
    private bool _batch;

    public bool Changed => Addresses.Text.Trim().Length > 0 || _rows.Count > 0;
    internal IReadOnlyList<TabChoice> Rows => _rows;

    internal TabPanel(MainWindow owner, BrowserSetup setup, string pipe,
        SessionItem[] existing, Action<SessionItem[]> apply)
    {
        _owner = owner;
        _setup = setup;
        _pipe = pipe;
        _apply = apply;
        _seen = existing.Where(item => item.Kind == ItemKind.Link).Select(item => new Uri(item.Target).AbsoluteUri)
            .ToHashSet(StringComparer.Ordinal);
        InitializeComponent();
        Pages.ItemsSource = _rows;
        Addresses.TextChanged += (_, _) => Refresh();
        Refresh();
        UpdateConnection();
    }

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException or
        System.Security.SecurityException or Win32Exception;

    private void UpdateConnection(bool instructions = false)
    {
        StopListening();
        bool ready = false, registered = false;
        try { registered = _setup.Registered; ready = _setup.Ready; }
        catch (Exception ex) when (Recoverable(ex)) { Inform("Не удалось проверить подключение. " + ex.Message, true); }
        ConnectButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ConnectButton.Content = registered ? "Обновить подключение" : "Подключить расширение";
        HelpButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        DisconnectButton.Visibility = registered ? Visibility.Visible : Visibility.Collapsed;
        ShowHelp(ready && instructions);
        Status.Text = ready
            ? "Оставьте эту страницу открытой. Нажмите значок Afterstate в браузере, отметьте вкладки и нажмите «Передать»."
            : registered ? "Проверьте путь к Afterstate. Подключение можно обновить после переноса программы."
            : "Расширение передаст сюда только выбранные вкладки текущего окна. Приватные окна исключены.";
        if (!ready) return;
        _listening = new();
        _ = ListenAsync(_listening.Token);
    }

    private async Task ListenAsync(CancellationToken token)
    {
        try
        {
            await TabBridge.ListenAsync(_pipe, selection => Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || _owner.DetailSlot.Content != this ||
                    _owner.Overlay.Visibility == Visibility.Visible) return 0;
                return Import(selection);
            }).Task, token);
        }
        catch (Exception ex) when (Recoverable(ex) || ex is OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                Inform("Приём вкладок недоступен. Закройте эту страницу и снова откройте «Вкладки».", true);
        }
    }

    private void ShowHelp(bool show)
    {
        Help.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HelpButton.Content = show ? "Скрыть инструкцию" : "Как установить";
        ExtensionPath.Text = show ? _setup.Folder : "";
    }

    private void HelpClick(object sender, RoutedEventArgs e) => ShowHelp(Help.Visibility != Visibility.Visible);

    private void ConnectClick(object sender, RoutedEventArgs e) =>
        _owner.Dialog("Подключить вкладки?",
            "Afterstate распакует расширение на этом компьютере и зарегистрирует связь с Chrome и Edge для вашей учётной записи Windows. Затем добавьте расширение в браузер по инструкции.\n\nСписок передаётся только по вашей команде, пока открыта эта страница.",
            "Подключить", () =>
            {
                try
                {
                    _setup.Connect();
                    Notice.Visibility = Visibility.Collapsed;
                    UpdateConnection(true);
                }
                catch (Exception ex) when (Recoverable(ex)) { Inform("Не удалось подключить. " + ex.Message, true); }
            }, destructive: false);

    private void DisconnectClick(object sender, RoutedEventArgs e) =>
        _owner.Dialog("Отключить вкладки?",
            "Связь с браузером будет отключена. Ранее сохранённые ссылки останутся. Само расширение можно удалить в настройках браузера.",
            "Отключить", () =>
            {
                try
                {
                    _setup.Disconnect();
                    UpdateConnection();
                    Inform("Связь отключена. Ссылки можно добавить вручную.");
                }
                catch (Exception ex) when (Recoverable(ex)) { Inform("Не удалось отключить. " + ex.Message, true); }
            });

    private void FolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(_setup.Folder)) throw new DirectoryNotFoundException("Проверьте подключение расширения.");
            using var folder = Process.Start(new ProcessStartInfo(_setup.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (Recoverable(ex)) { Inform(ex.Message, true); }
    }

    private void SelectPath(object sender, KeyboardFocusChangedEventArgs e) => ExtensionPath.SelectAll();

    private bool AddText()
    {
        if (string.IsNullOrWhiteSpace(Addresses.Text)) return true;
        try
        {
            var selection = BrowserTabs.FromText(Addresses.Text, out var invalid);
            int added = Import(selection);
            Addresses.Text = string.Join(Environment.NewLine, invalid);
            if (invalid.Length > 0)
            {
                Inform($"Добавлено — {added}. Пропущено — {selection.Skipped + selection.Items.Length - added}. " +
                    "Исправьте оставшиеся адреса или очистите поле.", true);
                return false;
            }
            return added > 0 || _rows.Any(row => row.Selected);
        }
        catch (InvalidDataException ex) { Inform(ex.Message, true); return false; }
    }

    internal int Import(TabSelection selection)
    {
        int added = 0;
        foreach (var item in selection.Items)
        {
            if (item.Kind != ItemKind.Link || !item.IsValid() || !_seen.Add(item.Target)) continue;
            _rows.Add(new TabChoice(item, Refresh));
            added++;
        }
        int skipped = selection.Skipped + selection.Items.Length - added;
        if (added == 0) Inform("Новых страниц нет. Проверьте адреса HTTP и HTTPS и повторы.", true);
        else if (skipped > 0) Inform($"Добавлено — {added}. Пропущено — {skipped}. Проверьте адреса и повторы.");
        else Inform($"Получено страниц — {added}. Выберите нужные для сессии.");
        Refresh();
        return added;
    }

    private void Refresh()
    {
        if (_batch) return;
        int selected = _rows.Count(row => row.Selected);
        Count.Text = _rows.Count == 0 ? "К добавлению" : $"Выбрано {selected} из {_rows.Count}";
        SelectButton.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SelectButton.Content = selected == _rows.Count ? "Снять выбор" : "Выбрать все";
        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DoneButton.IsEnabled = selected > 0 || !string.IsNullOrWhiteSpace(Addresses.Text);
        AddButton.IsEnabled = !string.IsNullOrWhiteSpace(Addresses.Text);
    }

    private void SelectClick(object sender, RoutedEventArgs e)
    {
        _batch = true;
        bool select = _rows.Any(row => !row.Selected);
        foreach (var row in _rows) row.Selected = select;
        _batch = false;
        Refresh();
    }

    private void Inform(string message, bool error = false)
    {
        Notice.Text = message;
        Notice.ToolTip = message;
        Notice.Foreground = (Brush)FindResource(error ? "Danger" : "Nord");
        Notice.Visibility = Visibility.Visible;
    }

    public void Back()
    {
        if (Changed) _owner.Dialog("Выйти из вкладок?", "Новые страницы не будут добавлены в сессию.",
            "Выйти без добавления", _owner.CloseDetail);
        else _owner.CloseDetail();
    }

    public void Accept()
    {
        if (!AddText()) return;
        var items = _rows.Where(row => row.Selected).Select(row => row.Item).ToArray();
        if (items.Length == 0) return;
        _owner.CloseDetail();
        _apply(items);
    }

    private void StopListening()
    {
        _listening?.Cancel();
        _listening?.Dispose();
        _listening = null;
    }

    public void Dispose() => StopListening();
    private void BackClick(object sender, RoutedEventArgs e) => Back();
    private void AddClick(object sender, RoutedEventArgs e) => AddText();
    private void DoneClick(object sender, RoutedEventArgs e) => Accept();
}

internal sealed class TabChoice(SessionItem item, Action refresh) : INotifyPropertyChanged
{
    public SessionItem Item { get; } = item;
    public string Browser => Item.Browser switch { TabBrowser.Chrome => "Chrome", TabBrowser.Edge => "Edge", _ => "" };
    public bool Selected
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            refresh();
        }
    } = true;
    public event PropertyChangedEventHandler? PropertyChanged;
}
