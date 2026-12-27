using System.ComponentModel;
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
    private byte[]? _capture;
    private Guid? _preview;

    internal SessionEditor(MainWindow owner, SessionStore store, Session? source)
    {
        _owner = owner;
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
        bool picking = Picker.Visibility == Visibility.Visible;
        Empty.Visibility = !picking && _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ItemCount.Text = _items.Count.ToString();
        Entries.Visibility = picking ? Visibility.Collapsed : Visibility.Visible;
        Entries.ItemsSource = _items.Select(item => new Entry(item, (Geometry)FindResource(item.Kind.ToString()))).ToArray();
    }

    internal void Add(SessionItem item)
    {
        if (!item.IsValid()) { Fail("Проверьте путь или адрес сайта."); return; }
        if (_items.Any(item.Matches)) { Fail("Этот элемент уже добавлен."); return; }
        _items.Add(item);
        Refresh();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        _items.Remove(((Entry)((Button)sender).DataContext).Item);
        Refresh();
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        EndPicker();
        foreach (var path in paths)
        {
            var kind = Directory.Exists(path) ? ItemKind.Folder :
                Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? ItemKind.Application : ItemKind.File;
            Add(new SessionItem(kind, path));
        }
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

    private void FilesClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Добавить файлы или программы",
            Filter = "Все файлы|*.*|Программы|*.exe"
        };
        if (dialog.ShowDialog(_owner) == true) AddPaths(dialog.FileNames);
    }

    internal void PickFolders()
    {
        var dialog = new OpenFolderDialog { Title = "Добавить папки", Multiselect = true };
        if (dialog.ShowDialog(_owner) == true) AddPaths(dialog.FolderNames);
    }

    private void FolderClick(object sender, RoutedEventArgs e) => PickFolders();
    private void ProgramsClick(object sender, RoutedEventArgs e) => ShowPrograms();

    internal async void ShowPrograms()
    {
        Picker.Visibility = Visibility.Visible;
        Programs.ItemsSource = null;
        ProgramsStatus.Text = "Ищем открытые окна…";
        AppsButton.IsEnabled = false;
        Refresh();
        try
        {
            var running = await Task.Run(Desktop.Applications);
            var available = running.Where(app => !_items.Any(app.Matches)).ToList();
            Programs.ItemsSource = available;
            ProgramsStatus.Text = available.Count > 0
                ? "Добавьте нужные программы и нажмите «Готово»."
                : "Других доступных окон нет. Для ручного выбора .exe нажмите «Файлы».";
        }
        catch (Win32Exception ex) { ProgramsStatus.Text = ex.Message; }
        finally { AppsButton.IsEnabled = true; }
    }

    private void SelectApp(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        Add((SessionItem)button.DataContext);
        button.IsEnabled = false;
    }

    private void EndPicker()
    {
        Picker.Visibility = Visibility.Collapsed;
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
        var state = _owner.WindowState;
        try
        {
            _owner.Hide();
            await Task.Delay(320);
            var bytes = Desktop.CapturePrimaryScreen();
            using var stream = new MemoryStream(bytes);
            DisplayImage(Desktop.Decode(stream));
            _capture = bytes;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException)
        {
            Fail($"Не удалось сделать снимок. {ex.Message}");
        }
        finally
        {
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
        if (!string.IsNullOrWhiteSpace(Address.Text) && !AddLink()) return;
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
        _owner.Dialog("Удалить сессию?", $"«{_original.Title}» и её превью будут удалены. Исходные файлы и программы останутся на компьютере.",
            "Удалить", () =>
            {
                try
                {
                    _store.Delete(_original);
                    _owner.FinishEdit(true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Fail($"Не удалось удалить сессию. {ex.Message}");
                }
            });
}
