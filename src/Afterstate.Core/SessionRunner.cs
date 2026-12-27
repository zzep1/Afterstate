using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Afterstate.Core;

public sealed record OpenResult(SessionItem Item, string? Error)
{
    public bool Success => Error is null;
}

public static class SessionRunner
{
    public static IReadOnlyList<OpenResult> Run(Session session, Action<SessionItem> open,
        Func<SessionItem[]>? readPackages = null)
    {
        var results = new List<OpenResult>();
        var packages = new Lazy<SessionItem[]>(() => readPackages?.Invoke() ?? []);
        var activated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Keep dispatch sequential, even when a session contains many applications.
        foreach (var item in session.Items)
        {
            try
            {
                if (!item.IsValid())
                    throw new InvalidDataException("Некорректный адрес или путь.");
                if (item.Kind == ItemKind.Folder && !Directory.Exists(item.Target))
                    throw new DirectoryNotFoundException("Папка недоступна.");
                if (item.Kind == ItemKind.Shortcut && !File.Exists(item.Target))
                    throw new FileNotFoundException("Ярлык недоступен. Замените его в редакторе сессии.");
                var resolved = item;
                if (item.Kind == ItemKind.Application)
                {
                    if (PackagePath.Family(item.Target) is { } family)
                        resolved = PackagePath.Resolve(family, packages.Value);
                    else if (!File.Exists(item.Target))
                        throw new FileNotFoundException("Программа недоступна. Замените её в редакторе сессии.");
                }
                if (item.Kind == ItemKind.File && !File.Exists(item.Target))
                    throw new FileNotFoundException("Файл недоступен.");
                // The old WindowsApps path and the Start entry may now be the same app.
                if (resolved.Kind == ItemKind.PackagedApp && !activated.Add(resolved.Target)) continue;
                open(resolved);
                results.Add(new(item, null));
            }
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
}
