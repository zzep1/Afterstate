using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Afterstate.Core;

namespace Afterstate;

public partial class QuickSavePanel : UserControl
{
    private readonly MainWindow _owner;
    private readonly SessionStore _store;
    private readonly Session[] _library;
    private readonly string _suggested = $"Сессия {DateTime.Now:dd.MM.yyyy HH:mm}";
    private readonly Dictionary<Guid, Draft> _drafts = [];
    private SessionItem[]? _running;
    private SessionItem[] _packages = [];
    private Draft _draft = new("");
    private bool _changing;

    internal Session? Target { get; private set; }
    internal IReadOnlyList<QuickChoice> Rows { get; private set; } = [];
    internal bool Changed => NewTitle.Text != _suggested || _drafts.Values.Any(d => d.Changed);

    private sealed class Draft(string note)
    {
        private readonly string _original = note;
        public string Note = note;
        public Dictionary<string, bool> Choices { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SessionItem> Tabs { get; } = [];
        public Dictionary<string, WindowLayout?> Layouts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Changed => Choices.Count > 0 || Note != _original || Layouts.Count > 0 || Tabs.Count > 0;
    }

    internal QuickSavePanel(MainWindow owner, SessionStore store, Session[] library, Session? target)
    {
        _owner = owner;
        _store = store;
        _library = library;
        InitializeComponent();
        NewTitle.Text = _suggested;
        NewTitle.TextChanged += (_, _) => { if (_running != null) Error.Visibility = Visibility.Collapsed; };
        Note.TextChanged += (_, _) => _draft.Note = Note.Text;
        FilterTargets();
        if (target == null) Choose(null);
        else if (library.FirstOrDefault(s => s.Id == target.Id) is { } item)
        {
            Destinations.SelectedItem = item;
            Destinations.ScrollIntoView(item);
        }
        else Choose(target);
    }

    internal async Task ScanAsync()
    {
        if (!ScanButton.IsEnabled) return;
        ScanButton.IsEnabled = false;
        Error.Visibility = Visibility.Collapsed;
        _running = null;
        Display();
        try
        {
            var scan = await Task.Run(_owner.OpenPrograms);
            _running = QuickSave.Candidates(scan.Running);
            _packages = scan.Packages;
        }
        catch (Exception ex) when (ex is IOException or ExternalException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            Fail($"Не удалось получить список окон. Обновите список. {ex.Message}");
        }
        finally
        {
            ScanButton.IsEnabled = true;
            if (_owner.EditorSlot.Content == this) Display();
        }
    }

    private async void ScanClick(object sender, RoutedEventArgs e) => await ScanAsync();

    private void FilterChanged(object sender, TextChangedEventArgs e) => FilterTargets();

    private void FilterTargets()
    {
        if (Destinations == null) return;
        var query = Filter.Text.Trim();
        var entries = query.Length == 0 ? _library : _library.Where(item => item.Contains(query)).ToArray();
        Destinations.ItemsSource = entries;
        if (Target != null && entries.Contains(Target)) Destinations.SelectedItem = Target;
        NoResults.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoResults.Text = _library.Length == 0 ? "Здесь появятся сохранённые сессии." : "Совпадений нет.";
    }

    private void NewClick(object sender, RoutedEventArgs e)
    {
        Destinations.SelectedIndex = -1;
        Choose(null);
        NewTitle.Focus();
        NewTitle.SelectAll();
    }

