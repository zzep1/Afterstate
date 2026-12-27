using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Afterstate.Core;

namespace Afterstate;

public partial class MainWindow : Window
{
    private readonly SessionStore _store;
    private readonly Action<SessionItem> _open;
    private List<SessionCard> _sessions = [];
    private bool _list;
    private int _columns;
    private bool _busy;
    private Action? _confirm;
    private SessionEditor? Editor => EditorSlot.Content as SessionEditor;

    internal MainWindow(SessionStore store, Action<SessionItem> open)
    {
        _store = store;
        _open = open;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        SetLayout(false);
        Reload();
    }

    private void Reload()
    {
        Warning.Visibility = Visibility.Collapsed;
        try
        {
            var library = _store.Load();
            _sessions = library.Sessions.Select(s => new SessionCard(s, _store.PreviewPath(s))).ToList();
            if (library.Skipped.Count > 0)
                ShowWarning($"Не удалось прочитать записей — {library.Skipped.Count}. Оригиналы оставлены в папке сессий.",
                    string.Join("\n", library.Skipped));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowWarning("Не удалось открыть библиотеку. Проверьте доступ к папке сессий.", ex.Message);
        }
        Welcome.Visibility = _sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_sessions.Count == 0)
        {
            Banner.Background ??= new ImageBrush(new BitmapImage(new Uri(
                "pack://application:,,,/Afterstate;component/Assets/Lake0.jpg")))
                { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right };
        }
        else Banner.Background = null;
        Library.Visibility = _sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Filter();
    }

    private void WelcomeResized(object sender, SizeChangedEventArgs e) =>
        Banner.Height = Math.Clamp(e.NewSize.Height - 226, 225, 310);

    private void ShowWarning(string text, string details)
    {
        WarningText.Text = text;
        Warning.ToolTip = details;
        Warning.Visibility = Visibility.Visible;
    }

    private void Filter()
    {
        var query = Query.Text.Trim();
        var matches = _sessions.Where(card => card.Value.Contains(query)).ToList();
        var template = (DataTemplate)FindResource(_list ? "ListTemplate" : "CardTemplate");
        Cards.ItemsSource = matches.Chunk(_columns).Select(chunk => new CardRow(chunk, _columns, template)).ToList();
        Count.Text = query.Length == 0 ? $"{matches.Count}" : $"{matches.Count} из {_sessions.Count}";
        NoMatches.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        (Cards.Template.FindName("Shelf", Cards) as ScrollViewer)?.ScrollToTop();
    }

    private void SetLayout(bool list)
    {
        _list = list;
        foreach (var button in new[] { GridMode, ListMode })
        {
            bool selected = (button == ListMode) == list;
            button.Background = selected ? (Brush)FindResource("Surface") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(selected ? "Nord" : "Quiet");
        }
        UpdateColumns();
    }

    private void UpdateColumns()
    {
        int count = _list ? 1 : Math.Clamp((int)(Cards.ActualWidth / 308), 2, 4);
        if (count == _columns) return;
        _columns = count;
        Filter();
    }
    private void ChangeMode(object sender, RoutedEventArgs e) => SetLayout(sender == ListMode);
    private void ShelfSizeChanged(object sender, SizeChangedEventArgs e) => UpdateColumns();
    private void ClearClick(object sender, RoutedEventArgs e) => Query.Clear();
    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();

    internal SessionEditor StartEdit(Session? session = null)
    {
        var editor = new SessionEditor(this, _store, session);
        Home.Visibility = Visibility.Collapsed;
        EditorSlot.Content = editor;
        EditorSlot.Visibility = Visibility.Visible;
        editor.FocusTitle();
        return editor;
    }

    internal void FinishEdit(bool changed)
    {
        EditorSlot.Visibility = Visibility.Collapsed;
        EditorSlot.Content = null;
        Home.Visibility = Visibility.Visible;
        if (changed)
        {
            Query.Clear();
            Reload();
        }
    }

    private void NewClick(object sender, RoutedEventArgs e) => StartEdit();
    private void StartApps(object sender, RoutedEventArgs e) => StartEdit().ShowPrograms();
    private void StartFolder(object sender, RoutedEventArgs e) => StartEdit().PickFolders();
    private void StartLink(object sender, RoutedEventArgs e) => StartEdit().ShowLink();

    private static Session Selected(object sender) => ((SessionCard)((Button)sender).DataContext).Value;
    private void EditClick(object sender, RoutedEventArgs e) => StartEdit(Selected(sender));
    private async void ResumeClick(object sender, RoutedEventArgs e) => await Resume(Selected(sender));

    internal async Task Resume(Session session)
    {
        if (_busy) return;
        _busy = true;
        Pages.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var results = await Task.Run(() => SessionRunner.Run(session, _open, AppCatalog.Packages));
            int success = results.Count(r => r.Success);
            var errors = results.Where(r => !r.Success).Select(r => $"{r.Item.Name} — {r.Error}").ToList();
            if (success > 0)
            {
                try
                {
                    _store.Save(session with { LastOpened = DateTimeOffset.UtcNow });
                    Reload();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    errors.Add($"Не удалось обновить дату запуска. {ex.Message}");
                }
            }
            var note = string.IsNullOrEmpty(session.Note) ? "" : $"\n\n{session.Note}";
            Dialog(session.Title, $"Запущено элементов — {success} из {results.Count}.{note}",
                details: string.Join("\n", errors));
        }
        finally
        {
            _busy = false;
            Mouse.OverrideCursor = null;
            if (Overlay.Visibility != Visibility.Visible) Pages.IsEnabled = true;
        }
    }

    internal void Dialog(string title, string message, string action = "Готово", Action? confirm = null, string details = "")
    {
        _confirm = confirm;
        Pages.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        DialogTitle.Text = title;
        Message.Text = message;
        ReportDetails.Text = details;
        ReportDetails.Visibility = details.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Cancel.Visibility = confirm == null ? Visibility.Collapsed : Visibility.Visible;
        Confirm.Content = action;
        Confirm.Background = Confirm.BorderBrush = (Brush)FindResource(confirm == null ? "Nord" : "Danger");
        (confirm == null ? Confirm : Cancel).Focus();
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        _confirm = null;
        Pages.IsEnabled = true;
        Overlay.Visibility = Visibility.Collapsed;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        var callback = _confirm;
        Dismiss(sender, e);
        callback?.Invoke();
    }

    private void InfoClick(object sender, RoutedEventArgs e) =>
        Dialog("Локальная библиотека", "Записи и снимки находятся в папке\n" + App.DataPath +
            "\n\nAfterstate хранит пути и веб-адреса. Содержимое файлов, вкладки браузера и несохранённые изменения не копируются." +
            "\n\nCtrl + N    Новая сессия\nCtrl + F    Поиск\nCtrl + S    Сохранить\nEsc           Назад");

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_busy) return;
        if (Overlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { Dismiss(sender, e); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Editor != null) Editor.Back();
            else Query.Clear();
        }
        else if (Keyboard.Modifiers != ModifierKeys.Control) return;
        else if (e.Key == Key.S && Editor != null) Editor.Save();
        else if (e.Key == Key.N && Editor == null) StartEdit();
        else if (e.Key == Key.F && Editor == null && _sessions.Count > 0) { Query.Focus(); Query.SelectAll(); }
        else return;
        e.Handled = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_busy) e.Cancel = true;
        else if (Editor is { Changed: true })
        {
            e.Cancel = true;
            Dialog("Закрыть Afterstate?", "Изменения в сессии не сохранены.", "Закрыть", () =>
            {
                FinishEdit(false);
                Close();
            });
        }
        base.OnClosing(e);
    }

    private void WindowChanged(object sender, EventArgs e)
    {
        bool large = WindowState == WindowState.Maximized;
        Frame.Margin = new Thickness(large ? SystemParameters.WindowResizeBorderThickness.Left + 4 : 0);
        MaxButton.Tag = FindResource(large ? "Restore" : "Maximize");
        MaxButton.ToolTip = large ? "Восстановить" : "Развернуть";
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object sender, RoutedEventArgs e) => WindowState =
        WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}

// WPF recycles whole rows, so a long library only decodes images near the viewport.
internal sealed record CardRow(SessionCard[] Items, int Columns, DataTemplate CardTemplate);

internal sealed class SessionCard(Session session, string? preview)
{
    public Session Value => session;
    public bool HasCategory => session.Category.Length > 0;
    public string Details => string.Join("\n", session.Items.Select(item => item.Name));
    public IEnumerable<Geometry> Symbols => session.Items.Select(item => item.IconKind).Distinct()
        .Select(kind => (Geometry)Application.Current.FindResource(kind.ToString()));

    public string Summary
    {
        get
        {
            var time = session.Activity.ToLocalTime();
            string date = time.Date == DateTime.Today ? $"Сегодня в {time:HH:mm}" : $"{time:dd.MM.yyyy}";
            string note = session.Note.Split('\n')[0].Trim();
            return note.Length > 0 ? $"{date}   ·   {note}" : date;
        }
    }

    public ImageBrush Cover
    {
        get
        {
            int theme = session.Id.ToByteArray()[0] % 3 + 1;
            var bitmap = Desktop.Preview(preview) ?? new BitmapImage(new Uri(
                $"pack://application:,,,/Afterstate;component/Assets/Lake{theme}.jpg"));
            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }
    }
}
