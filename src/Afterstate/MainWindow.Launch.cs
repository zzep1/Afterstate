using System.Windows;
using System.Windows.Controls;
using Afterstate.Core;
using Microsoft.Win32;

namespace Afterstate;

public partial class MainWindow
{
    internal Func<SessionItem[]> InstalledPrograms { get; set; } = AppCatalog.Installed;
    internal WindowSessions? Workspace { get; init; }
    private CancellationTokenSource? _running;
    private LaunchReport? _report;

    private sealed class LaunchReport(Session session, int? version = null)
    {
        public Session Session = session;
        public bool ReadOnly => version != null;
        public string Title => ReadOnly ? $"Версия {version} · {Session.Title}" : Session.Title;
        public List<OpenResult> Failed = [];
        public List<SessionItem> Opened = [];
        public bool Stopped;
        public bool Interrupted;
        public WindowSessions.Batch? Windows;
        public string WindowDetails = "";
        public string Warning = "";
    }

    private void ConfigureClick(object sender, RoutedEventArgs e) => Configure(Selected(sender));

    internal LaunchPanel Configure(Session session)
    {
        var panel = new LaunchPanel(this, session);
        ShowPage(panel);
        return panel;
    }

    internal async Task ApplyLaunchAsync(Session original, SessionItem[] ordered, SessionItem[]? selected)
    {
        var session = original with { Items = ordered };
        bool changed = !ordered.SequenceEqual(original.Items);
        if (changed) session = _store.Save(session with { Modified = DateTimeOffset.UtcNow });
        FinishEdit(changed);
        if (selected != null) await LaunchAsync(new(session), selected);
    }

    internal Task RunVersionAsync(SessionRevision version) =>
        LaunchAsync(new(version.State, version.Number), version.State.Items);

    internal Task Resume(Session session) => LaunchAsync(new(session), session.Items);

    internal IEnumerable<Session> TraySessions => _sessions.Select(card => card.Value);
    internal bool Launching => _running != null;
    internal bool HasReport => _report != null;
    internal bool CanLaunchFromTray => !_closed && !_exiting && !Launching &&
        EditorSlot.Content == null && DetailSlot.Content == null &&
        (Overlay.Visibility != Visibility.Visible || HasReport);

    internal Task LaunchFromTrayAsync(Guid id)
    {
        // A menu can outlive a view refresh. Resolve by ID, never by title or search position.
        if (!CanLaunchFromTray || TraySessions.FirstOrDefault(s => s.Id == id) is not { } session)
            return Task.CompletedTask;
        return LaunchAsync(new(session), session.Items, fromTray: true);
    }

    private async void RetryClick(object sender, RoutedEventArgs e) => await RetryAsync();

    internal Task RetryAsync() => _report is { Failed.Count: > 0 } report
        ? LaunchAsync(report, report.Failed.Select(f => f.Item).ToArray())
        : Task.CompletedTask;

