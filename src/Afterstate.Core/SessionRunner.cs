using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Afterstate.Core;

public sealed record OpenResult(SessionItem Item, string? Error)
{
    public SessionItem Resolved { get; init; } = Item;
    public bool Success => Error is null;
    public bool CanRepair { get; init; } = Item.Kind != ItemKind.Link;
}

public sealed class SessionRunner(Action<SessionItem> open)
{
    public IReadOnlyList<SessionItem> PreviouslyOpened { get; init; } = [];
    public Func<SessionItem[]> ReadPackages { get; init; } = () => [];
    public Func<SessionItem, bool> TryReuse { get; init; } = _ => false;
    public Func<SessionItem, bool> TryFocus { get; init; } = _ => false;
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public static IReadOnlyList<OpenResult> Run(Session session, Action<SessionItem> open,
        Func<SessionItem[]>? readPackages = null) =>
        new SessionRunner(open) { ReadPackages = readPackages ?? (() => []) }
            .RunAsync(session.Items).GetAwaiter().GetResult();

    // Results refer to the original rows, including when a legacy WindowsApps path
    // resolves to a package. Stopping never undoes requests already sent to Windows.
    public async Task<IReadOnlyList<OpenResult>> RunAsync(IEnumerable<SessionItem> items,
        CancellationToken stop = default, IProgress<SessionItem>? progress = null)
    {
        var results = new List<OpenResult>();
        var packages = new Lazy<SessionItem[]>(ReadPackages);
        // A repaired path or a legacy shortcut may now identify an app that
        // succeeded in a previous attempt. Document and .lnk paths remain independent.
        var activated = PreviouslyOpened.Where(UniqueApp)
            .Select(item => item.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        static bool UniqueApp(SessionItem item) => item.Kind is ItemKind.PackagedApp or ItemKind.SteamGame;
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested) break;
            try
            {
                if (!item.IsValid())
                    throw new InvalidDataException("Проверьте адрес, путь и настройки запуска.");
                progress?.Report(item);
                if (item.DelaySeconds > 0)
                    await Delay(TimeSpan.FromSeconds(item.DelaySeconds), stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                var resolved = Resolve(item, packages);
                if (UniqueApp(resolved) && !activated.Add(resolved.Target)) continue;

                stop.ThrowIfCancellationRequested();
                if (!TryReuse(resolved) && (!item.FocusIfOpen || !TryFocus(resolved)))
                {
                    stop.ThrowIfCancellationRequested();
                    open(resolved);
                }
                results.Add(new(item, null) { Resolved = resolved });
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or ExternalException or InvalidDataException
                or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                string message = item.IsProgram && ex is (Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException)
                    ? "Windows отказала в доступе. Выберите замену через «Программы» → «Установленные»."
                    : ex.Message;
                results.Add(new(item, message));
            }
        }
        return results;
    }

    private static SessionItem Resolve(SessionItem item, Lazy<SessionItem[]> packages)
    {
        if (item.Kind == ItemKind.Folder && !Directory.Exists(item.Target))
            throw new DirectoryNotFoundException("Папка недоступна.");
        if (item.Kind == ItemKind.Shortcut && !File.Exists(item.Target))
            throw new FileNotFoundException("Ярлык недоступен.");
        if (item.Kind == ItemKind.Application)
        {
            if (PackagePath.Family(item.Target) is { } family)
                return item.ReplaceWith(PackagePath.Resolve(family, packages.Value));
            if (!File.Exists(item.Target))
                throw new FileNotFoundException("Программа недоступна.");
        }
        if (item.Kind == ItemKind.File)
        {
            if (!File.Exists(item.Target)) throw new FileNotFoundException("Файл недоступен.");
            // Before 0.3 both web and Steam shortcuts were stored as plain files.
            if (InternetShortcut.IsShortcut(item.Target)) return InternetShortcut.Read(item.Target);
        }
        return item;
    }
}
