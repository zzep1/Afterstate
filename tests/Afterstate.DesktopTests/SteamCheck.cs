using System.IO;
using System.Text;
using Afterstate;
using Afterstate.Core;

internal static class SteamCheck
{
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate Steam ");
        try
        {
            CheckLibraries(temp.FullName);
            CheckShortcuts(Path.Combine(temp.FullName, "Моя игра.url"));
            Console.WriteLine("PASS  Steam libraries, manifests and shortcuts");
        }
        finally { temp.Delete(recursive: true); }
    }

    private static void CheckLibraries(string root)
    {
        var primary = Path.Combine(root, "Steam");
        var extra = Path.Combine(root, "Ещё игры");
        var legacy = Path.Combine(root, "Старая библиотека");
        foreach (var library in new[] { primary, extra, legacy })
            Directory.CreateDirectory(Path.Combine(library, "steamapps", "common", "Game"));

        static string Escape(string value) => value.Replace(@"\", @"\\");
        var index = Path.Combine(primary, "steamapps", "libraryfolders.vdf");
        File.WriteAllText(index, $$"""
            "libraryfolders"
            {
                // A current library with a nested app list, plus an older path-only entry.
                "0" { "path" "{{Escape(primary)}}" }
                "1" { "path" "{{Escape(extra)}}" "apps" { "42" "77" } }
                "2" "{{Escape(legacy)}}"
                "3" { "path" "relative" }
            }
            """);

        static void Manifest(string library, string id, string directory = "Game", string flags = "4",
            string? filenameId = null)
        {
            var path = Path.Combine(library, "steamapps", $"appmanifest_{filenameId ?? id}.acf");
            File.WriteAllText(path, $$"""
                "AppState"
                {
                    "UserConfig" { "appid" "100" "name" "Unrelated" }
                    "appid" "{{id}}"
                    "name" "Игра \"{{id}}\""
                    "installdir" "{{Escape(directory)}}"
                    "StateFlags" "{{flags}}"
                }
                """);
        }

        Manifest(primary, "11");
        Manifest(extra, "11");
        Manifest(extra, "42", flags: "6");
        Manifest(legacy, "77");
        Manifest(primary, "228980");
        Manifest(primary, "12", flags: "2");
        Manifest(primary, "13", "Missing");
        Manifest(primary, "14", filenameId: "15");
        Manifest(primary, "16", "..");
        Manifest(primary, "17", @"..\common\Game");
        Manifest(primary, "18", root);
        File.WriteAllText(Path.Combine(primary, "steamapps", "appmanifest_19.acf"), "\"AppState\" {");

        var games = SteamGames.Scan([primary, primary]);
        if (!games.Select(game => game.Target).Order().SequenceEqual(["11", "42", "77"]) ||
            games.Any(game => game.Kind != ItemKind.SteamGame || !game.IsValid() ||
                game.Name != $"Игра \"{game.Target}\""))
            throw new InvalidOperationException("Unexpected Steam catalog from local libraries.");

        File.WriteAllText(index, "\"libraryfolders\" { \"0\" { \"path\" \"unfinished");
        if (SteamGames.Scan([primary]) is not [{ Target: "11" }])
            throw new InvalidOperationException("A damaged Steam index hid the primary library.");
    }

    private static void CheckShortcuts(string path)
    {
        const string header = "[InternetShortcut]\r\nURL=";
        File.WriteAllText(path, "[Other]\r\nIconIndex=0\r\n" + header + "steam://rungameid/42\r\nIconFile=unused");
        var game = SessionItem.FromPath(path);
        if (game.Kind != ItemKind.SteamGame || game.Target != "42" || game.Name != "Моя игра")
            throw new InvalidOperationException("The Steam shortcut did not preserve the game ID and name.");

        File.WriteAllText(path, header + "steam://run/42", Encoding.Unicode);
        if (!game.Matches(SessionItem.FromPath(path)))
            throw new InvalidOperationException("Equivalent Steam shortcuts must match.");

        File.WriteAllText(path, header + "https://example.org/study");
        var link = new SessionItem(ItemKind.Link, "https://example.org/study");
        var legacy = new SessionItem(ItemKind.File, path);
        var opened = new List<SessionItem>();
        var report = SessionRunner.Run(new Session { Items = [legacy] }, opened.Add);
        if (SessionItem.FromPath(path) != link || opened.Single() != link || report.Single().Item != legacy)
            throw new InvalidOperationException("Safe web shortcuts must work in existing sessions.");

        foreach (var text in new[]
        {
            "[Other]\nURL=steam://rungameid/42", header + "file:///C:/demo.exe", header + "steam://install/42",
            header + "steam://run/42//-option", header + "steam://rungameid/42?arg=1", header + "steam://run/0",
            header + "steam://run/042", header + "steam://run/4294967296", header + "steam://run/42\nURL=steam://run/12"
        })
        {
            File.WriteAllText(path, text);
            try { SessionItem.FromPath(path); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("An invalid Steam shortcut was accepted.");
        }
    }
}