    private async Task LaunchAsync(LaunchReport report, SessionItem[] selected, bool fromTray = false)
    {
        if (_running != null) return;
        using var stop = new CancellationTokenSource();
        _running = stop;
        _report = null;
        report.Warning = "";
        Dialog(report.Title, "Подготовка к запуску…", "Остановить");
        int current = 0;
        var progress = new Progress<SessionItem>(item =>
        {
            if (_running != stop || stop.IsCancellationRequested) return;
            var wait = item.DelaySeconds == 0 ? "" : $"  ·  Пауза {item.DelaySeconds} с";
            Message.Text = $"{++current} из {selected.Length}  ·  {item.Name}{wait}";
        });
        bool switching = Options.ClosePrevious && !report.ReadOnly;
        if (switching || selected.Any(item => item.Layout != null))
            report.Windows ??= Workspace?.Begin(switching);
        var batch = report.Windows;
        var runner = new SessionRunner(batch == null ? _open : batch.Open)
        {
            ReadPackages = AppCatalog.Packages,
            TryReuse = item => batch?.Reuse(item) == true,
            TryFocus = Desktop.TryFocus,
            PreviouslyOpened = report.Opened
        };
        try
        {
            var results = await Task.Run(() => runner.RunAsync(selected, stop.Token, progress));
            report.Stopped = stop.IsCancellationRequested;
            report.Interrupted |= report.Stopped;
            // Keep untouched failures if a retry was interrupted during a delay.
            var pending = report.Stopped
                ? report.Failed.Where(f => !results.Any(r => ReferenceEquals(r.Item, f.Item)))
                : [];
            report.Failed = [.. results.Where(r => !r.Success), .. pending];
            int completed = results.Count(r => r.Success);
            report.Opened.AddRange(results.Where(r => r.Success).Select(r => r.Resolved));
            if (batch != null && !report.Stopped && completed > 0)
            {
                Message.Text = "Проверяем окна программ…";
                try
                {
                    report.WindowDetails = await Task.Run(() => batch.FinishAsync(report.Session, report.Opened,
                        !report.Interrupted && report.Failed.Count == 0, stop.Token));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or
                    UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or InvalidDataException)
                {
                    report.Warning = "Не удалось настроить окна. " + ex.Message;
                }
                report.Stopped = stop.IsCancellationRequested;
                report.Interrupted |= report.Stopped;
            }
            if (completed > 0 && !report.ReadOnly)
            {
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    _store.MarkOpened(report.Session.Id, now);
                    report.Session = report.Session with { LastOpened = now };
                    Reload();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    if (report.Warning.Length > 0) report.Warning += "\n";
                    report.Warning += $"Не удалось обновить дату запуска. {ex.Message}";
                }
            }
        }
        finally { _running = null; }
        if (_exitAfterLaunch) { _exitAfterLaunch = false; ExitApplication(); return; }
        bool background = !IsVisible || WindowState == WindowState.Minimized;
        bool needsAttention = report.Failed.Count > 0 || report.Warning.Length > 0 ||
            report.Windows is { PlacementFailed: true } or { SwitchWarning: true };
        if (fromTray && background && !needsAttention)
        {
            Dismiss(null, new RoutedEventArgs());
            return;
        }
        ShowReport(report);
        if (background && needsAttention)
            _desktop?.Notify(report.Windows is { SwitchWarning: true }
                ? "Не все окна удалось переключить. Нажмите, чтобы открыть отчёт."
                : "При запуске сессии возникли ошибки. Нажмите, чтобы открыть отчёт.");
    }

    internal void StopLaunch()
    {
        if (_running == null) return;
        _running.Cancel();
        Confirm.IsEnabled = false;
        Message.Text = "Останавливаем запуск. Уже открытые окна останутся на месте.";
    }

    private void ShowReport(LaunchReport report)
    {
        _report = report;
        string note = string.IsNullOrEmpty(report.Session.Note) ? "" : $"\n\n{report.Session.Note}";
        var summary = report.Stopped ? "Запуск остановлен. " : "";
        summary += $"Открыто — {report.Opened.Count}.";
        if (report.Failed.Count > 0) summary += $" Ошибок — {report.Failed.Count}.";
        if (report.WindowDetails.Length > 0) summary += "\n" + report.WindowDetails;
        Dialog(report.Title, summary + note, details: report.Warning);
        if (report.Failed.Count == 0) return;
        Failures.ItemsSource = report.ReadOnly
            ? report.Failed.Select(f => f with { CanRepair = false }).ToArray() : report.Failed;
        Failures.Visibility = Retry.Visibility = Visibility.Visible;
    }

    private async void RepairClick(object sender, RoutedEventArgs e)
    {
        if (_report == null || _report.ReadOnly) return;
        var failed = (OpenResult)((Button)sender).DataContext;
        if (failed.Item.IsProgram)
        {
            await PickReplacementAsync(failed);
            return;
        }
        if (failed.Item.Kind == ItemKind.Folder)
        {
            var folder = new OpenFolderDialog { Title = "Укажите новое расположение папки" };
            if (folder.ShowDialog(this) == true) Repair(failed, new(ItemKind.Folder, folder.FolderName));
            return;
        }

        var file = new OpenFileDialog { Title = "Укажите новое расположение файла", DereferenceLinks = false };
        if (file.ShowDialog(this) != true) return;
        try
        {
            Repair(failed, SessionItem.FromPath(file.FileName));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ReportError(ex.Message);
        }
    }

    internal Task PickReplacementAsync(OpenResult failed)
    {
        var report = _report!;
        Dismiss(null, new RoutedEventArgs());
        var editor = StartEdit(report.Session);
        return editor.RepairProgramAsync(failed.Item, replacement =>
        {
            FinishEdit(false);
            ShowReport(report);
            if (replacement != null) Repair(failed, replacement);
        });
    }

    internal void Repair(OpenResult failed, SessionItem replacement)
    {
        if (_report is not { ReadOnly: false } report || !report.Failed.Contains(failed)) return;
        var items = report.Session.Items.ToArray();
        int index = Array.FindIndex(items, row => ReferenceEquals(row, failed.Item));
        if (index < 0) return;
        var family = replacement.Kind == ItemKind.Application ? PackagePath.Family(replacement.Target) : null;
        if (items.Any(replacement.Matches) || report.Opened.Any(item => replacement.Matches(item) ||
            (family != null && item.Kind == ItemKind.PackagedApp &&
             item.Target.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase))))
        {
            ReportError("Этот элемент уже есть в сессии. Выберите другой.");
            return;
        }
        items[index] = failed.Item.ReplaceWith(replacement);
        try
        {
            report.Session = _store.Save(report.Session with { Items = items, Modified = DateTimeOffset.UtcNow });
            report.Failed[report.Failed.IndexOf(failed)] = new(items[index], "Замена сохранена. Повторите запуск.");
            report.Warning = "";
            Reload();
            ShowReport(report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReportError($"Не удалось сохранить замену. {ex.Message}");
        }
    }

    private void ReportError(string message)
    {
        ReportDetails.Text = message;
        ReportDetails.Visibility = Visibility.Visible;
    }
}
