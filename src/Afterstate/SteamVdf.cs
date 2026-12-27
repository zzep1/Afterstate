using System.Text;

namespace Afterstate;

// Steam's library folders and installation manifests use the same quoted
// KeyValues format. Keep each object's fields separate from nested metadata.
internal sealed class SteamVdf
{
    private readonly Dictionary<string, object> _fields = new(StringComparer.OrdinalIgnoreCase);

    public string? this[string key] => _fields.GetValueOrDefault(key) as string;

    public IEnumerable<string> LibraryPaths()
    {
        foreach (var (key, value) in _fields)
        {
            if (key.Length == 0 || !key.All(char.IsAsciiDigit)) continue;
            // Older clients stored a path directly under each library number.
            var path = value is SteamVdf folder ? folder["path"] : value as string;
            if (!string.IsNullOrWhiteSpace(path)) yield return path;
        }
    }

    public static SteamVdf Parse(string text, string root)
    {
        int position = 0;
        if (!Quoted().Equals(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var result = ReadObject(0);
        if (Peek() != -1) throw new InvalidDataException();
        return result;

        int Peek()
        {
            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position])) position++;
                else if (text.AsSpan(position).StartsWith("//"))
                {
                    while (position < text.Length && text[position] != '\n') position++;
                }
                else return text[position];
            }
            return -1;
        }

        string Quoted()
        {
            if (Peek() != '"') throw new InvalidDataException();
            position++;
            var value = new StringBuilder();
            while (position < text.Length)
            {
                char c = text[position++];
                if (c == '"') return value.ToString();
                if (c == '\\' && position < text.Length && text[position] is '\\' or '"')
                    c = text[position++];
                value.Append(c);
            }
            throw new InvalidDataException();
        }

        SteamVdf ReadObject(int depth)
        {
            if (depth > 16 || Peek() != '{') throw new InvalidDataException();
            position++;
            var fields = new SteamVdf();
            while (Peek() != '}')
            {
                var key = Quoted();
                object value = Peek() == '{' ? ReadObject(depth + 1) : Quoted();
                if (!fields._fields.TryAdd(key, value)) throw new InvalidDataException();
            }
            position++;
            return fields;
        }
    }
}
