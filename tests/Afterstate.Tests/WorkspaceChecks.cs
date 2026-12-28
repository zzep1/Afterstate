using System.Text;
using System.Text.Json;
using Afterstate.Core;

internal static class WorkspaceChecks
{
    internal static void Run(Action<string, Action<SessionStore, string>> check)
    {
        var large = new WorkArea("Secondary", 2560, 1400);
        var small = new WorkArea("Primary", 1365, 720);
        var left = new WindowLayout(large, 0, 0, 1280, 1400);
        var right = left with { X = 1280 };
        var editor = new SessionItem(ItemKind.Application, @"C:\Tools\Editor.exe");
        var site = new SessionItem(ItemKind.Link, "https://example.org/study");
        var session = new Session { Title = "Учёба", Items = [editor, site] };

        check("Existing sessions need no new fields or migration", (store, folder) =>
        {
            var old = store.Save(session);
            string json = File.ReadAllText(Path.Combine(folder, $"{old.Id:N}.json"));
            Require(!json.Contains("Layout") && !json.Contains("Browser"));
            Require(store.Load().Sessions.Single().SameContent(old));
        });
        check("A missing monitor maps adjacent windows onto one smaller work area without gaps", (_, _) =>
        {
            var a = left.On(small);
            var b = right.On(small);
            Require(a.Area == small && b.Area == small && a.Width == b.X && b.X + b.Width == small.Width);
            Require(a.Height == small.Height && a.IsValid() && b.IsValid() && right.On(large) == right);
            Require((right with { Maximized = true }).On(small).Maximized);
        });
        check("Off-screen and oversized captured bounds stay fully on the desktop", (_, _) =>
        {
            Require(WindowLayout.Fit(small, int.MinValue, int.MaxValue, int.MaxValue, 560) ==
                new WindowLayout(small, 0, 160, small.Width, 560));
            Require(WindowLayout.Fit(large, 2559, 1399, 1, 1).On(small).IsValid());
            Invalid(() => WindowLayout.Fit(small, 0, 0, 0, 7));
        });
        check("Invalid coordinates, displays, item kinds and browser values are rejected", (store, _) =>
        {
            foreach (var bad in new[]
            {
                editor with { Layout = left with { X = int.MaxValue } },
                editor with { Layout = left with { Height = 0 } },
                editor with { Layout = left with { Area = null! } },
                editor with { Layout = left with { Area = large with { Width = 90000 } } },
                editor with { Browser = TabBrowser.Edge },
                site with { Layout = left },
                site with { Browser = (TabBrowser)77 }
            }) Invalid(() => store.Save(session with { Items = [bad] }));
        });
        check("Layout and browser preferences round-trip through history, refresh and replacement", (store, _) =>
        {
            var app = editor with { Layout = right, FromQuickSave = true, DelaySeconds = 3 };
            var tab = site with { Browser = TabBrowser.Chrome, DisplayName = "Источники по проекту" };
            var first = store.Save(session with { Items = [app, tab] });
            var merged = QuickSave.Merge(first.Items, [editor]);
            Require(merged.SequenceEqual(first.Items) && first.Contains("ИСТОЧНИКИ"));
            store.Save(first with { Items = [app with { Layout = left }, site] });
            Require(store.Restore(first.Id, 1).SameContent(first));
            Require(app.ReplaceWith(new(ItemKind.Shortcut, @"C:\Editor.lnk")).Layout == right);
            Require(app.ReplaceWith(new(ItemKind.SteamGame, "123")).Layout == null);
        });
        check("Three selected tabs from ten reopen in the chosen order with their browser and title", (store, _) =>
        {
            var chosen = new[] { 1, 4, 8 };
            var tabs = Enumerable.Range(0, 10).Where(chosen.Contains)
                .Select(i => new { title = $"Лекция {i}", url = $"https://example.org/Seminar?i={i}#top", incognito = false });
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, browser = "edge", tabs });
            var selection = BrowserTabs.FromMessage(data);
            Require(selection.Skipped == 0 && selection.Items.Length == 3);
            store.Save(session with { Items = selection.Items });
            var opened = new List<SessionItem>();
            var results = SessionRunner.Run(store.Load().Sessions.Single(), opened.Add);
            Require(results.All(result => result.Success) && opened.All(tab => tab.Browser == TabBrowser.Edge));
            Require(opened.Select(tab => tab.Name).SequenceEqual(chosen.Select(i => $"Лекция {i}")));
            Require(opened.Select(tab => tab.Target).SequenceEqual(tabs.Select(page => page.url)));
        });
        check("Tab import rejects private, unmarked, privileged and credential-bearing pages", (_, _) =>
        {
            const string data = """
                {"version":1,"browser":"chrome","tabs":[
                    {"url":"https://example.org/private","incognito":true},
                    {"url":"https://example.org/unmarked"},
                    {"url":"file:///C:/Windows","incognito":false},
                    {"url":"javascript:alert(0)","incognito":false},
                    {"url":"edge://settings","incognito":false},
                    {"url":"chrome://extensions","incognito":false},
                    {"url":"https://a:b@example.org/","incognito":false},
                    {"url":"https://example.org/Work","incognito":false,"title":"Test\nhidden"},
                    {"url":"https://EXAMPLE.org/Work","incognito":false},
                    {"url":"https://example.org/work","incognito":false,"title":"Example"}
                ]}
                """;
            var result = BrowserTabs.FromMessage(Encoding.UTF8.GetBytes(data));
            Require(result.Skipped == 8 && result.Items.Length == 2 && result.Items[0].Name == "example.org");
            Require(result.Items[1].Name == "Example" && result.Items[1].Browser == TabBrowser.Chrome);
        });
        check("Manual tab import works without extension and preserves case-sensitive addresses", (_, _) =>
        {
            var result = BrowserTabs.FromText(" https://example.org/A \r\nhttps://example.org/a\nbad\nhttps://example.org/A", out var invalid);
            Require(invalid.SequenceEqual(["bad"]));
            Require(result.Skipped == 2 && result.Items.Length == 2 && result.Items.All(t => t.Browser == TabBrowser.Default));
            Invalid(() => BrowserTabs.FromText(string.Join("\n", Enumerable.Repeat(site.Target, 101))));
        });
        check("Malformed or excessive native messages cannot select a program to launch", (_, _) =>
        {
            foreach (var bad in new[] { "{}", "[]", "null", "{", """{"version":1,"tabs":[]}""",
                """{"version":1,"browser":"cmd.exe","tabs":[{"url":"https://example.org/","incognito":false}]}""" })
                Invalid(() => BrowserTabs.FromMessage(Encoding.UTF8.GetBytes(bad)));
            Invalid(() => BrowserTabs.FromMessage(new byte[BrowserTabs.MaxBytes + 1]));
        });
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new Exception("Workspace check failed");
    }

    private static void Invalid(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid workspace data was accepted");
    }
}
