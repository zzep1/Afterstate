using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Afterstate.Core;

namespace Afterstate;

public partial class HistoryPanel : UserControl
{
    private readonly MainWindow _owner;
    private readonly SessionStore _store;
    private readonly Guid _id;
    internal Session Current => ((HistoryRow)Versions.Items[0]).Revision.State;
    private HistoryRow Selected => (HistoryRow)Versions.SelectedItem;

    internal HistoryPanel(MainWindow owner, SessionStore store, Guid id)
    {
        _owner = owner;
        _store = store;
        _id = id;
        InitializeComponent();
        Reload();
    }

    private void Reload()
    {
        var history = _store.History(_id);
        CurrentTitle.Text = history.Current.State.Title;
        CurrentTitle.ToolTip = CurrentTitle.Text;
        var versions = new List<HistoryRow> { new(history.Current, true) };
        versions.AddRange(history.Previous.Select(entry => new HistoryRow(entry, false)));
        Versions.ItemsSource = versions;
        Versions.SelectedIndex = 0;
        Versions.ScrollIntoView(versions[0]);
        bool hasPrevious = history.Previous.Count + history.Skipped > 0;
        ClearButton.IsEnabled = hasPrevious;
        HistoryCount.Text = hasPrevious
            ? $"Предыдущих версий — {history.Previous.Count} из {SessionStore.DefaultHistoryLimit}"
            : "После изменения здесь останется и предыдущая версия.";
        Error.Visibility = Visibility.Collapsed;
        if (history.Skipped > 0) Fail($"Не удалось прочитать версий — {history.Skipped}. Остальные доступны.");
    }

    private void VersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Versions.SelectedItem is not HistoryRow row) return;
        var session = row.Revision.State;
        Heading.Text = session.Title;
        Heading.ToolTip = session.Title;
        var category = string.IsNullOrEmpty(session.Category) ? "" : $"  ·  {session.Category}";
        Description.Text = $"{row.Name}  ·  {session.Modified.ToLocalTime():dd.MM.yyyy HH:mm}{category}";
        Note.Text = session.Note;
        Note.Visibility = string.IsNullOrEmpty(session.Note) ? Visibility.Collapsed : Visibility.Visible;
        var image = Desktop.Preview(_store.RevisionPreviewPath(session));
        Cover.Background = image == null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        Cover.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        MissingCover.Visibility = session.Preview != null && image == null ? Visibility.Visible : Visibility.Collapsed;
        Composition.Text = $"Состав сессии · {session.Items.Length}";
        Rows.ItemsSource = session.Items.Select(item =>
            new HistoryItem(item, (Geometry)FindResource(item.IconKind.ToString()))).ToArray();
        Hint.Text = row.Current
            ? "История хранит состав сессии и заметки. Файлы остаются по своим путям."
            : "Запуск не меняет текущую версию. Откроются актуальные файлы с диска.";
        RestoreButton.Visibility = row.Current ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.Visibility = row.Current ? Visibility.Visible : Visibility.Collapsed;
        Details.ScrollToTop();
    }

    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (Selected.Current) return;
        int number = Selected.Revision.Number;
        string cover = MissingCover.Visibility == Visibility.Visible ? "\n\nСтарая обложка недоступна." : "";
        _owner.Dialog($"Восстановить версию {number}?",
            "Состав, заметка и настройки запуска станут текущими. Предыдущий вариант останется в истории. Документы не изменятся." + cover,
            "Восстановить", () => Change(() => _store.Restore(_id, number)), destructive: false);
    }

    private void ClearClick(object sender, RoutedEventArgs e) =>
        _owner.Dialog("Очистить историю?", "Все предыдущие версии этой сессии и их архивные обложки будут удалены. " +
            "Текущая сессия и её обложка останутся.", "Очистить", () => Change(() => _store.ClearHistory(_id)));

    private void Change(Action change)
    {
        try
        {
            change();
            _owner.Reload();
            Reload();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Fail(ex.Message);
        }
    }

    private void Fail(string message)
    {
        Error.Text = message;
        Error.ToolTip = message;
        Error.Visibility = Visibility.Visible;
    }

    internal Task RunAsync() => _owner.RunVersionAsync(Selected.Revision);

    private async void RunClick(object sender, RoutedEventArgs e) => await RunAsync();
    private async void RefreshClick(object sender, RoutedEventArgs e) => await _owner.QuickSaveAsync(Selected.Revision.State);
    private void BackClick(object sender, RoutedEventArgs e) => _owner.FinishEdit(false);
}

internal sealed record HistoryRow(SessionRevision Revision, bool Current)
{
    public string Name => $"Версия {Revision.Number}";
    public string Status => Current ? "Текущая" : "";
    public string Detail => $"{Revision.State.Modified.ToLocalTime():dd.MM.yyyy HH:mm}  ·  {Revision.State.Items.Length} эл.";
}

internal sealed record HistoryItem(SessionItem Item, Geometry Symbol)
{
    public string Path => Item.Kind == ItemKind.SteamGame ? $"Steam · ID {Item.Target}" : Item.Target;
    public string Options => string.Join("  ·  ", new[]
    {
        Item.DelaySeconds > 0 ? $"{Item.DelaySeconds} с" : null,
        Item.FocusIfOpen ? "Переключиться" : null,
        Item.Layout?.SizeText(),
        Item.Browser != TabBrowser.Default ? Item.Browser.ToString() : null
    }.Where(part => part != null));
}
