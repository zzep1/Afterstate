using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Afterstate.Core;
using Microsoft.Win32;

namespace Afterstate;

internal sealed record Entry(SessionItem Item, Geometry Symbol);

public partial class SessionEditor : UserControl
{
    private readonly MainWindow _owner;
    private readonly SessionStore _store;
    private readonly Session _original;
    private readonly List<SessionItem> _items;
    internal bool Capturing { get; private set; }
    private byte[]? _capture;
    private Guid? _preview;
    private SessionItem[]? _candidates;
    private SessionItem? _replacing;
    private Action<SessionItem?>? _repair;
    private bool _showingSteam;
    private int _loadId;

    internal Func<SessionItem[]> RunningPrograms { get; set; } = Desktop.Applications;
    internal Func<SessionItem[]> InstalledPrograms { get; set; }
    internal Func<SessionItem[]> SteamPrograms { get; set; } = SteamGames.Installed;

    internal SessionEditor(MainWindow owner, SessionStore store, Session? source)
    {
        _owner = owner;
        InstalledPrograms = owner.InstalledPrograms;
        _store = store;
        _original = source ?? new Session();
        _items = [.. _original.Items];
        _preview = _original.Preview;
        InitializeComponent();
        TitleField.Text = _original.Title;
        Category.Text = _original.Category;
        Note.Text = _original.Note;
        if (source == null) DeleteButton.Visibility = Visibility.Collapsed;
        else Heading.Text = "Изменить сессию";
        AllowDrop = true;
        PreviewDragOver += OnDrag;
        PreviewDrop += OnDrop;
        Refresh();
        DisplayImage(Desktop.Preview(store.PreviewPath(_original)));
    }

    internal bool Changed => TitleField.Text != _original.Title || Category.Text != _original.Category ||
        Note.Text != _original.Note || !_original.Items.SequenceEqual(_items) || _capture != null ||
        _preview != _original.Preview || Address.Text.Length > 0;

    internal void FocusTitle() => Dispatcher.InvokeAsync(() => TitleField.Focus());

    private void Fail(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }

    private void Refresh()
    {
        Error.Visibility = Visibility.Collapsed;
        Empty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ItemCount.Text = _items.Count.ToString();
        LayoutButton.Visibility = _items.Any(item => item.CanPosition) ? Visibility.Visible : Visibility.Collapsed;
        Entries.ItemsSource = _items.Select(item => new Entry(item, (Geometry)FindResource(item.IconKind.ToString()))).ToArray();
    }

    private void TabsClick(object sender, RoutedEventArgs e) =>
        _owner.ShowTabs(_items.ToArray(), items =>
        {
            _items.AddRange(items);
            Refresh();
        });

    private void LayoutClick(object sender, RoutedEventArgs e) =>
        _owner.ShowLayouts(_items.ToArray(), items =>
        {
            _items.Clear();
            _items.AddRange(items);
            Refresh();
        });

    internal void Add(SessionItem item)
    {
        if (!item.IsValid()) { Fail("Проверьте путь или адрес сайта."); return; }
        if (_items.Any(item.Matches)) { Fail("Этот элемент уже добавлен."); return; }
        _items.Add(item);
        Refresh();
    }

    private void PinClick(object sender, RoutedEventArgs e) => Pin(((Entry)((Button)sender).DataContext).Item);

    internal void Pin(SessionItem item)
    {
        int index = _items.IndexOf(item);
        if (index < 0 || !item.FromQuickSave) return;
        _items[index] = item with { FromQuickSave = false };
        Refresh();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        _items.Remove(((Entry)((Button)sender).DataContext).Item);
        Refresh();
    }

    internal void AddPaths(IEnumerable<string> paths, bool programsOnly = false)
    {
        SessionItem[] items;
        try
        {
            items = paths.Select(SessionItem.FromPath).ToArray();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            Fail($"Не удалось добавить файлы. {ex.Message}");
            return;
        }
        if (_replacing != null)
        {
            if (items.Length == 1) PickProgram(items[0]);
            else Fail("Выберите одну программу или ярлык для замены.");
            return;
        }
        if (programsOnly && items.Any(item => !item.IsProgram))
        {
            Fail("Выберите программу .exe, ярлык .lnk или ярлык Steam .url.");
            return;
        }
        EndPicker();
        foreach (var item in items) Add(item);
    }

    private void OnDrag(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        AddPaths(paths);
        e.Handled = true;
    }

    private void FilesClick(object sender, RoutedEventArgs e) => PickFiles(false);
    private void ManualClick(object sender, RoutedEventArgs e) => PickFiles(true);

    private void PickFiles(bool programsOnly)
    {
        const string programs = "Программы и ярлыки|*.exe;*.lnk;*.url";
        var dialog = new OpenFileDialog
        {
            Multiselect = _replacing == null,
            DereferenceLinks = false,
            Title = programsOnly ? "Выбрать программы и ярлыки" : "Добавить файлы",
            Filter = programsOnly ? programs : $"Все файлы|*.*|{programs}"
        };
        if (dialog.ShowDialog(_owner) == true) AddPaths(dialog.FileNames, programsOnly);
    }

