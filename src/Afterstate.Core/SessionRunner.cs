using System.ComponentModel;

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
        foreach (var item in session.Items)
        {
            try
            {
                if (!item.IsValid())
                    throw new InvalidDataException("Некорректный адрес или путь.");
                if (item.Kind == ItemKind.Folder && !Directory.Exists(item.Target))
                    throw new DirectoryNotFoundException("Папка недоступна.");
                if (item.Kind is ItemKind.File or ItemKind.Application && !File.Exists(item.Target))
                    throw new FileNotFoundException("Файл недоступен.");
                open(item);
                results.Add(new(item, null));
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or InvalidDataException
                or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                results.Add(new(item, ex.Message));
            }
        }
        return results;
    }
}
