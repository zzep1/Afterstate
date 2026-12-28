using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Afterstate.Core;

public enum ItemKind { Application, File, Folder, Link, PackagedApp, Shortcut, SteamGame }

public sealed record SessionItem(ItemKind Kind, string Target,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName = null)
{
    public const int MaxDelay = 60;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int DelaySeconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FocusIfOpen { get; init; }

    // Missing in v0.1–0.3. Old rows are always kept when refreshing open programs.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FromQuickSave { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowLayout? Layout { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TabBrowser Browser { get; init; }

    [JsonIgnore]
    public bool CanPosition => CanFocus || Kind == ItemKind.Shortcut;

    [JsonIgnore]
    public bool CanFocus => Kind is ItemKind.Application or ItemKind.PackagedApp;

    [JsonIgnore]
    public bool IsProgram => CanFocus || Kind is ItemKind.Shortcut or ItemKind.SteamGame;

    public SessionItem ReplaceWith(SessionItem replacement) => replacement with
    {
        DelaySeconds = DelaySeconds,
        FocusIfOpen = FocusIfOpen && replacement.CanFocus,
        Layout = replacement.CanPosition ? Layout : null
    };

    [JsonIgnore]
    public ItemKind IconKind => IsProgram ? ItemKind.Application : Kind;

    [JsonIgnore]
    public string Name => (IsProgram || Kind == ItemKind.Link) && !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName : Kind switch
    {
        ItemKind.Link => new Uri(Target).Host,
        ItemKind.Application or ItemKind.Shortcut => Path.GetFileNameWithoutExtension(Target),
        ItemKind.PackagedApp => Target,
        ItemKind.SteamGame => $"Steam · {Target}",
        _ => Path.GetFileName(Path.TrimEndingDirectorySeparator(Target)) is { Length: > 0 } name ? name : Target
    };

    public static SessionItem FromPath(string path)
    {
        if (Directory.Exists(path)) return new(ItemKind.Folder, path);
        if (InternetShortcut.IsShortcut(path)) return InternetShortcut.Read(path);
        var kind = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".exe" => ItemKind.Application,
            ".lnk" => ItemKind.Shortcut,
            _ => ItemKind.File
        };
        return new(kind, path);
    }

    // Packaged IDs contain a package family, a separator and an application ID.
    // They never contain a shell prefix, arguments or a file path.
    public static bool IsPackagedId(string? value) => value is { Length: <= 128 } &&
        Regex.IsMatch(value, @"\A[A-Za-z0-9.-]{3,50}_[A-Za-z0-9]{13}![A-Za-z0-9.-]{1,64}\z");

    public static bool IsSteamId(string? value) => value is { Length: > 0 and <= 10 }
        && value[0] != '0' && value.All(char.IsAsciiDigit) && uint.TryParse(value, out _);

    public static bool IsWebAddress(string? text) =>
        !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl) &&
        Uri.TryCreate(text, UriKind.Absolute, out var address) &&
        address.Scheme is "http" or "https" && address.Host.Length > 0 && address.UserInfo.Length == 0;

    public bool IsValid()
    {
        if (DelaySeconds is < 0 or > MaxDelay || ((FocusIfOpen || FromQuickSave) && !CanFocus)) return false;
        if (Layout != null && (!CanPosition || !Layout.IsValid())) return false;
        if (Browser != TabBrowser.Default && (Kind != ItemKind.Link || !Enum.IsDefined(Browser))) return false;
        if (Kind == ItemKind.SteamGame) return IsSteamId(Target);
        if (Kind == ItemKind.Link) return IsWebAddress(Target);
        if (Kind == ItemKind.PackagedApp) return IsPackagedId(Target);
        if (!Enum.IsDefined(Kind) || string.IsNullOrWhiteSpace(Target) ||
            !Path.IsPathFullyQualified(Target) || Target.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return false;

        return Kind switch
        {
            ItemKind.Application => Path.GetExtension(Target).Equals(".exe", StringComparison.OrdinalIgnoreCase),
            ItemKind.Shortcut => Path.GetExtension(Target).Equals(".lnk", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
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

    public bool SameContent(Session other) =>
        Title == other.Title && Category == other.Category && Note == other.Note &&
        Preview == other.Preview && Items.SequenceEqual(other.Items);

    public bool Contains(string query)
    {
        bool Found(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        return Found(Title) || Found(Category) || Found(Note) || Items.Any(item => Found(item.Target) || (item.DisplayName != null && Found(item.DisplayName)));
    }
}