    internal void PickFolders()
    {
        var dialog = new OpenFolderDialog { Title = "Добавить папки", Multiselect = true };
        if (dialog.ShowDialog(_owner) == true) AddPaths(dialog.FolderNames);
    }

    private void FolderClick(object sender, RoutedEventArgs e) => PickFolders();
    private void ProgramsClick(object sender, RoutedEventArgs e) => ShowPrograms();

    internal async void ShowPrograms() => await OpenProgramsAsync(false);

    private async void ReplaceClick(object sender, RoutedEventArgs e) =>
        await OpenProgramsAsync(true, ((Entry)((Button)sender).DataContext).Item);

    internal Task RepairProgramAsync(SessionItem failed, Action<SessionItem?> finish)
    {
        _repair = finish;
        DeleteButton.Visibility = SaveButton.Visibility = Metadata.Visibility = Visibility.Collapsed;
        Heading.Text = "Исправить запуск";
        Grid.SetColumn(Picker, 0);
        Grid.SetColumnSpan(Picker, 3);
        return OpenProgramsAsync(true, failed);
    }

    internal Task OpenProgramsAsync(bool installed, SessionItem? replace = null) =>
        replace?.Kind == ItemKind.SteamGame ? OpenSteamAsync(replace)
            : ShowPickerAsync(installed ? InstalledButton : RunningButton, replace);

    internal Task OpenSteamAsync(SessionItem? replace = null) => ShowPickerAsync(SteamButton, replace);

    private Task ShowPickerAsync(Button source, SessionItem? replace)
    {
        _replacing = replace;
        Composition.Visibility = Visibility.Collapsed;
        Picker.Visibility = Visibility.Visible;
        PickerTitle.Text = replace == null ? "Добавить программы" : $"Заменить «{replace.Name}»";
        PickerAction.Content = replace == null ? "Готово" : "Отмена";
        SaveButton.IsEnabled = replace == null;
        ProgramQuery.Clear();
        EditorScroll.ScrollToTop();
        Dispatcher.InvokeAsync(() => ProgramQuery.Focus());
        return LoadProgramsAsync(source);
    }

    private async void SourceClick(object sender, RoutedEventArgs e) => await LoadProgramsAsync((Button)sender);

    private async Task LoadProgramsAsync(Button source)
    {
        // Ignore an older request if the user switches tabs or closes the picker.
        int request = ++_loadId;
        _candidates = null;
        Programs.ItemsSource = null;
        Error.Visibility = Visibility.Collapsed;
        _showingSteam = source == SteamButton;
        ProgramQuery.Tag = _showingSteam ? "Поиск по названию или ID игры" : "Поиск по названию или пути";
        foreach (var button in new[] { RunningButton, InstalledButton, SteamButton })
        {
            bool selected = button == source;
            button.Background = selected ? (Brush)FindResource("Surface") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(selected ? "Nord" : "Quiet");
        }

        var (load, status) = _showingSteam ? (SteamPrograms, "Ищем установленные игры Steam…")
            : source == InstalledButton ? (InstalledPrograms, "Загружаем меню «Пуск»…")
            : (RunningPrograms, "Ищем открытые окна…");
        ProgramsStatus.Text = status;
        try
        {
            var apps = await Task.Run(load);
            if (request != _loadId) return;
            _candidates = apps.Where(app => app.IsProgram && app.IsValid())
                .DistinctBy(app => app.Target, StringComparer.OrdinalIgnoreCase)
                .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            FilterPrograms();
        }
        catch (Exception ex) when (ex is ExternalException or IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            if (request == _loadId)
                ProgramsStatus.Text = $"Список недоступен. Попробуйте выбрать программу вручную. {ex.Message}";
        }
    }

    private void ProgramQueryChanged(object sender, TextChangedEventArgs e) => FilterPrograms();

