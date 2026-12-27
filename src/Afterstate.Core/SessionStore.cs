using System.Text.Json;
using System.Text.Json.Serialization;

namespace Afterstate.Core;

public sealed record Library(IReadOnlyList<Session> Sessions, IReadOnlyList<string> Skipped);

// The Windows client owns the only writer. A failed save must leave the old JSON
// pointing to its original image, even when replacing a screenshot.
public sealed class SessionStore(string directory)
{
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<ItemKind>(allowIntegerValues: false) }
    };

    private string FileName(Guid id) => Path.Combine(directory, $"{id:N}.json");
    public string? PreviewPath(Session session) => session.Preview is { } preview
        ? Path.Combine(directory, $"{session.Id:N}-{preview:N}.jpg") : null;

    public Library Load()
    {
        Directory.CreateDirectory(directory);
        var sessions = new List<Session>();
        var skipped = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try { sessions.Add(Read(file)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                skipped.Add(Path.GetFileName(file));
            }
        }
        return new Library(sessions.OrderByDescending(s => s.Activity).ToList(), skipped);
    }

    private static Session Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var session = JsonSerializer.Deserialize<Session>(stream, Format);
            if (session is null || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)
                || id != session.Id)
                throw new InvalidDataException("Идентификатор сессии повреждён.");
            session.Validate();
            return session;
        }
        catch (JsonException ex) { throw new InvalidDataException("Не удалось прочитать сессию.", ex); }
    }

    public Session Save(Session session, byte[]? newPreview = null)
    {
        session.Validate();
        Directory.CreateDirectory(directory);
        var path = FileName(session.Id);
        var previous = File.Exists(path) ? Read(path) : null;
        if (newPreview != null) session = session with { Preview = Guid.NewGuid() };
        var image = PreviewPath(session);
        var temp = path + ".tmp";
        try
        {
            if (newPreview != null) File.WriteAllBytes(image!, newPreview);
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, session, Format);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryRemove(temp);
            if (newPreview != null) TryRemove(image!);
            throw;
        }

        if (previous != null && previous.Preview != session.Preview && PreviewPath(previous) is { } old)
            TryRemove(old);
        return session;
    }

    public void Delete(Session session)
    {
        if (PreviewPath(session) is { } image) File.Delete(image);
        File.Delete(FileName(session.Id));
    }

    private static void TryRemove(string path)
    {
        // Housekeeping should not mask the original write error or undo a completed save.
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
