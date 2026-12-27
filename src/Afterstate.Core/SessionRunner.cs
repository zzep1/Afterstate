using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Afterstate.Core;

public sealed record OpenResult(SessionItem Item, string? Error)
{
    public bool Success => Error is null;
}

public static class SessionRunner
{
    public static IReadOnlyList<OpenResult> Run(Session session, Action<SessionItem> open)
    {
        var results = new List<OpenResult>();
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
                if (item.Kind == ItemKind.Application && PackagePath.Family(item.Target) == null && !File.Exists(item.Target))
                    throw new FileNotFoundException("Программа недоступна. Замените её в редакторе сессии.");
                if (item.Kind == ItemKind.File && !File.Exists(item.Target))
                    throw new FileNotFoundException("Файл недоступен.");
                open(item);
                results.Add(new(item, null));
            }
            catch (Exception ex) when (ex is IOException or ExternalException or InvalidDataException
                or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                string message = item.IsProgram && ex is Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException
                    ? "Windows отказала в доступе. Выберите замену через «Программы» → «Установленные»."
                    : ex.Message;
                results.Add(new(item, message));
            }
        }
        return results;
    }
}
