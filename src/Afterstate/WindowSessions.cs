using Afterstate.Core;

namespace Afterstate;

internal sealed record CapturedWindow(SessionItem Item, WindowLayout? Layout, string? Error);

// One lifetime per Afterstate instance. Handles are never loaded from a session file.
internal sealed class WindowSessions(IWindowDesktop desktop, int attempts = 25)
{
    // A verified process can still be loading when the first queue finishes.
    // Bind its first unique window later, but never substitute an already bound handle.
    private sealed record Owned(SessionItem Source, WindowProcess Process, WindowInfo? Handle)
    {
        public bool Matches(AppWindow window) =>
            window.Process == Process && (Handle == null || Handle == window.Handle);
    }
    private Guid? _active;
    private List<Owned> _owned = [];
    private SessionItem[] _withoutWindow = [];
    internal IWindowDesktop Desktop => desktop;

    internal void Forget()
    {
        _active = null;
        _owned.Clear();
        _withoutWindow = [];
    }

    internal CapturedWindow[] Capture(IEnumerable<SessionItem> items)
    {
        var visible = desktop.Scan();
        return items.Where(item => item.CanPosition).Select(item =>
        {
            var target = desktop.Target(item);
            var windows = Matches(visible, target);
            if (windows.Length > 1) return new CapturedWindow(item, null, "Открыто несколько окон");
            if (windows.Length == 1 && desktop.Read(windows[0]) is { } layout)
                return new CapturedWindow(item, layout, null);
            return new CapturedWindow(item, null, target == null ? "Не удалось определить программу" : "Нет доступного окна");
        }).ToArray();
    }

    private static AppWindow[] Matches(AppWindow[] windows, string? target) =>
        windows.Where(w => w.Process.Matches(target)).Take(2).ToArray();

    internal Batch Begin(bool switching) => new(this, desktop, switching, attempts);

    // Reused on retry. Only a completed, successful launch can replace the active set.
    internal sealed class Batch(WindowSessions owner, IWindowDesktop system, bool switching, int retries)
    {
        private readonly Dictionary<SessionItem, WindowProcess> _started = [];
        private readonly Dictionary<SessionItem, string?> _targets = [];
        private readonly HashSet<SessionItem> _placed = [];
        public bool PlacementFailed { get; private set; }
        public bool SwitchWarning { get; private set; }

        private string? Target(SessionItem item)
        {
            if (!_targets.TryGetValue(item, out var value)) _targets.Add(item, value = system.Target(item));
            return value;
        }

        public void Open(SessionItem item)
        {
            var process = system.Start(item);
            if (switching && item.CanPosition && process is { CanClose: true } && process.Matches(Target(item)))
                _started[item] = process;
        }

        public bool Reuse(SessionItem item)
        {
            if (!item.CanPosition || (item.Layout == null && (!switching || owner._owned.Count == 0))) return false;
            var target = Target(item);
            if (target == null) return false;
            var visible = Matches(system.Scan(), target);
            if (visible.Length > 1 && item.Layout != null)
                throw new InvalidOperationException("Открыто несколько окон программы. Оставьте одно окно и повторите запуск.");
            if (visible.Length != 1) return false;
            var current = visible[0];
            bool shared = switching && owner._owned.Any(w => w.Matches(current) &&
                (item.Kind != ItemKind.Shortcut || w.Source.Matches(item)));
            // A shortcut may select a different profile via its own arguments.
            if (!shared && (!item.CanFocus || item.Layout == null)) return false;
            if (item.FocusIfOpen && !system.Activate(current))
                throw new InvalidOperationException("Не удалось переключиться на открытое окно.");
            return true;
        }

