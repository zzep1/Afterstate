using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Afterstate.Core;

namespace Afterstate;

public partial class LayoutPanel : UserControl, IDraftPage
{
    private readonly MainWindow _owner;
    private readonly WindowSessions _workspace;
    private readonly SessionItem[] _items;
    private readonly Action<SessionItem[]> _apply;
    private readonly LayoutChoice[] _rows;
    private readonly WorkArea[] _areas;
    private WorkArea _area;
    private bool _updating, _invalid, _reading;
    private Point _origin;
    private WindowLayout? _drag;
    private LayoutChoice Row => (LayoutChoice)Programs.SelectedItem;
    private double Scale => Monitor.Width / _area.Width;
    public bool Changed => _invalid || _rows.Any(row => row.Item.Layout != row.Layout);

    internal LayoutPanel(MainWindow owner, WindowSessions workspace, SessionItem[] items, Action<SessionItem[]> apply)
    {
        _owner = owner;
        _workspace = workspace;
        _items = items;
        _apply = apply;
        _areas = workspace.Desktop.Screens();
        _area = _areas.FirstOrDefault() ?? throw new InvalidOperationException("Нет доступных экранов.");
        _rows = items.Select((item, index) => new LayoutChoice(item, index)).Where(row => row.Item.CanPosition).ToArray();
        InitializeComponent();
        Programs.ItemsSource = _rows;
        Programs.SelectedIndex = 0;
    }

