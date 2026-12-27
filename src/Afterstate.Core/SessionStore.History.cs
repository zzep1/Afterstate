using System.Globalization;

namespace Afterstate.Core;

public sealed record SessionRevision(int Number, Session State);
public sealed record SessionHistory(SessionRevision Current, IReadOnlyList<SessionRevision> Previous, int Skipped);

public sealed partial class SessionStore
{
    public const int DefaultHistoryLimit = 10;
    public const long DefaultPreviewBudget = 50L * 1024 * 1024;
    private readonly int _historyLimit;
    private readonly long _previewBudget;
    private string Versions(Guid id) => Path.Combine(_directory, "History", id.ToString("N"));
    private string Images => Path.Combine(_directory, "History", "Previews");
    private string RevisionFile(Guid id, int number) => Path.Combine(Versions(id), $"v{number:D8}.json");

    public string? RevisionPreviewPath(Session state)
    {
        if (PreviewPath(state) is not { } path) return null;
        if (File.Exists(path)) return path;
        var archive = Path.Combine(Images, Path.GetFileName(path));
        return File.Exists(archive) ? archive : null;
    }

    private int[] RevisionNumbers(Guid id)
    {
        if (!Directory.Exists(Versions(id))) return [];
        var numbers = new List<int>();
        foreach (var file in Directory.EnumerateFiles(Versions(id), "v*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                && n > 0 && name == $"v{n:D8}") numbers.Add(n);
        }
        return numbers.OrderDescending().ToArray();
    }

    private static int Next(int[] numbers) => numbers.FirstOrDefault() is int.MaxValue
        ? throw new InvalidDataException("Проверьте номера сохранённых версий.")
        : numbers.FirstOrDefault() + 1;

    public SessionHistory History(Guid id)
    {
        var current = Read(FileName(id), id);
        int[] numbers = RevisionNumbers(id);
        var previous = new List<SessionRevision>();
        int skipped = 0;
        foreach (int number in numbers.Take(_historyLimit))
        {
            try { previous.Add(new(number, Read(RevisionFile(id, number), id))); }
            catch (Exception ex) when (Unreadable(ex)) { skipped++; }
        }
        return new(new(Next(numbers), current), previous, skipped);
    }

    public Session Restore(Guid id, int number)
    {
        if (number < 1) throw new InvalidDataException("Выберите предыдущую версию.");
        var previous = Read(RevisionFile(id, number), id);
        var current = Read(FileName(id), id);
        var restored = previous with
        {
            Created = current.Created,
            LastOpened = current.LastOpened,
            Modified = DateTimeOffset.UtcNow
        };
        if (previous.Preview == current.Preview) return Save(restored);

        // A preview can be evicted independently of the archived JSON. Restore
        // the composition in that case, never borrow another version's image.
        var path = RevisionPreviewPath(previous);
        if (path == null) return Save(restored with { Preview = null });
        var active = PreviewPath(previous)!;
        if (active == path) return Save(restored);

        // Reuse the image identity so switching between the same versions does
        // not create a new copy for every restore. Leave the archive until commit.
        File.Copy(path, active);
        try { return Save(restored); }
        catch { TryRemove(active); throw; }
    }

    private void CommitRevision(string temp, string path, Session previous, Session next)
    {
        Directory.CreateDirectory(Versions(previous.Id));
        int number = Next(RevisionNumbers(previous.Id));
        string? stagedImage = null;
        try
        {
            // Unchanged covers stay in the current folder and are shared by all
            // versions. Copy one image only when the current cover changes.
            if (previous.Preview != next.Preview && PreviewPath(previous) is { } source &&
                File.Exists(source) && new FileInfo(source).Length <= _previewBudget)
            {
                Directory.CreateDirectory(Images);
                var archive = Path.Combine(Images, Path.GetFileName(source));
                stagedImage = archive;
                File.Copy(source, archive, overwrite: true);
                File.SetLastWriteTimeUtc(archive, DateTime.UtcNow);
            }
            // The previous JSON becomes the backup of the same replacement.
            File.Replace(temp, path, RevisionFile(previous.Id, number));
        }
        catch
        {
            if (stagedImage != null) TryRemove(stagedImage);
            throw;
        }
    }

    private IEnumerable<FileInfo> ArchivedImages(Guid? id = null)
    {
        if (!Directory.Exists(Images)) yield break;
        foreach (var file in new DirectoryInfo(Images).EnumerateFiles(id == null ? "*.jpg" : $"{id:N}-*.jpg"))
        {
            var name = file.Name;
            if (name.Length == 69 && name[32] == '-' &&
                Guid.TryParseExact(name.AsSpan(0, 32), "N", out _) &&
                Guid.TryParseExact(name.AsSpan(33, 32), "N", out _))
                yield return file;
        }
    }

    private void TidyHistory(Session previous, Session current)
    {
        if (previous.Preview != current.Preview)
        {
            if (PreviewPath(previous) is { } old) TryRemove(old);
            if (PreviewPath(current) is { } active && File.Exists(active))
                TryRemove(Path.Combine(Images, Path.GetFileName(active)));
        }
        // Keep cleanup separate from the commit. A locked old file must never
        // trigger removal of the new cover or make a successful write look lost.
        try
        {
            var numbers = RevisionNumbers(current.Id);
            if (numbers.Length > _historyLimit)
            {
                foreach (int number in numbers.Skip(_historyLimit)) TryRemove(RevisionFile(current.Id, number));
                var history = History(current.Id);
                if (history.Skipped == 0)
                {
                    var used = history.Previous.Select(r => r.State.Preview).ToHashSet();
                    foreach (var image in ArchivedImages(current.Id))
                        if (!used.Contains(Guid.ParseExact(image.Name.AsSpan(33, 32), "N"))) TryRemove(image.FullName);
                }
            }

            if (previous.Preview != null && previous.Preview != current.Preview)
            {
                long remaining = _previewBudget;
                foreach (var image in ArchivedImages().OrderByDescending(file => file.LastWriteTimeUtc))
                {
                    if (image.Length <= remaining) remaining -= image.Length;
                    else TryRemove(image.FullName);
                }
            }
        }
        catch (Exception ex) when (Unreadable(ex)) { }
    }

    public void ClearHistory(Guid id)
    {
        foreach (int number in RevisionNumbers(id)) File.Delete(RevisionFile(id, number));
        foreach (var image in ArchivedImages(id)) image.Delete();
        // Leave unrecognized files in place, even if they are in a session's folder.
        if (Directory.Exists(Versions(id)) && !Directory.EnumerateFileSystemEntries(Versions(id)).Any())
            Directory.Delete(Versions(id));
    }
}
