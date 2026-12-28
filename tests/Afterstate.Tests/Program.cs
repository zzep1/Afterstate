using Afterstate.Core;

var root = Directory.CreateTempSubdirectory("Afterstate-");
int passed = 0;
try
{
    var link = new SessionItem(ItemKind.Link, "https://example.org/Work?a=2&b=3");
    var file = new SessionItem(ItemKind.File, Path.Combine(root.FullName, "Лекция 1.txt"));
    File.WriteAllText(file.Target, "Мой конспект");
    var folder = new SessionItem(ItemKind.Folder, root.FullName);
    var app = new SessionItem(ItemKind.Application, Environment.ProcessPath!);
    var session = new Session { Title = "Учёба", Note = "Задача 4", Category = "Курс", Items = [file, link, folder, app] };

    Check("Round-trip, unicode paths and all four kinds", (store, _) =>
    {
        store.Save(session);
        var saved = store.Load().Sessions.Single();
        Assert(saved.Title == session.Title && saved.Note == session.Note && saved.Id == session.Id);
        Assert(saved.Items.SequenceEqual(session.Items) && saved.Items[0].Name == "Лекция 1.txt");
        Assert(saved.Items[1].Name == "example.org");
    });
    Check("Search covers title, category, note and path", (_, _) =>
    {
        foreach (var part in new[] { "УЧЁ", "курс", "ЗАДАЧА", "лекция", "Example" }) Assert(session.Contains(part));
        Assert(!session.Contains("zzz"));
    });
    Check("Reject empty drafts, relative paths and non-web URLs", (store, _) =>
    {
        Reject(() => store.Save(session with { Title = "  " }));
        Reject(() => store.Save(session with { Items = [] }));
        Reject(() => store.Save(session with { Items = [file with { Target = "local.txt" }] }));
        Reject(() => store.Save(session with { Items = [app with { Target = file.Target }] }));
        foreach (var bad in new[] { "file:///C:/test", "mailto:a@b.de", "javascript:void(0)", "http://", "ftp://example.org", "https://a:b@example.org", "https://a\nb" })
            Reject(() => store.Save(session with { Items = [link with { Target = bad }] }));
        Assert(store.Load().Sessions.Count == 0);
    });
    Check("Application paths ignore case, web paths preserve it", (_, _) =>
    {
        Assert(app.Matches(app with { Target = app.Target.ToUpperInvariant() }));
        Assert(!link.Matches(link with { Target = link.Target.ToLowerInvariant() }));
    });
    Check("Replace and detach a preview without leaking old files", (store, dir) =>
    {
        var first = store.Save(session, [1]);
        var old = store.PreviewPath(first)!;
        var second = store.Save(first with { Title = "Тест" }, [2]);
        Assert(!File.Exists(old) && File.ReadAllBytes(store.PreviewPath(second)!).Single() == 2);
        store.Save(second with { Preview = null });
        Assert(Directory.GetFiles(dir, "*.jpg").Length == 0);
        Assert(store.Load().Sessions.Single().Title == "Тест");
    });
    Check("Failed edit keeps both previous record and image", (store, dir) =>
    {
        var saved = store.Save(session, [1]);
        var temp = Path.Combine(dir, $"{session.Id:N}.json.tmp");
        Directory.CreateDirectory(temp);
        try { store.Save(saved with { Title = "Changed" }, [2]); throw new Exception("Write should fail"); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        var original = store.Load().Sessions.Single();
        Assert(original.Title == session.Title && Directory.GetFiles(dir, "*.jpg").Single() == store.PreviewPath(saved));
        Assert(File.ReadAllBytes(store.PreviewPath(saved)!).Single() == 1);
    });
    Check("Skip damaged, foreign and unsupported records", (store, dir) =>
    {
        store.Save(session);
        var json = File.ReadAllText(Directory.GetFiles(dir).Single());
        File.WriteAllText(Path.Combine(dir, "bad.json"), "{");
        File.WriteAllText(Path.Combine(dir, $"{Guid.NewGuid():N}.json"), json);
        File.WriteAllText(Path.Combine(dir, "junk.json.tmp"), "{}");
        var other = Guid.NewGuid();
        File.WriteAllText(Path.Combine(dir, $"{other:N}.json"), json.Replace(session.Id.ToString(), other.ToString()).Replace("\"Version\": 1", "\"Version\": 9"));
        var result = store.Load();
        Assert(result.Skipped.Count == 3 && result.Sessions.Single().Id == session.Id);
    });
    Check("Recent launch moves a card to the front", (store, _) =>
    {
        store.Save(session);
        var other = store.Save(session with { Id = Guid.NewGuid(), Modified = session.Modified.AddDays(1) });
        Assert(store.Load().Sessions.First().Id == other.Id);
        store.Save(session with { LastOpened = other.Modified.AddMinutes(1) });
        Assert(store.Load().Sessions.First().Id == session.Id);
    });
    Check("Missing files and shell errors do not stop the remaining items", (_, dir) =>
    {
        var missing = file with { Target = Path.Combine(dir, "missing.txt") };
        var calls = new List<SessionItem>();
        var report = SessionRunner.Run(session with { Items = [missing, app, folder, file, link] }, item =>
        {
            if (item == app) throw new System.ComponentModel.Win32Exception(5);
            calls.Add(item);
        });
        Assert(report.Count == 5 && report.Count(r => r.Success) == 3);
        Assert(!report[0].Success && !report[1].Success && calls.SequenceEqual([folder, file, link]));
    });
    Check("Delete removes only Afterstate data", (store, dir) =>
    {
        store.Delete(store.Save(session, [1]));
        Assert(!Directory.EnumerateFiles(dir).Any() && File.ReadAllText(file.Target) == "Мой конспект");
    });
    var packaged = new SessionItem(ItemKind.PackagedApp, "Example.Desktop_1234567890abc!Main", "Мои заметки");
    var shortcut = SessionItem.FromPath(Path.Combine(root.FullName, "Профиль.LNK"));
    var legacy = new SessionItem(ItemKind.Application,
        @"C:\Program Files\WindowsApps\Example.Desktop_1.2.3.4_x64__1234567890abc\app\Editor.exe");

    Check("Read v0.1 JSON without writing or requiring a display name", (store, dir) =>
    {
        const string id = "46e83e9fb7b64f45afe71754fb25004e";
        var path = Path.Combine(dir, id + ".json");
        const string content = """
            {"Version":1,"Id":"46e83e9f-b7b6-4f45-afe7-1754fb25004e","Title":"Old","Category":"Study",
             "Note":"Page 20","Items":[{"Kind":"Application","Target":"C:\\Old\\App.exe"}]}
            """;
        File.WriteAllText(path, content);
        var saved = store.Load().Sessions.Single();
        Assert(saved.Items.Single().Name == "App" && saved.Note == "Page 20");
        Assert(File.ReadAllText(path) == content);
    });
    Check("Store packaged ID, display name and shortcut unchanged", (store, _) =>
    {
        store.Save(session with { Items = [packaged, shortcut] });
        var saved = store.Load().Sessions.Single();
        Assert(saved.Items.SequenceEqual([packaged, shortcut]) && saved.Contains("мои зам"));
        Assert(saved.Items[0].Name == "Мои заметки" && saved.Items[1].Name == "Профиль");
        Assert(saved.Items.All(i => i.IconKind == ItemKind.Application));
    });
    Check("Accept only package identities and real shortcut extensions", (store, _) =>
    {
        Assert(SessionItem.IsPackagedId("OpenAI.Codex_2p2nqsd0c76g0!App"));
        foreach (var target in new[] { "", "bad", "shell:AppsFolder\\" + packaged.Target,
            packaged.Target + " /a", packaged.Target + "\n", packaged.Target + "!B", @"C:\test.exe" })
            Reject(() => store.Save(session with { Items = [packaged with { Target = target }] }));
        Assert(!(shortcut with { Target = app.Target }).IsValid());
        Assert(!(shortcut with { Target = "path.lnk" }).IsValid());
    });
    Check("Deduplicate by ID or full shortcut path, not label", (_, _) =>
    {
        Assert(packaged.Matches(packaged with { DisplayName = "Другое имя" }));
        Assert(!packaged.Matches(packaged with { Target = packaged.Target + "2" }));
        Assert(shortcut.Matches(shortcut with { Target = shortcut.Target.ToUpperInvariant() }));
        Assert(!shortcut.Matches(shortcut with { Target = Path.Combine(root.FullName, "Second", "Профиль.lnk") }));
    });
    Check("Resolve a stale WindowsApps path using only the signed package family", (_, _) =>
    {
        var family = PackagePath.Family(legacy.Target);
        Assert(family == "Example.Desktop_1234567890abc");
        Assert(PackagePath.Family(@"C:\Tools\Editor.exe") == null);
        var unrelated = packaged with { Target = "Example.Desktop_1234567890xyz!Main" };
        Assert(PackagePath.Resolve(family!, [unrelated, packaged]) == packaged);
        var opened = new List<SessionItem>();
        int reads = 0;
        var result = SessionRunner.Run(session with { Items = [legacy, packaged, legacy] },
            opened.Add, () => { reads++; return [packaged]; });
        Assert(result.Single().Success && opened.Single() == packaged && reads == 1);
    });
    Check("Ambiguous and uninstalled packages require explicit replacement", (_, _) =>
    {
        int opened = 0;
        var report = SessionRunner.Run(session with { Items = [legacy, packaged, shortcut, link] }, item =>
        {
            if (item == packaged) throw new System.Runtime.InteropServices.COMException("Not installed");
            opened++;
        }, () => [packaged, packaged with { Target = packaged.Target + "2" }]);
        Assert(report[0].Error!.Contains("несколько") && !report[1].Success);
        Assert(report[2].Error!.Contains("Ярлык") && report[3].Success && opened == 1);
    });
    Check("Send ten requests in order and isolate access denial", (_, _) =>
    {
        var items = Enumerable.Range(0, 10).Select(i => packaged with { Target = packaged.Target + i }).ToArray();
        var seen = new List<SessionItem>();
        var report = SessionRunner.Run(session with { Items = items }, item =>
        {
            seen.Add(item);
            if (item == items[4]) throw new System.ComponentModel.Win32Exception(5);
        });
        Assert(seen.SequenceEqual(items) && report.Count(r => r.Success) == 9);
        Assert(report[4].Error!.Contains("Установленные"));
    });
    Check("Launch options round-trip, defaults stay compatible with old items", (store, _) =>
    {
        var settings = app with { DelaySeconds = 60, FocusIfOpen = true };
        var game = new SessionItem(ItemKind.SteamGame, "440", "Игра");
        store.Save(session with { Items = [settings, game, file] });
        var items = store.Load().Sessions.Single().Items;
        Assert(items.SequenceEqual([settings, game, file]) && items.Last().DelaySeconds == 0);
        Assert(settings.ReplaceWith(packaged) == (packaged with { DelaySeconds = 60, FocusIfOpen = true }));
        Assert(settings.ReplaceWith(game) == (game with { DelaySeconds = 60 }));
        foreach (var bad in new[] { file with { FocusIfOpen = true }, app with { DelaySeconds = -1 },
            app with { DelaySeconds = 61 }, game with { FocusIfOpen = true } })
            Reject(() => store.Save(session with { Items = [bad] }));
    });
    Check("Only positive canonical Steam IDs are dispatched", (_, _) =>
    {
        Assert(SessionItem.IsSteamId("4294967295") && !SessionItem.IsSteamId(null));
        string[] ids = ["0", "012", " 12", "12\n", "１２", "-1", "4294967296", "440?args", "440 /run", "440"];
        var calls = new List<string>();
        var report = SessionRunner.Run(session with
        {
            Items = ids.Select(id => new SessionItem(ItemKind.SteamGame, id)).ToArray()
        }, item => calls.Add(item.Target));
        Assert(report.Count(r => r.Success) == 1 && calls.SequenceEqual(["440"]));
    });
    Check("Wait before each selected item, then focus or launch in order", (_, _) =>
    {
        var calls = new List<string>();
        var runner = new SessionRunner(item => calls.Add("open " + item.Name))
        {
            Delay = (duration, _) => { calls.Add($"wait {duration.TotalSeconds}"); return Task.CompletedTask; },
            TryFocus = item => { calls.Add("focus " + item.Name); return item.Kind == ItemKind.PackagedApp; },
            ReadPackages = () => [packaged]
        };
        var results = runner.RunAsync([file with { DelaySeconds = 1 }, legacy with { FocusIfOpen = true },
            app with { DelaySeconds = 3, FocusIfOpen = true }, app]).GetAwaiter().GetResult();
        Assert(results.All(r => r.Success) && results[1].Item.Target == legacy.Target);
        Assert(calls.SequenceEqual(["wait 1", "open " + file.Name, "focus " + packaged.Name,
            "wait 3", "focus " + app.Name, "open " + app.Name, "open " + app.Name]));
    });
    Check("Retry cannot reactivate a successful legacy package via another identity", (_, _) =>
    {
        var opened = new List<SessionItem>();
        var first = SessionRunner.Run(session with { Items = [legacy] }, opened.Add, () => [packaged]);
        var retry = new SessionRunner(opened.Add)
        {
            PreviouslyOpened = [first.Single().Resolved],
            ReadPackages = () => [packaged]
        };
        var results = retry.RunAsync([packaged, legacy, file]).GetAwaiter().GetResult();
        Assert(results.Single().Item == file && opened.SequenceEqual([packaged, file]));
    });
    Check("A focus rejection stays an error without opening a duplicate", (_, _) =>
    {
        var calls = new List<SessionItem>();
        var runner = new SessionRunner(calls.Add) { TryFocus = _ => throw new InvalidOperationException("Blocked") };
        var results = runner.RunAsync([app with { FocusIfOpen = true }, file]).GetAwaiter().GetResult();
        Assert(results.First().Error == "Blocked" && calls.SequenceEqual([file]));
    });
    Check("Stopping during a delay returns completed rows without starting the rest", (_, _) =>
    {
        using var stop = new CancellationTokenSource();
        var calls = new List<SessionItem>();
        var runner = new SessionRunner(calls.Add)
        {
            Delay = (_, token) => { stop.Cancel(); return Task.FromCanceled(token); }
        };
        var results = runner.RunAsync([file, app with { DelaySeconds = 5 }, link], stop.Token).GetAwaiter().GetResult();
        Assert(results.Single().Success && calls.SequenceEqual([file]));
    });
    HistoryChecks.Run(Check);
    WorkspaceChecks.Run(Check);
    Console.WriteLine($"{passed} passed");
}
finally { root.Delete(recursive: true); }

void Check(string name, Action<SessionStore, string> test)
{
    var dir = root.CreateSubdirectory(passed.ToString()).FullName;
    test(new SessionStore(dir), dir);
    Console.WriteLine($"PASS  {name}");
    passed++;
}

static void Assert(bool condition)
{
    if (!condition) throw new Exception("Assertion failed");
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Expected an invalid session");
}