    private WindowLayout Center() => new(_area, _area.Width / 8, _area.Height / 8,
        Math.Max(1, _area.Width * 3 / 4), Math.Max(1, _area.Height * 3 / 4));

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Programs.SelectedIndex < 0) return;
        Notice.Visibility = Visibility.Collapsed;
        RightPane.ScrollToTop();
        ShowSelection();
    }

    private void PaneSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Diagram.MaxHeight = Math.Clamp(e.NewSize.Height - 245, 136, 250);
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        Caption.FontSize = Math.Clamp(13 * Monitor.Height / Diagram.MaxHeight, 16, 32);
        foreach (Border ghost in Others.Children)
            if (ghost.Child is TextBlock label) label.FontSize = Caption.FontSize;
    }

    private void ShowSelection()
    {
        Title.Text = Row.Item.Name;
        Title.ToolTip = Row.Item.Target;
        _area = _areas.FirstOrDefault(a => a.Device == Row.Layout?.Area.Device) ?? _areas[0];
        ShowScreens();
        Update(Row.Layout?.On(_area), edited: false);
    }

    private void ShowScreens()
    {
        Screens.Children.Clear();
        for (int i = 0; i < _areas.Length; i++)
        {
            var area = _areas[i];
            var button = new Button
            {
                Content = $"Экран {i + 1}  ·  {area.Width} × {area.Height}",
                Margin = new Thickness(0, 0, 7, 5), FontSize = 13, MinHeight = 32,
                Padding = new Thickness(10, 0, 10, 0), ToolTip = i == 0 ? "Основной экран" : area.Device
            };
            if (area == _area)
            {
                button.Background = Brush("SelectedBackground");
                button.Foreground = button.BorderBrush = Brush("Nord");
            }
            button.Click += (_, _) =>
            {
                if (area == _area) return;
                _area = area;
                ShowScreens();
                Update(Row.Layout?.On(area) ?? Center());
            };
            Screens.Children.Add(button);
        }
    }

    private void PresetClick(object sender, RoutedEventArgs e)
    {
        int split = _area.Width / 2;
        if (sender == LeftButton) Update(new(_area, 0, 0, split, _area.Height));
        else if (sender == RightButton) Update(new(_area, split, 0, _area.Width - split, _area.Height));
        else if (sender == MaxButton) Update((Row.Layout?.On(_area) ?? Center()) with { Maximized = true });
        else Update(Center());
    }

    private void ResetClick(object sender, RoutedEventArgs e) => Update(null);

    private void Typed(object sender, TextChangedEventArgs e)
    {
        if (_updating || Programs.SelectedIndex < 0) return;
        static int Value(TextBox field) =>
            int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1;
        var next = new WindowLayout(_area, Value(XField), Value(YField), Value(WidthField), Value(HeightField));
        if (!next.IsValid())
        {
            _invalid = true;
            ReadButton.IsEnabled = DoneButton.IsEnabled = Programs.IsEnabled = false;
            ResetButton.IsEnabled = true;
            ShowNotice($"Задайте положительные размеры и отступы от нуля. Окно должно помещаться в {_area.Width} × {_area.Height}.", true);
            return;
        }
        Update(next, fill: false);
    }

    private void Update(WindowLayout? layout, bool edited = true, bool fill = true)
    {
        if (edited)
        {
            Row.Layout = layout;
            Notice.Visibility = Visibility.Collapsed;
        }
        _invalid = false;
        Programs.IsEnabled = DoneButton.IsEnabled = ReadButton.IsEnabled = true;
        ResetButton.IsEnabled = layout != null;
        Monitor.Height = _area.Height * Scale;
        var shown = layout ?? Center();
        if (fill)
        {
            _updating = true;
            WidthField.Text = shown.Width.ToString(CultureInfo.InvariantCulture);
            HeightField.Text = shown.Height.ToString(CultureInfo.InvariantCulture);
            XField.Text = shown.X.ToString(CultureInfo.InvariantCulture);
            YField.Text = shown.Y.ToString(CultureInfo.InvariantCulture);
            _updating = false;
        }
        Hint.Text = layout == null ? "Размер не задан. Выберите вариант выше, перетащите окно на схеме или введите размеры."
            : Row.Layout?.Area.Device != _area.Device ? "Сохранённый экран отключён. При запуске будет использован основной."
            : layout.Maximized ? "Окно откроется развёрнутым. В полях указан обычный размер окна."
            : "Перетащите окно на схеме. Потяните за правый нижний угол, чтобы изменить размер.";
        WindowBox.Opacity = layout == null ? 0.6 : 1;
        Caption.Text = layout == null ? "Задать положение" : Row.Item.Name;
        Others.Children.Clear();
        foreach (var other in _rows)
        {
            if (other == Row || other.Layout == null || other.Layout.Area.Device != _area.Device) continue;
            var ghost = new Border
            {
                Background = Brush("Panel"), BorderBrush = Brush("Quiet"),
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(5), ClipToBounds = true,
                Child = new TextBlock { Text = other.Item.Name, Foreground = Brush("Quiet"), FontSize = 18,
                    VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, Padding = new Thickness(7) }
            };
            Position(ghost, other.Layout.On(_area));
            Others.Children.Add(ghost);
        }
        Position(WindowBox, shown);
        UpdateLabels();
    }

    private void Position(Border box, WindowLayout layout)
    {
        Canvas.SetLeft(box, layout.Maximized ? 0 : layout.X * Scale);
        Canvas.SetTop(box, layout.Maximized ? 0 : layout.Y * Scale);
        box.Width = layout.Maximized ? Monitor.Width : layout.Width * Scale;
        box.Height = layout.Maximized ? Monitor.Height : layout.Height * Scale;
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        _origin = e.GetPosition(Monitor);
        _drag = Row.Layout?.On(_area) ?? Center();
        WindowBox.CaptureMouse();
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_drag == null || !WindowBox.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var offset = (e.GetPosition(Monitor) - _origin) / Scale;
        Update(WindowLayout.Fit(_area, _drag.X + (int)Math.Round(offset.X), _drag.Y + (int)Math.Round(offset.Y),
            _drag.Width, _drag.Height));
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        _drag = null;
        WindowBox.ReleaseMouseCapture();
    }

    private void Resize(object sender, DragDeltaEventArgs e)
    {
        var current = Row.Layout?.On(_area) ?? Center();
        var cursor = Mouse.GetPosition(Monitor);
        int width = Math.Clamp((int)Math.Round(cursor.X / Scale) - current.X, 1, _area.Width - current.X);
        int height = Math.Clamp((int)Math.Round(cursor.Y / Scale) - current.Y, 1, _area.Height - current.Y);
        Update(current with { Width = width, Height = height, Maximized = false });
    }

    private async void ReadClick(object sender, RoutedEventArgs e) => await CaptureAsync();

    internal async Task CaptureAsync()
    {
        if (_reading) return;
        _reading = true;
        IsEnabled = false;
        try
        {
            var result = await Task.Run(() => _workspace.Capture(_items));
            if (_owner.DetailSlot.Content != this) return;
            int count = 0;
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i].Layout is not { } found) continue;
                _rows[i].Layout = found;
                count++;
            }
            ShowSelection();
            string missing = string.Join(", ", result.Where(r => r.Error != null).Select(r => $"{r.Item.Name} ({r.Error})"));
            ShowNotice($"Запомнено окон — {count} из {_rows.Length}." + (missing.Length > 0 ? " Без изменений — " + missing : ""), count == 0);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or
            InvalidDataException or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            ShowNotice("Не удалось прочитать размеры. " + ex.Message, true);
        }
        finally { _reading = false; IsEnabled = true; }
    }

    private Brush Brush(string key) => (Brush)FindResource(key);

    private void ShowNotice(string message, bool error)
    {
        Notice.Text = message;
        Notice.ToolTip = message;
        Notice.Foreground = Brush(error ? "Danger" : "Nord");
        Notice.Visibility = Visibility.Visible;
    }

    public void Back()
    {
        if (Changed) _owner.Dialog("Отменить расположение?", "Сессия сохранит прежние размеры окон.",
            "Отменить изменения", _owner.CloseDetail);
        else _owner.CloseDetail();
    }

    public void Accept()
    {
        if (_reading || _invalid) return;
        var items = _items.ToArray();
        foreach (var row in _rows) items[row.Index] = row.Item with { Layout = row.Layout };
        _owner.CloseDetail();
        _apply(items);
    }

    private void BackClick(object sender, RoutedEventArgs e) => Back();
    private void DoneClick(object sender, RoutedEventArgs e) => Accept();
}

internal sealed class LayoutChoice(SessionItem item, int index) : INotifyPropertyChanged
{
    public SessionItem Item { get; } = item;
    public int Index { get; } = index;
    public WindowLayout? Layout
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Detail)));
        }
    } = item.Layout;
    public string Detail => Layout?.SizeText() ?? "Размер не задан";
    public event PropertyChangedEventHandler? PropertyChanged;
}
