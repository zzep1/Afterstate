using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Afterstate.Core;

namespace Afterstate;

internal interface IDraftPage
{
    bool Changed { get; }
    void Back();
    void Accept();
}

public partial class MainWindow : Window
{
    private readonly SessionStore _store;
    private readonly Action<SessionItem> _open;
    private List<SessionCard> _sessions = [];
    private bool _list;
    private int _columns;
    private LaunchPanel? Settings => EditorSlot.Content as LaunchPanel;
    private Action? _confirm;
    internal Func<(SessionItem[] Running, SessionItem[] Packages)> OpenPrograms { get; set; } = Desktop.ScanApplications;
    private QuickSavePanel? Quick => EditorSlot.Content as QuickSavePanel;
    private SessionEditor? Editor => EditorSlot.Content as SessionEditor;

    internal MainWindow(SessionStore store, Action<SessionItem> open, PreferenceStore? preferences = null)
    {
        _store = store;
        _open = open;
        _preferences = preferences;
        InitializeComponent();
        Resources["CoverHeight"] = 110d;
        ReadPreferences();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        SetLayout(false);
        Reload();
    }

    internal void Reload()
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
        if (_preferenceWarning != null) ShowWarning(_preferenceWarning, "Проверьте настройки Afterstate.");
        Welcome.Visibility = _sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_sessions.Count == 0)
        {
            Banner.Background ??= new ImageBrush(new BitmapImage(new Uri(
                "pack://application:,,,/Afterstate;component/Assets/Lake0.jpg")))
                { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right };
        }
        else Banner.Background = null;
        Library.Visibility = _sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCategories();
        Filter();
    }

    private sealed record CategoryChoice(string? Value)
    {
        public string Label => Value switch { null => "Все категории", "" => "Без категории", _ => Value };
    }

    private string? SelectedCategory => (CategoryBox.SelectedItem as CategoryChoice)?.Value;

    private void UpdateCategories()
    {
        var previous = SelectedCategory;
        var categories = _sessions.Select(card => card.Value.Category.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name.Length == 0)
            .ThenBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .Select(name => new CategoryChoice(name)).ToList();
        CategoryBox.Visibility = categories.Any(c => c.Value != "") ? Visibility.Visible : Visibility.Collapsed;
        categories.Insert(0, new CategoryChoice(null));
        if (CategoryBox.Items.Cast<CategoryChoice>().SequenceEqual(categories)) return;
        CategoryBox.SelectionChanged -= CategoryChanged;
        try
        {
            CategoryBox.ItemsSource = categories;
            CategoryBox.SelectedIndex = Math.Max(0, categories.FindIndex(c =>
                string.Equals(c.Value, previous, StringComparison.OrdinalIgnoreCase)));
        }
        finally { CategoryBox.SelectionChanged += CategoryChanged; }
    }

    private void FrameResized(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 740;
        double margin = e.NewSize.Width < 950 ? 22 : 40;
        Home.Margin = new Thickness(margin, 0, margin, 0);
        LibraryHeading.Margin = compact ? new Thickness(0, 14, 0, 12) : new Thickness(0, 26, 0, 18);
        double cover = compact ? 84 : 110;
        if (!Equals(Resources["CoverHeight"], cover)) Resources["CoverHeight"] = cover;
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
        var category = SelectedCategory;
        var matches = _sessions.Where(card => (category == null ||
            card.Value.Category.Trim().Equals(category, StringComparison.OrdinalIgnoreCase)) && card.Value.Contains(query)).ToList();
        var template = (DataTemplate)FindResource(_list ? "ListTemplate" : "CardTemplate");
        Cards.ItemsSource = matches.Chunk(_columns).Select(chunk => new CardRow(chunk, _columns, template)).ToList();
        Count.Text = query.Length == 0 && category == null ? $"{matches.Count}" : $"{matches.Count} из {_sessions.Count}";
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
            button.Background = selected ? (Brush)FindResource("SelectedBackground") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(selected ? "Nord" : "Quiet");
        }
        UpdateColumns();
    }

    private void UpdateColumns()
    {
        int count = _list ? 1 : Math.Clamp((int)((Cards.ActualWidth - 14) / 308), 2, 5);
        if (count == _columns) return;
        _columns = count;
        Filter();
    }
    private void ChangeMode(object sender, RoutedEventArgs e) => SetLayout(sender == ListMode);
    private void ShelfSizeChanged(object sender, SizeChangedEventArgs e) => UpdateColumns();
    private void ClearClick(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        Query.Focus();
    }

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        CategoryBox.SelectedIndex = 0;
        ClearClick(sender, e);
    }
    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryBox.SelectedIndex >= 0) Filter();
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();

    private void ShowPage(UserControl page)
    {
        Home.Visibility = Visibility.Collapsed;
        EditorSlot.Content = page;
        EditorSlot.Visibility = Visibility.Visible;
    }

    internal void ShowDetail(IDraftPage page)
    {
        if (DetailSlot.Content != null) return;
        EditorSlot.Visibility = Visibility.Collapsed;
        DetailSlot.Content = page;
        DetailSlot.Visibility = Visibility.Visible;
    }

    internal void CloseDetail()
    {
        if (DetailSlot.Content is IDisposable disposable) disposable.Dispose();
        DetailSlot.Visibility = Visibility.Collapsed;
        DetailSlot.Content = null;
        if (EditorSlot.Content != null) EditorSlot.Visibility = Visibility.Visible;
    }

    internal BrowserSetup? TabSetup { get; init; }
    internal string? TabPipe { get; init; }

    internal void ShowTabs(SessionItem[] existing, Action<SessionItem[]> apply)
    {
        if (DetailSlot.Content == null)
            ShowDetail(new TabPanel(this, TabSetup ?? BrowserSetup.Local(), TabPipe ?? TabBridge.PipeName, existing, apply));
    }

    internal void ShowLayouts(SessionItem[] items, Action<SessionItem[]> apply)
    {
        if (Workspace == null || !items.Any(i => i.CanPosition)) return;
        try { ShowDetail(new LayoutPanel(this, Workspace, items, apply)); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
            System.Runtime.InteropServices.ExternalException)
        {
            Dialog("Экраны недоступны", ex.Message);
        }
    }

    private void HistoryClick(object sender, RoutedEventArgs e) => ShowHistory(Selected(sender));

    internal void ShowHistory(Session session)
    {
        try { ShowPage(new HistoryPanel(this, _store, session.Id)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Dialog("История недоступна", ex.Message);
        }
    }

    private async void QuickClick(object sender, RoutedEventArgs e) => await QuickSaveAsync();

    internal async Task QuickSaveAsync(Session? target = null)
    {
        if (_running != null || Overlay.Visibility == Visibility.Visible ||
            (EditorSlot.Content != null && EditorSlot.Content is not HistoryPanel)) return;
        var panel = new QuickSavePanel(this, _store, _sessions.Select(card => card.Value).ToArray(), target);
        ShowPage(panel);
        if (target == null)
        {
            panel.NewTitle.Focus();
            panel.NewTitle.SelectAll();
        }
        await panel.ScanAsync();
    }

    internal SessionEditor StartEdit(Session? session = null)
    {
        var editor = new SessionEditor(this, _store, session);
        ShowPage(editor);
        editor.FocusTitle();
        return editor;
    }

    internal void FinishEdit(bool changed)
    {
        CloseDetail();
        EditorSlot.Visibility = Visibility.Collapsed;
        EditorSlot.Content = null;
        Home.Visibility = Visibility.Visible;
        if (changed)
        {
            Query.Clear();
            CategoryBox.SelectedIndex = 0;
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

    internal void Dialog(string title, string message, string action = "Готово", Action? confirm = null,
        string details = "", bool destructive = true)
    {
        _confirm = confirm;
        Failures.ItemsSource = null;
        Failures.Visibility = Retry.Visibility = Visibility.Collapsed;
        DialogScroll.ScrollToTop();
        Confirm.IsEnabled = true;
        Pages.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        DialogTitle.Text = title;
        Message.Text = message;
        ReportDetails.Text = details;
        ReportDetails.Visibility = details.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Cancel.Visibility = confirm == null ? Visibility.Collapsed : Visibility.Visible;
        Confirm.Content = action;
        Confirm.Background = Confirm.BorderBrush = (Brush)FindResource(confirm == null || !destructive ? "Nord" : "Danger");
        (confirm == null ? Confirm : Cancel).Focus();
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        _confirm = null;
        _report = null;
        Failures.ItemsSource = null;
        Pages.IsEnabled = true;
        Overlay.Visibility = Visibility.Collapsed;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_running != null) { StopLaunch(); return; }
        var callback = _confirm;
        Dismiss(sender, e);
        callback?.Invoke();
    }

    private void InfoClick(object sender, RoutedEventArgs e) =>
        Dialog("Локальная библиотека", "Записи и снимки находятся в папке\n" + App.DataPath +
            "\n\nAfterstate хранит пути и веб-адреса. Выбранные вкладки сохраняются как ссылки. Содержимое файлов и несохранённые изменения не копируются." +
            "\n\nПредыдущие составы, заметки и обложки хранятся в истории. Открыть или очистить её можно по значку часов на карточке." +
            $"\n\n{Options.Shortcut}    Быстрое сохранение\nCtrl + N    Новая сессия\nCtrl + F    Поиск\nCtrl + S    Сохранить\nEsc           Назад");

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_running != null)
        {
            if (e.Key == Key.Escape) { StopLaunch(); e.Handled = true; }
            return;
        }
        if (Overlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { Dismiss(sender, e); e.Handled = true; }
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (DetailSlot.Content is IDraftPage detail)
        {
            if (key == Key.Escape) detail.Back();
            else if (key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) detail.Accept();
            else return;
            e.Handled = true;
            return;
        }
        if (EditorSlot.Content is PreferencesPanel preferences)
        {
            e.Handled = preferences.HandleKey(key, Keyboard.Modifiers);
            return;
        }
        if (HandleShortcut(key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        if (EditorSlot.Content is HistoryPanel)
        {
            if (e.Key == Key.Escape) { FinishEdit(false); e.Handled = true; }
            return;
        }
        if (Quick is { } quick)
        {
            if (e.Key == Key.Escape) quick.Back();
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) quick.Save();
            else return;
            e.Handled = true;
            return;
        }
        if (Settings is { } settings)
        {
            if (e.Key == Key.Escape) settings.Back();
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) _ = settings.SubmitAsync(false);
            else return;
            e.Handled = true;
            return;
        }
        if (CategoryBox.IsDropDownOpen) return;
        if (e.Key == Key.Escape)
        {
            if (Editor != null) Editor.Back();
            else if (Query.Text.Length > 0) Query.Clear();
            else CategoryBox.SelectedIndex = 0;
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
        if (!_exiting && _desktop is { InTray: true })
        {
            e.Cancel = true;
            Hide();
        }
        else if (_running != null)
        {
            _exitAfterLaunch = _exiting;
            StopLaunch();
            e.Cancel = true;
        }
        else if (HasUnsavedChanges)
        {
            e.Cancel = true;
            Dialog("Закрыть Afterstate?", "Несохранённые изменения будут потеряны.", "Закрыть", () =>
            {
                FinishEdit(false);
                ExitApplication();
            });
        }
        base.OnClosing(e);
    }

    private void WindowChanged(object sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) _visibleState = WindowState;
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