        internal async Task<string> FinishAsync(Session session, IReadOnlyList<SessionItem> opened,
            bool complete, CancellationToken stop)
        {
            if (opened.Count == 0 || stop.IsCancellationRequested) return "";
            var programs = opened.Where(item => item.CanPosition).Distinct().ToArray();
            var pending = programs.Where(item => (item.Layout != null && !_placed.Contains(item)) ||
                (switching && Target(item) != null)).ToArray();
            // A second session can be requested while a slow app from the first is still starting.
            var late = switching ? owner._owned.Where(w => w.Handle == null).Select(w => w.Source) : [];
            var visible = await SettleAsync(pending.Union(late).ToArray(), stop).ConfigureAwait(false);
            if (stop.IsCancellationRequested) return "";
            PlacementFailed = false;
            SwitchWarning = false;
            var messages = new List<string>();
            var requests = new List<(SessionItem Item, AppWindow Window, WindowLayout Expected)>();
            WorkArea[]? screens = null;
            foreach (var item in pending.Where(i => i.Layout != null && !_placed.Contains(i)))
            {
                if (stop.IsCancellationRequested) return "";
                screens ??= system.Screens();
                var layout = item.Layout!;
                var screen = screens.FirstOrDefault(s =>
                    s.Device.Equals(layout.Area.Device, StringComparison.OrdinalIgnoreCase)) ?? screens.FirstOrDefault();
                var matches = Matches(visible, Target(item));
                if (matches.Length == 1 && screen != null && system.Place(matches[0], layout))
                {
                    requests.Add((item, matches[0], layout.On(screen)));
                    continue;
                }
                PlacementFailed = true;
                messages.Add($"«{item.Name}» — " + (matches.Length switch
                {
                    0 => "окно не найдено за время ожидания.",
                    1 => "не удалось задать расположение окна.",
                    _ => "открыто несколько окон, расположение оставлено прежним."
                }));
            }
            // SetWindowPlacement is asynchronous. Check every window in the same time budget.
            int placed = 0;
            for (int attempt = 0; attempt < Math.Min(retries, 4) && requests.Count > 0; attempt++)
            {
                try { await Task.Delay(150, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return ""; }
                if (requests.All(r => Reached(r.Window, r.Expected))) break;
            }
            if (stop.IsCancellationRequested) return "";
            foreach (var (item, window, expected) in requests)
            {
                if (Reached(window, expected))
                {
                    _placed.Add(item);
                    placed++;
                }
                else
                {
                    PlacementFailed = true;
                    messages.Add($"«{item.Name}» — окно не приняло заданные размер или положение.");
                }
            }
            if (placed > 0) messages.Insert(0, $"Окон расставлено — {placed}.");
            if (switching && !stop.IsCancellationRequested)
                await SwitchToAsync(session, programs, opened, visible, complete, messages, stop).ConfigureAwait(false);
            return string.Join("\n", messages);
        }

        private bool Reached(AppWindow window, WindowLayout expected)
        {
            var actual = system.Read(window);
            if (actual == null || actual.Area != expected.Area || actual.Maximized != expected.Maximized) return false;
            // Maximized windows can have a different normal (restore) rectangle.
            return actual.Maximized || (Math.Abs(expected.X - actual.X) <= 2 && Math.Abs(expected.Y - actual.Y) <= 2 &&
                Math.Abs(expected.Width - actual.Width) <= 2 && Math.Abs(expected.Height - actual.Height) <= 2);
        }

        private async Task<AppWindow[]> SettleAsync(SessionItem[] pending, CancellationToken stop)
        {
            var visible = system.Scan();
            if (pending.Length == 0) return visible;
            // Wait once for the entire batch. Two matching samples avoid many transient launch screens.
            int limit = pending.Any(i => i.Layout != null && Target(i) != null) ? retries * 2 : retries;
            for (int attempt = 0; attempt < limit; attempt++)
            {
                if (stop.IsCancellationRequested) break;
                try { await Task.Delay(160, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                var next = system.Scan();
                bool settled = pending.All(item =>
                {
                    var previous = Matches(visible, Target(item));
                    return previous.Length > 0 && previous.SequenceEqual(Matches(next, Target(item)));
                });
                visible = next;
                if (settled) break;
            }
            return visible;
        }

        private async Task SwitchToAsync(Session session, SessionItem[] programs, IReadOnlyList<SessionItem> opened,
            AppWindow[] visible, bool complete, List<string> messages, CancellationToken stop)
        {
            void Warn(string message)
            {
                SwitchWarning = true;
                messages.Add(message);
            }

            bool different = owner._active != session.Id;
            var missing = programs.Where(i => Matches(visible, Target(i)).Length == 0).ToArray();
            if (different && owner._owned.Count > 0)
            {
                // A background app common to both sessions may never have a visible window.
                // Still require a successful queue and at least one confirmed destination.
                bool confirmed = opened.Any(i => !i.CanPosition || !missing.Contains(i));
                foreach (var item in missing)
                {
                    if (confirmed && owner._withoutWindow.Any(i => i.Kind == item.Kind && i.Matches(item))) continue;
                    Warn($"«{item.Name}» — не удалось подтвердить открытие окна новой сессии.");
                }
                if (!complete || PlacementFailed || SwitchWarning)
                {
                    Warn("Переход не завершён. Окна предыдущей сессии оставлены на месте.");
                    return;
                }
            }
            // A late window must not prevent us from recording the other verified starts.
            if (!complete) return;

            // Older sessions can store .url files which resolve to web pages or Steam games only during launch.
            var protectedItems = session.Items.Union(opened).ToArray();
            var keep = new List<Owned>();
            var requested = new List<(SessionItem Source, AppWindow Window)>();
            foreach (var prior in owner._owned)
            {
                if (stop.IsCancellationRequested) return;
                var candidates = Matches(visible, Target(prior.Source));
                if (candidates.Length == 0)
                {
                    if (prior.Handle == null)
                    {
                        if (missing.Any(prior.Source.Matches)) keep.Add(prior);
                        else Warn($"«{prior.Source.Name}» — окно так и не появилось. Запрос на закрытие не отправлен.");
                    }
                    continue;
                }
                if (candidates.Length != 1 || !prior.Matches(candidates[0]))
                {
                    Warn($"«{prior.Source.Name}» — окно изменилось или открыто несколько окон. Автозакрытие пропущено.");
                    continue;
                }
                var window = candidates[0];
                if (!different || programs.Any(i => prior.Process.Matches(Target(i))))
                {
                    keep.Add(prior with { Handle = window.Handle });
                    continue;
                }
                // A one-time unchecked program, an associated document or a tab can still use the old window.
                if (protectedItems.Any(item => Shared(prior, item)))
                {
                    messages.Add($"Программа «{prior.Source.Name}» нужна новой сессии и останется открытой.");
                    continue;
                }
                var current = Matches(system.Scan(), Target(prior.Source));
                if (stop.IsCancellationRequested) return;
                if (current.Length == 1 && current[0] == window && system.RequestClose(window))
                    requested.Add((prior.Source, window));
                else Warn($"«{prior.Source.Name}» — не удалось отправить запрос на закрытие. Оставлено открытым.");
            }
            foreach (var source in programs)
            {
                if (keep.Any(o => o.Process.Matches(Target(source)))) continue;
                var windows = Matches(visible, Target(source));
                if (!_started.TryGetValue(source, out var process))
                {
                    Warn($"«{source.Name}» — новый процесс не подтверждён. Автозакрытие для этой программы недоступно.");
                    continue;
                }
                if (windows.Length == 0)
                {
                    keep.Add(new(source, process, null));
                    messages.Add($"«{source.Name}» ещё загружается. Проверим окно при следующем запуске сессии.");
                }
                else if (windows.Length == 1 && windows[0].Process == process)
                    keep.Add(new(source, process, windows[0].Handle));
                else Warn($"«{source.Name}» — не удалось однозначно определить окно для автозакрытия.");
            }
            owner._active = session.Id;
            owner._owned = keep;
            owner._withoutWindow = missing;
            if (requested.Count == 0) return;
            messages.Add($"Запросов на закрытие — {requested.Count}.");
            await CheckCloseAsync(requested, Warn, stop).ConfigureAwait(false);
        }

        private async Task CheckCloseAsync(List<(SessionItem Source, AppWindow Window)> requested, Action<string> warn,
            CancellationToken stop)
        {
            // WM_CLOSE is a request. Allow normal exits and report dialogs or vetoes without forcing a process to exit.
            for (int attempt = 0; attempt < Math.Min(retries, 5); attempt++)
            {
                try { await Task.Delay(150, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                var remaining = system.Scan();
                requested.RemoveAll(r => !remaining.Contains(r.Window));
                if (requested.Count == 0) return;
            }
            if (retries == 0) return;
            foreach (var (source, _) in requested)
                warn($"Окно «{source.Name}» пока открыто. Проверьте, не ожидает ли программа подтверждения выхода или сохранения.");
        }

        private bool Shared(Owned prior, SessionItem incoming)
        {
            var process = prior.Process;
            if (prior.Source.Matches(incoming) || process.Matches(Target(incoming))) return true;
            var executable = Path.GetFileName(process.Executable).ToLowerInvariant();
            return incoming.Kind switch
            {
                ItemKind.SteamGame => executable == "steam.exe",
                ItemKind.Link => executable is "chrome.exe" or "msedge.exe" or "firefox.exe" or "browser.exe"
                    or "brave.exe" or "opera.exe" or "vivaldi.exe",
                _ => false
            };
        }
    }
}
