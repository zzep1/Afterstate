using Afterstate.Core;

internal static class HistoryChecks
{
    internal static void Run(Action<string, Action<SessionStore, string>> check)
    {
        var manual = new SessionItem(ItemKind.Application, @"C:\Tools\Editor.exe") { DelaySeconds = 4 };
        var running = new SessionItem(ItemKind.PackagedApp, "Example.Desktop_1234567890abc!Main", "Доска")
            { FromQuickSave = true, DelaySeconds = 2, FocusIfOpen = true };
        var closed = manual with { Target = @"D:\Tools\Other.exe", FromQuickSave = true };
        var link = new SessionItem(ItemKind.Link, "https://example.org/Work");
        var doc = new SessionItem(ItemKind.File, @"C:\Study\Notes.txt");
        var folder = new SessionItem(ItemKind.Folder, @"C:\Study");
        var shortcut = new SessionItem(ItemKind.Shortcut, @"C:\Study\Game.lnk");
        var game = new SessionItem(ItemKind.SteamGame, "440");
        var added = new SessionItem(ItemKind.Application, @"C:\Extra\Editor.exe");
        var first = new Session
        {
            Title = "Подготовка", Category = "Учёба", Note = "Глава 4",
            Items = [manual, link, closed, doc, running, folder, shortcut, game]
        };

        check("Refresh keeps manual rows and order, updates only captured programs", (store, _) =>
        {
            var windows = new[] { added, manual, running with { DisplayName = "Новое имя", Target = running.Target.ToUpperInvariant() },
                added with { Target = added.Target.ToLowerInvariant() }, link, game, shortcut, manual with { Target = "broken" } };
            var updated = QuickSave.Merge(first.Items, windows);
            Require(updated.SequenceEqual([manual, link, doc, running, folder, shortcut, game, added with { FromQuickSave = true }]));
            var saved = store.Save(first with { Items = updated });
            var afterRestart = store.Load().Sessions.Single();
            Require(afterRestart.SameContent(saved));
            Require(QuickSave.Merge(afterRestart.Items, []).SequenceEqual([manual, link, doc, folder, shortcut, game]));
            Require(!running.ReplaceWith(added).FromQuickSave);
        });

        check("A v0.3 entry remains manual even after its program closes", (store, dir) =>
        {
            var saved = store.Save(first with { Items = [manual, link] });
            string json = File.ReadAllText(Directory.GetFiles(dir, "*.json").Single());
            Require(!json.Contains("FromQuickSave"));
            var old = store.Load().Sessions.Single();
            Require(QuickSave.Merge(old.Items, []).SequenceEqual(saved.Items));
            foreach (var item in new[] { folder, link, doc, game, shortcut })
                Require(!(item with { FromQuickSave = true }).IsValid());
        });

        check("Two date changes and an identical save never fill history", (store, dir) =>
        {
            store.Save(first);
            store.Save(first with { Modified = DateTimeOffset.UtcNow.AddMinutes(4) });
            store.Save(first with { LastOpened = DateTimeOffset.UtcNow });
            var last = DateTimeOffset.UtcNow.AddMinutes(7);
            store.MarkOpened(first.Id, last);
            var history = store.History(first.Id);
            Require(history.Current is { Number: 1 } && history.Current.State.LastOpened == last &&
                history.Previous.Count == 0 && !Directory.Exists(Path.Combine(dir, "History")));
        });

        check("Restore version two after three edits and recover the latest version again", (store, dir) =>
        {
            var second = first with { Title = "Вторая", Note = "Новая заметка", Items = [doc, running, link] };
            var third = second with { Category = "Работа", Items = [running with { DelaySeconds = 10 }, doc] };
            var last = third with { Items = [doc, link, folder, game] };
            foreach (var version in new[] { first, second, third, last }) store.Save(version);
            var restarted = new SessionStore(dir);
            var history = restarted.History(first.Id);
            Require(history.Current.Number == 4 && history.Current.State.SameContent(last));
            Require(history.Previous.Select(r => r.Number).SequenceEqual([3, 2, 1]));
            Require(history.Previous[1].State.SameContent(second));
            var now = DateTimeOffset.UtcNow;
            restarted.MarkOpened(first.Id, now);
            var restored = restarted.Restore(first.Id, 2);
            Require(restored.SameContent(second) && restored.LastOpened == now && restored.Created == first.Created);
            Require(restarted.History(first.Id).Previous[0].State.SameContent(last));
            Require(restarted.Restore(first.Id, 4).SameContent(last));
            Require(restarted.Load().Sessions.Count == 1 && Directory.GetFiles(dir, "*.json").Length == 1);
            Require(!Directory.EnumerateFiles(dir, "*.txt", SearchOption.AllDirectories).Any());
        });

        check("Order, focus, delay and pin changes create independent revisions", (store, _) =>
        {
            store.Save(first with { Items = [manual, running] });
            store.Save(first with { Items = [running, manual] });
            store.Save(first with { Items = [running with { FocusIfOpen = false }, manual] });
            store.Save(first with { Items = [running with { FocusIfOpen = false, DelaySeconds = 0 }, manual] });
            store.Save(first with { Items = [running with { FocusIfOpen = false, DelaySeconds = 0, FromQuickSave = false }, manual] });
            Require(store.History(first.Id).Previous.Count == 4);
        });

        check("Successive revisions share their current cover until it changes", (store, dir) =>
        {
            var saved = store.Save(first, [1, 2, 3]);
            store.Save(saved with { Title = "Вторая" });
            store.Save(saved with { Title = "Третья" });
            Require(Images(dir).Length == 1);
            var other = store.Save(saved with { Note = "Другая" }, [4]);
            Require(Images(dir).Length == 2);
            foreach (var old in store.History(first.Id).Previous)
                Require(File.ReadAllBytes(store.RevisionPreviewPath(old.State)!).SequenceEqual(new byte[] { 1, 2, 3 }));
            var restored = store.Restore(first.Id, 2);
            Require(restored.Title == "Вторая" && File.ReadAllBytes(store.PreviewPath(restored)!).Length == 3);
            Require(restored.Preview == saved.Preview && Images(dir).Length == 2);
            Require(File.ReadAllBytes(store.RevisionPreviewPath(other)!).Single() == 4);
            store.ClearHistory(first.Id);
            Require(Images(dir).Single() == store.PreviewPath(restored) && store.History(first.Id).Previous.Count == 0);
        });

        check("Changing back and forth reuses the same two images across restarts", (_, dir) =>
        {
            var store = new SessionStore(dir, previewBudget: 3);
            var one = store.Save(first, [1, 2, 3]);
            var two = store.Save(one with { Title = "Смена" }, [4, 5, 6]);
            for (int i = 0; i < 8; i++)
            {
                store = new SessionStore(dir, previewBudget: 3);
                var old = store.History(first.Id).Previous.First().Number;
                var restored = store.Restore(first.Id, old);
                Require(restored.Preview == (i % 2 == 0 ? one.Preview : two.Preview));
                Require(Images(dir).Length == 2);
                Require(store.History(first.Id).Previous.All(r => File.Exists(store.RevisionPreviewPath(r.State))));
            }
        });

        check("Ten-version limit also prunes unreferenced previews", (store, dir) =>
        {
            for (int i = 1; i <= 16; i++) store.Save(first with { Title = $"№{i}" }, [(byte)i]);
            var history = store.History(first.Id);
            Require(history.Current.Number == 16 && history.Previous.Count == 10);
            Require(history.Previous.First().Number == 15 && history.Previous.Last().Number == 6);
            Require(Images(dir).Length == 11 && Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories).Length == 11);
            Require(history.Previous.All(r => File.ReadAllBytes(store.RevisionPreviewPath(r.State)!).Single() == r.Number));
        });