    private void FilterPrograms()
    {
        if (_candidates == null) return;
        var query = ProgramQuery.Text.Trim();
        var available = _candidates.Where(app => !_items.Any(app.Matches) &&
            (app.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             app.Target.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Programs.ItemsSource = new ObservableCollection<SessionItem>(available);
        ProgramsStatus.Text = available.Length switch
        {
            > 0 => $"Доступно {(_showingSteam ? "игр" : "программ")} — {available.Length}   ·   Элементов в сессии — {_items.Count}",
            _ when _showingSteam && _candidates.Length == 0 => "Установленные игры Steam не найдены. Выберите ярлык Steam .url вручную.",
            _ when query.Length > 0 => "Новых совпадений нет. Измените запрос.",
            _ when _showingSteam => "Все найденные игры уже в сессии.",
            _ => "Других доступных программ нет. Попробуйте выбрать вручную."
        };
        (Programs.Template.FindName("ProgramScroll", Programs) as ScrollViewer)?.ScrollToTop();
    }

    private void SelectApp(object sender, RoutedEventArgs e) => PickProgram((SessionItem)((Button)sender).DataContext);

    internal void PickProgram(SessionItem item)
    {
        if (!item.IsProgram || !item.IsValid()) { Fail("Выберите программу или ярлык."); return; }
        if (_items.Any(item.Matches)) { Fail("Этот элемент уже добавлен."); return; }
        if (_replacing == null)
        {
            _items.Add(item);
            Refresh();
            // Remove just this row so choosing several programs keeps the scroll position.
            if (Programs.ItemsSource is ObservableCollection<SessionItem> rows) rows.Remove(item);
            ProgramsStatus.Text = $"В сессии — {_items.Count}. Добавлено «{item.Name}».";
            return;
        }
        if (_repair != null)
        {
            _loadId++;
            _repair(item);
            return;
        }
        int index = _items.IndexOf(_replacing);
        if (index < 0) { Fail("Исходный элемент не найден."); return; }
        _items[index] = _replacing.ReplaceWith(item);
        EndPicker();
    }

    private void EndPicker()
    {
        _loadId++;
        if (_repair != null) { _repair(null); return; }
        _candidates = null;
        _replacing = null;
        Programs.ItemsSource = null;
        Picker.Visibility = Visibility.Collapsed;
        Composition.Visibility = Visibility.Visible;
        SaveButton.IsEnabled = true;
        Refresh();
    }

    private void PickerDone(object sender, RoutedEventArgs e) => EndPicker();

    internal void ShowLink()
    {
        EndPicker();
        LinkBar.Visibility = Visibility.Visible;
        Dispatcher.InvokeAsync(() => Address.Focus());
    }

    private void LinkClick(object sender, RoutedEventArgs e) => ShowLink();
    private void AddLinkClick(object sender, RoutedEventArgs e) => AddLink();

    private void AddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddLink();
        e.Handled = true;
    }

    private bool AddLink()
    {
        var text = Address.Text.Trim();
        if (!SessionItem.IsWebAddress(text))
        {
            Fail("Укажите полный адрес сайта, начиная с https:// или http://.");
            Address.Focus();
            return false;
        }
        int count = _items.Count;
        Add(new SessionItem(ItemKind.Link, new Uri(text).AbsoluteUri));
        if (count == _items.Count) return false;
        Address.Clear();
        Address.Focus();
        return true;
    }

    private async void CaptureClick(object sender, RoutedEventArgs e)
    {
        Capturing = true;
        var state = _owner.WindowState;
        try
        {
            _owner.Hide();
            await Task.Delay(320);
            var bytes = Desktop.CapturePrimaryScreen();
            using var stream = new MemoryStream(bytes);
            DisplayImage(Desktop.Decode(stream));
            _capture = bytes;
            if (_original.Preview != null) ArchivedCoverHint.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException)
        {
            Fail($"Не удалось сделать снимок. {ex.Message}");
        }
        finally
        {
            Capturing = false;
            _owner.Show();
            _owner.WindowState = state;
            _owner.Activate();
        }
    }

    private void DisplayImage(ImageSource? image)
    {
        PreviewArea.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        Privacy.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
        Picture.Background = image == null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        Capture.Content = image == null ? "Снимок экрана" : "Сделать новый снимок";
    }

    private void RemovePictureClick(object sender, RoutedEventArgs e)
    {
        _capture = null;
        _preview = null;
        DisplayImage(null);
        if (_original.Preview != null) ArchivedCoverHint.Visibility = Visibility.Visible;
    }

    internal void Back()
    {
        if (Picker.Visibility == Visibility.Visible) { EndPicker(); return; }
        if (LinkBar.Visibility == Visibility.Visible && Address.Text.Length == 0)
        {
            LinkBar.Visibility = Visibility.Collapsed;
            return;
        }
        if (!Changed) _owner.FinishEdit(false);
        else _owner.Dialog("Отменить изменения?", "Несохранённые изменения будут потеряны.",
            "Выйти без сохранения", () => _owner.FinishEdit(false));
    }

    private void BackClick(object sender, RoutedEventArgs e) => Back();
    private void SaveClick(object sender, RoutedEventArgs e) => Save();

    internal void Save()
    {
        if (_replacing != null) return;
        if (!string.IsNullOrWhiteSpace(Address.Text))
        {
            if (Picker.Visibility == Visibility.Visible) EndPicker();
            if (!AddLink()) return;
        }
        var draft = _original with
        {
            Title = TitleField.Text.Trim(),
            Category = Category.Text.Trim(),
            Note = Note.Text.Trim(),
            Modified = DateTimeOffset.UtcNow,
            Items = [.. _items],
            Preview = _preview
        };
        try
        {
            _store.Save(draft, _capture);
            _owner.FinishEdit(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Fail(ex.Message);
            if (draft.Title.Length == 0) TitleField.Focus();
        }
    }

    private void DeleteClick(object sender, RoutedEventArgs e) =>
        _owner.Dialog("Удалить сессию?", $"«{_original.Title}» и вся её история с превью будут удалены. Исходные файлы и программы останутся на компьютере.",
            "Удалить", () =>
            {
                try
                {
                    _store.Delete(_original);
                    _owner.FinishEdit(true);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Fail($"Не удалось удалить сессию. {ex.Message}");
                }
            });
}
