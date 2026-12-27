using System.IO;
using Afterstate;
using Afterstate.Core;

internal static class FocusCheck
{
    public static void Run()
    {
        var editor = new SessionItem(ItemKind.Application, @"C:\Demo\Editor.exe");
        var sibling = editor with { Target = @"D:\Demo\Editor.exe" };
        var chat = new SessionItem(ItemKind.PackagedApp, "OpenAI.Codex_2p2nqsd0c76g0!App", "ChatGPT");
        var other = chat with { Target = "OpenAI.Codex_2p2nqsd0c76g0!Other" };
        var hosted = new WindowInfo(30, 3, 40, 4);
        (WindowInfo, SessionItem)[] windows =
        [
            (new(10, 1, 10, 1), sibling),
            (new(20, 2, 20, 2), other),
            (hosted, chat),
            (new(50, 5, 50, 5), editor),
            (new(60, 5, 60, 5), editor)
        ];
        var activated = new List<WindowInfo>();
        bool Focus(SessionItem item) => Desktop.TryFocus(item, windows, window =>
        {
            activated.Add(window);
            return true;
        });

        Check(Focus(editor with { Target = @"c:\demo\EDITOR.exe" }) && activated.Single().Frame == 50,
            "Exact executable path, only one matching window");
        Check(Focus(chat with { DisplayName = "Changed" }) && activated[1] == hosted,
            "Full AUMID selects the correct hosted frame");
        Check(!Focus(editor with { Target = @"E:\Demo\Editor.exe" }) &&
            !Focus(chat with { Target = "OpenAI.Codex_2p2nqsd0c76g0!Missing" }) && activated.Count == 2,
            "Same filename or package family alone cannot match");

        SessionItem[] separate =
        [
            new(ItemKind.Shortcut, @"C:\Demo\Steam.lnk"),
            new(ItemKind.File, @"C:\Demo\Notes.txt"),
            new(ItemKind.Folder, @"C:\Demo"),
            new(ItemKind.Link, "https://example.org"),
            new(ItemKind.SteamGame, "440")
        ];
        foreach (var item in separate)
            Check(!Desktop.TryFocus(item, [(hosted, item)], _ => true), $"Independent request for {item.Kind}");

        int attempts = 0;
        try
        {
            Desktop.TryFocus(editor, windows, _ => { attempts++; return false; });
            throw new Exception("A blocked focus request must not fall through to a new launch.");
        }
        catch (InvalidOperationException ex)
        {
            Check(attempts == 1 && ex.Message.Contains("окно"), "Blocked or stale window reported once");
        }

        const string path = @"C:\Program Files\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0\ChatGPT.exe";
        var catalog = new Lazy<SessionItem[]>(() => [chat]);
        var identified = Desktop.IdentifyProgram(path, other.Target, catalog, chat);
        Check(identified?.Target == other.Target && !catalog.IsValueCreated,
            "An explicit AUMID takes precedence without reading the catalog");
        Check(Desktop.IdentifyProgram(path, null, catalog, editor) == null && !catalog.IsValueCreated,
            "Searching for classic programs skips unrelated packages");
        Check(Desktop.IdentifyProgram(path, null, catalog, chat) == chat,
            "A hosted process without an AUMID can match a unique registration");
        Check(Desktop.IdentifyProgram(path, null, new(() => [chat, other]), chat) == null,
            "An ambiguous package is never guessed");

        Check(Desktop.SteamAddress("440") == "steam://rungameid/440", "Steam launch uses a fixed URI");
        try
        {
            Desktop.SteamAddress("440/invalid");
            throw new Exception("Steam launch accepted a non-numeric ID.");
        }
        catch (InvalidDataException) { Console.WriteLine("PASS  Invalid Steam destination rejected"); }
    }

    private static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine($"PASS  {name}");
    }
}