    private void TargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Destinations.SelectedItem is Session session && Target != session) Choose(session);
    }

    private void Choose(Session? target)
    {
        Target = target;
        var id = target?.Id ?? Guid.Empty;
        if (!_drafts.TryGetValue(id, out var draft))
            _drafts.Add(id, draft = new(target?.Note ?? ""));
        _draft = draft;
        Note.Text = draft.Note;
        NewTarget.Background = target == null ? (Brush)FindResource("SelectedBackground") : Brushes.Transparent;
        NewTarget.Foreground = (Brush)FindResource(target == null ? "Nord" : "Ink");
        NewTarget.BorderBrush = (Brush)FindResource(target == null ? "Nord" : "Line");
        NewTitle.Visibility = target == null ? Visibility.Visible : Visibility.Collapsed;
        TargetTitle.Visibility = target == null ? Visibility.Collapsed : Visibility.Visible;
        TargetTitle.Text = target?.Title ?? "";
        TargetTitle.ToolTip = target?.Title;
        SaveButton.Content = target == null ? "Сохранить" : "Обновить сессию";
        if (_running != null) Error.Visibility = Visibility.Collapsed;
        Display();
    }

    private IEnumerable<string> LegacyTargets(SessionItem[] manual)
    {
        if (_packages.Length == 0) yield break;
        foreach (var item in manual)
        {
            if (item.Kind != ItemKind.Application || PackagePath.Family(item.Target) is not { } family) continue;
            SessionItem resolved;
            try { resolved = PackagePath.Resolve(family, _packages); }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException)
            {
                // Missing or ambiguous packages do not establish an identity.
                continue;
            }
            yield return resolved.Target;
        }
    }

    private void Display()
    {
        var items = Target?.Items ?? [];
        var manual = items.Where(row => !row.FromQuickSave).Concat(_draft.Tabs).ToArray();
        ManualSection.Visibility = manual.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ManualCount.Text = $"Останутся в сессии — {manual.Length}";
        Manual.ItemsSource = manual.Select(item => new Entry(item, (Geometry)FindResource(item.IconKind.ToString()))).ToArray();

        var rows = new List<QuickChoice>();
        if (_running != null)
        {
            var known = items.ToLookup(i => i.Target, StringComparer.OrdinalIgnoreCase);
            var legacy = LegacyTargets(manual).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var window in _running)
            {
                var old = known[window.Target].FirstOrDefault();
                if (old is { FromQuickSave: false } || (old == null && legacy.Contains(window.Target))) continue;
                rows.Add(NewRow(old ?? window, true, old == null && Target != null ? "Новая" : ""));
            }
            var open = _running.Select(app => app.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in items.Where(i => i.FromQuickSave && !open.Contains(i.Target)))
                rows.Add(NewRow(old, false, "Окно закрыто"));
        }
        Rows = rows;
        Choices.ItemsSource = rows;
        ContentScroll.ScrollToTop();
        Status.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = _running == null ? (ScanButton.IsEnabled ? "Список окон недоступен." : "Ищем открытые программы…")
            : _running.Length == 0 ? "Нет доступных окон. Откройте нужные программы и обновите список."
            : "Все открытые программы уже добавлены вручную.";
        UpdateSummary();
    }

    private QuickChoice NewRow(SessionItem item, bool open, string status) =>
        new(item, open, status, _draft.Choices.GetValueOrDefault(item.Target, open), SelectionChanged);

    private void SelectionChanged(QuickChoice row)
    {
        if (row.Selected == row.Open) _draft.Choices.Remove(row.Item.Target);
        else _draft.Choices[row.Item.Target] = row.Selected;
        if (!_changing) UpdateSummary();
    }

    private void UpdateSummary()
    {
        int selected = Rows.Count(row => row.Selected);
        int removed = Rows.Count(row => row.Item.FromQuickSave && !row.Selected);
        int added = Rows.Count(row => !row.Item.FromQuickSave && row.Selected) + _draft.Tabs.Count;
        int total = Manual.Items.Count + selected;
        ProgramCount.Text = $"Программы · {selected} из {Rows.Count}";
        SelectButton.Visibility = Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectButton.Content = selected == Rows.Count ? "Снять выбор" : "Выбрать все";
        SaveButton.IsEnabled = _running != null && total > 0;
        LayoutButton.IsEnabled = _running != null && (selected > 0 || Target?.Items.Any(i => !i.FromQuickSave && i.CanPosition) == true);
        Summary.Text = total == 0 ? "Выберите программу или добавьте вкладки."
            : Target == null ? $"Элементов в новой сессии — {total}"
            : $"Всего — {total}     Добавится — {added}     Будет убрано — {removed}";
    }

    private void SelectClick(object sender, RoutedEventArgs e)
    {
        bool select = Rows.Any(row => !row.Selected);
        _changing = true;
        foreach (var row in Rows) row.Selected = select;
        _changing = false;
        UpdateSummary();
    }

    private SessionItem[] Compose()
    {
        var items = QuickSave.Merge(Target?.Items ?? [], Rows.Where(row => row.Selected).Select(row => row.Item));
        return items.Select(item => _draft.Layouts.TryGetValue(item.Target, out var layout)
            ? item with { Layout = layout } : item).Concat(_draft.Tabs).ToArray();
    }

    private void TabsClick(object sender, RoutedEventArgs e) =>
        _owner.ShowTabs(Compose(), items =>
        {
            _draft.Tabs.AddRange(items);
            Display();
            ContentScroll.ScrollToBottom();
        });

    private void LayoutClick(object sender, RoutedEventArgs e) =>
        _owner.ShowLayouts(Compose(), items =>
        {
            foreach (var item in items.Where(i => i.CanPosition))
            {
                var original = Target?.Items.FirstOrDefault(item.Matches);
                if (original?.Layout == item.Layout) _draft.Layouts.Remove(item.Target);
                else _draft.Layouts[item.Target] = item.Layout;
            }
        });

    internal void Save()
    {
        if (!SaveButton.IsEnabled) return;
        Session source = Target ?? new Session { Title = NewTitle.Text.Trim() };
        if (string.IsNullOrWhiteSpace(source.Title)) { Fail("Введите название сессии."); NewTitle.Focus(); return; }
        var update = source with
        {
            Note = Note.Text == source.Note ? source.Note : Note.Text.Trim(),
            Items = Compose(),
            Modified = DateTimeOffset.UtcNow
        };
        var removed = Rows.Where(row => !row.Selected && row.Item.FromQuickSave).Select(row => row.Item.Name).ToArray();
        if (removed.Length == 0) Commit(update);
        else _owner.Dialog("Обновить сессию?", $"Из «{source.Title}» будут убраны программы, сохранённые автоматически.\n\n" +
            string.Join("\n", removed) + "\n\nПредыдущий состав останется в истории.", "Обновить", () => Commit(update), destructive: false);
    }

    private void Commit(Session update)
    {
        try
        {
            if (Target == null || !update.SameContent(Target)) _store.Save(update);
            _owner.FinishEdit(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Fail(ex.Message); }
    }

    internal void Back()
    {
        if (Changed) _owner.Dialog("Отменить изменения?", "Изменения быстрого сохранения будут потеряны.",
            "Выйти без сохранения", () => _owner.FinishEdit(false));
        else _owner.FinishEdit(false);
    }

    private void Fail(string message)
    {
        Error.Text = message;
        Error.ToolTip = message;
        Error.Visibility = Visibility.Visible;
    }

    private void BackClick(object sender, RoutedEventArgs e) => Back();
    private void SaveClick(object sender, RoutedEventArgs e) => Save();
}

internal sealed class QuickChoice(SessionItem item, bool open, string status, bool selected, Action<QuickChoice> changed)
    : INotifyPropertyChanged
{
    public SessionItem Item { get; } = item;
    public bool Open { get; } = open;
    public string Status { get; } = status;
    public bool Selected
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            changed(this);
        }
    } = selected;
    public event PropertyChangedEventHandler? PropertyChanged;
}
