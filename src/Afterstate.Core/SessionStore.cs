using System.Text.Json;
using System.Text.Json.Serialization;

namespace Afterstate.Core;

public sealed record Library(IReadOnlyList<Session> Sessions, IReadOnlyList<string> Skipped);

// The Windows client owns the only writer. Reading a library never migrates or
// rewrites the user's records, and doesn't load any previous revisions.
public sealed partial class SessionStore
{
    private readonly string _directory;
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter<ItemKind>(allowIntegerValues: false),
            new JsonStringEnumConverter<TabBrowser>(allowIntegerValues: false)
        }
    };

    public SessionStore(string directory, int historyLimit = DefaultHistoryLimit,
        long previewBudget = DefaultPreviewBudget)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(previewBudget);
        _directory = directory;
        _historyLimit = historyLimit;
        _previewBudget = previewBudget;
    }

    private string FileName(Guid id) => Path.Combine(_directory, $"{id:N}.json");
    public string? PreviewPath(Session session) => session.Preview is { } preview
        ? Path.Combine(_directory, $"{session.Id:N}-{preview:N}.jpg") : null;

    public Library Load()
    {
        Directory.CreateDirectory(_directory);
        var sessions = new List<Session>();
        var skipped = new List<string>();
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            try
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id))
                    throw new InvalidDataException("Неверное имя записи.");
                sessions.Add(Read(file, id));
            }
            catch (Exception ex) when (Unreadable(ex)) { skipped.Add(Path.GetFileName(file)); }
        }
        return new Library(sessions.OrderByDescending(s => s.Activity).ToList(), skipped);
    }

    private static bool Unreadable(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException;

    private static Session Read(string path, Guid expectedId)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var session = JsonSerializer.Deserialize<Session>(stream, Format);
            if (session is null || session.Id != expectedId)
                throw new InvalidDataException("Идентификатор сессии повреждён.");
            session.Validate();
            return session;
        }
        catch (JsonException ex) { throw new InvalidDataException("Не удалось прочитать сессию.", ex); }
    }

    public Session Save(Session session, byte[]? newPreview = null)
    {
        session.Validate();
        Directory.CreateDirectory(_directory);
        var path = FileName(session.Id);
        var previous = File.Exists(path) ? Read(path, session.Id) : null;
        if (newPreview != null) session = session with { Preview = Guid.NewGuid() };
        bool changed = previous != null && !previous.SameContent(session);
        try
        {
            if (newPreview != null) File.WriteAllBytes(PreviewPath(session)!, newPreview);
            Write(session, changed ? previous : null);
        }
        catch
        {
            if (newPreview != null) TryRemove(PreviewPath(session)!);
            throw;
        }

        if (changed) TidyHistory(previous!, session);
        return session;
    }

    public Session MarkOpened(Guid id, DateTimeOffset opened)
    {
        // A report may come from a subset or an older view. Update only the date.
        var current = Read(FileName(id), id) with { LastOpened = opened };
        Write(current, null);
        return current;
    }

    private void Write(Session session, Session? archive)
    {
        var path = FileName(session.Id);
        var temp = path + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, session, Format);
                stream.Flush(flushToDisk: true);
            }
            if (archive == null) File.Move(temp, path, overwrite: true);
            else CommitRevision(temp, path, archive, session);
        }
        catch
        {
            TryRemove(temp);
            throw;
        }
    }

    public void Delete(Session session)
    {
        var path = FileName(session.Id);
        var current = File.Exists(path) ? Read(path, session.Id) : session;
        File.Delete(path);
        ClearHistory(session.Id);
        if (PreviewPath(current) is { } image) File.Delete(image);
    }

    private static void TryRemove(string path)
    {
        // Housekeeping should not mask the original write error or undo a completed save.
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