        check("Shared preview budget keeps current covers and preserves old compositions", (_, dir) =>
        {
            var store = new SessionStore(dir, previewBudget: 5);
            var one = store.Save(first, [1, 2, 3, 4]);
            var two = store.Save(first with { Id = Guid.NewGuid() }, [5, 6, 7, 8]);
            var currentOne = store.Save(one with { Title = "A" }, [10, 11, 12, 13, 14, 15]);
            File.SetLastWriteTimeUtc(store.RevisionPreviewPath(one)!, DateTime.UtcNow.AddDays(-2));
            var currentTwo = store.Save(two with { Title = "B" }, [9]);
            Require(store.RevisionPreviewPath(one) == null && store.RevisionPreviewPath(two) != null);
            Require(File.Exists(store.PreviewPath(currentOne)) && File.Exists(store.PreviewPath(currentTwo)));
            Require(Images(dir).Length == 3);
            var restored = store.Restore(first.Id, 1);
            Require(restored.Title == first.Title && restored.Preview == null && restored.Items.SequenceEqual(first.Items));
            Require(store.History(two.Id).Previous.Count == 1 && File.Exists(store.PreviewPath(currentTwo)));
        });

        check("A blocked history folder cannot destroy either original file", (store, dir) =>
        {
            var current = store.Save(first, [11]);
            var file = Directory.GetFiles(dir, "*.json").Single();
            var before = File.ReadAllBytes(file);
            File.WriteAllText(Path.Combine(dir, "History"), "occupied");
            ExpectError(() => store.Save(current with { Note = "Изменение" }, [22]));
            Require(File.ReadAllBytes(file).SequenceEqual(before) && Images(dir).Single() == store.PreviewPath(current));
            Require(!File.Exists(file + ".tmp"));
        });

