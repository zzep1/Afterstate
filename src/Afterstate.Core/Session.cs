using System.Text.Json.Serialization;

namespace Afterstate.Core;

public enum ItemKind { Application, File, Folder, Link }

public sealed record SessionItem(ItemKind Kind, string Target)
{
    [JsonIgnore]
    public string Name => Kind switch
    {
        ItemKind.Link => new Uri(Target).Host,
        ItemKind.Application => Path.GetFileNameWithoutExtension(Target),
        _ => Path.GetFileName(Path.TrimEndingDirectorySeparator(Target)) is { Length: > 0 } name ? name : Target
    };

    public static bool IsWebAddress(string? text) =>
        !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl) &&
        Uri.TryCreate(text, UriKind.Absolute, out var address) &&
        address.Scheme is "http" or "https" && address.Host.Length > 0 && address.UserInfo.Length == 0;

    public bool IsValid()
    {
        if (Kind == ItemKind.Link) return IsWebAddress(Target);
        if (!Enum.IsDefined(Kind) || string.IsNullOrWhiteSpace(Target) ||
            !Path.IsPathFullyQualified(Target) || Target.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return false;

        return Kind != ItemKind.Application ||
            Path.GetExtension(Target).Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public bool Matches(SessionItem other) =>
        Target.Equals(other.Target, Kind == ItemKind.Link ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}

public sealed record Session
{
    public int Version { get; init; } = 1;
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";
    public string Note { get; init; } = "";
    public SessionItem[] Items { get; init; } = [];
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Modified { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastOpened { get; init; }
    public Guid? Preview { get; init; }

    [JsonIgnore]
    public DateTimeOffset Activity => LastOpened is { } time && time > Modified ? time : Modified;

    public void Validate()
    {
        if (Version != 1 || Id == Guid.Empty || Category is null || Note is null)
            throw new InvalidDataException("Неизвестный формат сессии.");
        if (string.IsNullOrWhiteSpace(Title))
            throw new InvalidDataException("Введите название сессии.");
        if (Items is not { Length: > 0 })
            throw new InvalidDataException("Добавьте хотя бы один элемент.");
        if (Items.Any(item => item is null || !item.IsValid()))
            throw new InvalidDataException("Проверьте пути и адреса в списке.");
    }

    public bool Contains(string query)
    {
        bool Found(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        return Found(Title) || Found(Category) || Found(Note) || Items.Any(item => Found(item.Target));
    }
}
