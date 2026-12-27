namespace Afterstate.Core;

// Never ask the shell to interpret a URL file. Extract only a plain web address
// or a Steam game ID, ignoring icon paths and other optional shortcut fields.
public static class InternetShortcut
{
    public static bool IsShortcut(string path) =>
        Path.GetExtension(path.TrimEnd(' ', '.')).Equals(".url", StringComparison.OrdinalIgnoreCase);

    public static SessionItem Read(string path)
    {
        const string invalid = "Выберите ярлык .url со ссылкой HTTP, HTTPS или числовым ID игры Steam без параметров.";
        if (!IsShortcut(path)) throw new InvalidDataException(invalid);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 64 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Ярлык недоступен или слишком велик.");

        bool inShortcut = false;
        string? url = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inShortcut = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            int equals = line.IndexOf('=');
            if (!inShortcut || equals < 0 || !line[..equals].Trim().Equals("URL", StringComparison.OrdinalIgnoreCase))
                continue;
            if (url != null) throw new InvalidDataException(invalid);
            url = line[(equals + 1)..].Trim();
        }

        if (url == null) throw new InvalidDataException(invalid);
        if (SessionItem.IsWebAddress(url)) return new(ItemKind.Link, new Uri(url).AbsoluteUri);
        const string game = "steam://rungameid/";
        const string run = "steam://run/";
        var id = url.StartsWith(game, StringComparison.OrdinalIgnoreCase) ? url[game.Length..]
            : url.StartsWith(run, StringComparison.OrdinalIgnoreCase) ? url[run.Length..] : "";
        if (!SessionItem.IsSteamId(id)) throw new InvalidDataException(invalid);
        return new(ItemKind.SteamGame, id, Path.GetFileNameWithoutExtension(path));
    }
}
