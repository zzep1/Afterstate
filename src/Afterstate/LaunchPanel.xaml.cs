using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Afterstate.Core;

namespace Afterstate;

public partial class LaunchPanel : UserControl
{
    private readonly MainWindow _owner;
    private readonly Session _original;
    private readonly ObservableCollection<LaunchRow> _rows = [];
    private bool _submitting;
    private bool _selectingAll;

    internal LaunchPanel(MainWindow owner, Session session)
    {
        _owner = owner;
        _original = session;
        InitializeComponent();
        SessionTitle.Text = session.Title;
        SessionTitle.ToolTip = session.Title;
        LayoutButton.Visibility = session.Items.Any(item => item.CanPosition) ? Visibility.Visible : Visibility.Collapsed;
        if (!session.Items.Any(item => item.CanFocus))
            Hint.Text = "Отметьте элементы для запуска. Перед каждым можно добавить паузу от 0 до 60 секунд.";
        foreach (var item in session.Items)
        {
            var row = new LaunchRow(item, (Geometry)FindResource(item.IconKind.ToString()));
            row.SetPosition(_rows.Count, session.Items.Length);
            row.PropertyChanged += RowChanged;
            _rows.Add(row);
        }
        Entries.ItemsSource = _rows;
        UpdateSelection();
    }

    internal IReadOnlyList<LaunchRow> Rows => _rows;

    // The checkboxes for this run are intentionally independent of the saved settings.
    internal bool Changed => _rows.Where((row, i) => row.Item != _original.Items[i] ||
        row.Seconds != row.Item.DelaySeconds || row.FocusIfOpen != row.Item.FocusIfOpen).Any();

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        Error.Visibility = Visibility.Collapsed;
        if (!_selectingAll && e.PropertyName == nameof(LaunchRow.Selected)) UpdateSelection();
    }

    private void UpdateSelection()
    {
        int selected = _rows.Count(row => row.Selected);
        SelectionCount.Text = $"Выбрано {selected} из {_rows.Count}";
        LaunchButton.IsEnabled = selected > 0;
    }

    internal void SelectAll(bool selected)
    {
        _selectingAll = true;
        foreach (var row in _rows) row.Selected = selected;
        _selectingAll = false;
        UpdateSelection();
    }

    internal void Move(int from, int to)
    {
        if (from == to || from < 0 || from >= _rows.Count || to < 0 || to >= _rows.Count) return;
        _rows.Move(from, to);
        for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
            _rows[i].SetPosition(i, _rows.Count);
        Reveal(_rows[to]);
    }

    private void Reveal(LaunchRow row)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (Entries.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement element)
                element.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void MoveRow(object sender, int offset)
    {
        int index = _rows.IndexOf((LaunchRow)((Button)sender).DataContext);
        Move(index, index + offset);
    }

    private void LayoutClick(object sender, RoutedEventArgs e) =>
        _owner.ShowLayouts(_rows.Select(r => r.Item).ToArray(), items =>
        {
            for (int i = 0; i < items.Length; i++) _rows[i].SetLayout(items[i].Layout);
        });

    private void UpClick(object sender, RoutedEventArgs e) => MoveRow(sender, -1);
    private void DownClick(object sender, RoutedEventArgs e) => MoveRow(sender, 1);
    private void AllClick(object sender, RoutedEventArgs e) => SelectAll(true);
    private void ClearClick(object sender, RoutedEventArgs e) => SelectAll(false);
    private void SelectDelay(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();
    private void BackClick(object sender, RoutedEventArgs e) => Back();
    private async void SaveClick(object sender, RoutedEventArgs e) => await SubmitAsync(false);
    private async void LaunchClick(object sender, RoutedEventArgs e) => await SubmitAsync(true);

    internal void Back()
    {
        if (_submitting) return;
        if (!Changed) _owner.FinishEdit(false);
        else _owner.Dialog("Отменить изменения?", "Изменения настроек запуска будут потеряны.",
            "Выйти без сохранения", () => _owner.FinishEdit(false));
    }

    internal async Task SubmitAsync(bool launch)
    {
        if (_submitting) return;
        Error.Visibility = Visibility.Collapsed;
        try
        {
            if (_rows.FirstOrDefault(row => !row.DelayValid) is { } invalid)
            {
                Reveal(invalid);
                throw new InvalidDataException($"Пауза должна быть целым числом от 0 до {SessionItem.MaxDelay} секунд. Проверьте «{invalid.Item.Name}».");
            }
            var ordered = _rows.Select(row => row.Item with
            {
                DelaySeconds = row.Seconds,
                FocusIfOpen = row.FocusIfOpen
            }).ToArray();
            (_original with { Items = ordered }).Validate();
            // Preserve row identity for retries, including when two documents use the same app.
            var selected = launch ? ordered.Where((_, i) => _rows[i].Selected).ToArray() : null;
            if (selected is { Length: 0 }) throw new InvalidDataException("Выберите хотя бы один элемент для запуска.");
            _submitting = true;
            await _owner.ApplyLaunchAsync(_original, ordered, selected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Error.Text = ex.Message;
            Error.ToolTip = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
        finally { _submitting = false; }
    }
}

internal sealed class LaunchRow(SessionItem item, Geometry symbol) : INotifyPropertyChanged
{
    public SessionItem Item { get; private set; } = item;
    public Geometry Symbol { get; } = symbol;
    public string Detail => Item.Layout != null ? $"{Item.Layout.SizeText()}  ·  {Item.Target}"
        : Item.Kind == ItemKind.SteamGame ? $"Steam · ID {Item.Target}" : Item.Target;

    internal void SetLayout(WindowLayout? layout)
    {
        if (Item.Layout == layout) return;
        Item = Item with { Layout = layout };
        Notify(nameof(Item));
        Notify(nameof(Detail));
    }
    public bool CanMoveUp { get; private set; }
    public bool CanMoveDown { get; private set; }

    public bool Selected
    {
        get;
        set { if (field != value) { field = value; Notify(); } }
    } = true;

    public bool FocusIfOpen
    {
        get;
        set { if (field != value) { field = value; Notify(); } }
    } = item.FocusIfOpen;

    public string Delay
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify();
            Notify(nameof(DelayValid));
        }
    } = item.DelaySeconds.ToString(CultureInfo.InvariantCulture);

    public int Seconds => int.TryParse(Delay, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : -1;
    public bool DelayValid => Seconds is >= 0 and <= SessionItem.MaxDelay;

    internal void SetPosition(int index, int count)
    {
        CanMoveUp = index > 0;
        CanMoveDown = index < count - 1;
        Notify(nameof(CanMoveUp));
        Notify(nameof(CanMoveDown));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