        check("A locked library record blocks replacement without losing earlier history", (store, dir) =>
        {
            var a = store.Save(first, [1]);
            var b = store.Save(a with { Note = "Версия 2" }, [2]);
            var file = Directory.GetFiles(dir, "*.json").Single();
            using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                ExpectError(() => store.Save(b with { Title = "Новое название" }, [3]));
                ExpectError(() => store.Delete(b));
            }
            var history = store.History(first.Id);
            Require(history.Current.State.SameContent(b) && history.Previous.Single().State.SameContent(a));
            Require(Images(dir).Length == 2 && !File.Exists(file + ".tmp"));
        });

        check("Damaged or foreign history cannot overwrite the current version", (store, dir) =>
        {
            store.Save(first);
            var latest = store.Save(first with { Title = "Сейчас" });
            var revisions = Path.Combine(dir, "History", first.Id.ToString("N"));
            File.WriteAllText(Path.Combine(revisions, "v00000001.json"), "{");
            var foreign = store.Save(first with { Id = Guid.NewGuid() });
            File.Copy(Path.Combine(dir, $"{foreign.Id:N}.json"), Path.Combine(revisions, "v00000002.json"));
            Require(store.History(first.Id) is { Skipped: 2, Previous.Count: 0 });
            ExpectError(() => store.Restore(first.Id, 1));
            ExpectError(() => store.Restore(first.Id, 2));
            ExpectError(() => store.Restore(first.Id, 0));
            Require(store.Load().Sessions.Single(s => s.Id == first.Id).SameContent(latest));
        });

        check("Delete removes only the chosen session and its history", (store, dir) =>
        {
            var a = store.Save(first, [1]);
            var b = store.Save(first with { Id = Guid.NewGuid() }, [2]);
            store.Save(a, [3]);
            store.Save(b, [4]);
            var unrelated = Path.Combine(dir, "History", a.Id.ToString("N"), "keep.txt");
            File.WriteAllText(unrelated, "keep");
            store.Delete(a);
            Require(File.Exists(unrelated) && store.Load().Sessions.Single().Id == b.Id);
            Require(Images(dir).Length == 2 && store.History(b.Id).Previous.Count == 1);
        });
    }

    private static string[] Images(string directory) => Directory.GetFiles(directory, "*.jpg", SearchOption.AllDirectories);

    private static void ExpectError(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
        throw new Exception("Expected a storage error.");
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new Exception("Unexpected session history or selection.");
    }
}
