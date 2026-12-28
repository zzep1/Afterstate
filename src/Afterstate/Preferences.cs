using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace Afterstate;

internal readonly record struct QuickShortcut(ModifierKeys Modifiers, Key Key)
{
    internal static QuickShortcut Default => new(ModifierKeys.Control | ModifierKeys.Shift, Key.S);

    internal bool Valid =>
        Modifiers.HasFlag(ModifierKeys.Control) && (Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) != 0 &&
        (Modifiers & ~(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) == 0 &&
        Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F11;

    public override string ToString()
    {
        var key = Key is >= Key.D0 and <= Key.D9 ? (Key - Key.D0).ToString() : Key.ToString();
        string alt = Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt + " : "";
        string shift = Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift + " : "";
        return $"Ctrl + {alt}{shift}{key}";
    }
}

internal sealed record Preferences
{
    public QuickShortcut Shortcut { get; init; } = QuickShortcut.Default;
    public bool SystemWide { get; init; }
    public bool KeepInTray { get; init; }
    public bool ClosePrevious { get; init; }
}

internal sealed class PreferenceStore(string folder)
{
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter<Key>(allowIntegerValues: false),
            new JsonStringEnumConverter<ModifierKeys>(allowIntegerValues: false)
        }
    };
    private string FileName => Path.Combine(folder, "settings.json");

    public Preferences Read()
    {
        if (!File.Exists(FileName)) return new();
        try
        {
            using var stream = File.OpenRead(FileName);
            var options = JsonSerializer.Deserialize<Preferences>(stream, Format);
            if (options is not { Shortcut.Valid: true }) throw new InvalidDataException("Проверьте сочетание клавиш.");
            return options;
        }
        catch (JsonException ex) { throw new InvalidDataException("Не удалось прочитать настройки.", ex); }
    }

    public void Save(Preferences preferences)
    {
        if (!preferences.Shortcut.Valid) throw new InvalidDataException("Выберите другое сочетание клавиш.");
        Directory.CreateDirectory(folder);
        var temp = FileName + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, preferences, Format);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, FileName, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
