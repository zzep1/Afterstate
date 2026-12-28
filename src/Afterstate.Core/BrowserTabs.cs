using System.Text.Json;

namespace Afterstate.Core;

public enum TabBrowser { Default, Chrome, Edge }

public sealed record TabSelection(SessionItem[] Items, int Skipped);

public static class BrowserTabs
{
    public const int MaxBytes = 512 * 1024;
    public const int MaxTabs = 100;
    public const int MaxUrlLength = 8192;
    private static readonly JsonSerializerOptions Format = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 5 };
    private sealed record Packet(int Version, string? Browser, Page?[]? Tabs);
    private sealed record Page(string? Url, string? Title, bool? Incognito);

    public static TabSelection FromMessage(ReadOnlySpan<byte> message)
    {
        if (message.Length is 0 or > MaxBytes) throw new InvalidDataException("Список вкладок слишком большой или пустой.");
        try
        {
            var packet = JsonSerializer.Deserialize<Packet>(message, Format);
            if (packet is not { Version: 1, Tabs.Length: > 0 and <= MaxTabs })
                throw new InvalidDataException("Ожидается список от 1 до 100 вкладок Afterstate.");
            var browser = packet.Browser switch
            {
                "chrome" => TabBrowser.Chrome,
                "edge" => TabBrowser.Edge,
                _ => throw new InvalidDataException("Браузер не поддерживается.")
            };
            return Collect(packet.Tabs, browser);
        }
        catch (JsonException ex) { throw new InvalidDataException("Не удалось прочитать вкладки.", ex); }
    }

    public static TabSelection FromText(string text) => FromText(text, out _);

    public static TabSelection FromText(string text, out string[] invalidLines)
    {
        if (text.Length > MaxBytes) throw new InvalidDataException("Список ссылок слишком большой.");
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length > MaxTabs) throw new InvalidDataException("Добавьте до 100 страниц за один раз.");
        var invalid = new List<string>();
        var result = Collect(lines.Select(line => new Page(line, null, false)), TabBrowser.Default, invalid);
        invalidLines = invalid.ToArray();
        return result;
    }

    private static TabSelection Collect(IEnumerable<Page?> pages, TabBrowser browser, List<string>? invalid = null)
    {
        var items = new List<SessionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int skipped = 0;
        foreach (var page in pages)
        {
            if (page is not { Incognito: false, Url.Length: > 0 and <= MaxUrlLength } ||
                !SessionItem.IsWebAddress(page.Url))
            {
                if (page?.Url != null) invalid?.Add(page.Url);
                skipped++;
                continue;
            }

            var url = new Uri(page.Url).AbsoluteUri;
            if (url.Length > MaxUrlLength) { invalid?.Add(page.Url); skipped++; continue; }
            if (!seen.Add(url)) { skipped++; continue; }
            string? title = page.Title?.Trim();
            if (string.IsNullOrEmpty(title) || title.Length > 300 || title.Any(char.IsControl)) title = null;
            items.Add(new(ItemKind.Link, url, title) { Browser = browser });
        }
        return new(items.ToArray(), skipped);
    }
}
