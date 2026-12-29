using System.IO;
using Afterstate;
using Afterstate.Core;
using static Program;

internal sealed class ModelDesktop : IWindowDesktop
{
    internal WorkArea Screen = new("Экран 1", 1920, 1040);
    internal List<AppWindow> Windows = [];
    internal Dictionary<AppWindow, WindowLayout> Positions = [];
    internal List<AppWindow> CloseRequests = [];
    internal List<SessionItem> Starts = [];
    internal List<AppWindow> Moves = [];
    internal string? ErrorTarget;
    internal bool ReturnExisting;
    internal bool AllowClose = true;
    internal bool DelayWindow;
    internal string? DelayedTarget;
    internal bool IgnorePlacement;
    internal int AppearAfterScans;
    internal Dictionary<string, string> Aliases = [];
    private int _next = 1000001;

    public WorkArea[] Screens() => [Screen, new("Экран 2", 1365, 720)];
    public AppWindow[] Scan()
    {
        if (AppearAfterScans == 0) return Windows.ToArray();
        AppearAfterScans--;
        return [];
    }
    public string? Target(SessionItem item) => Aliases.TryGetValue(item.Target, out var path) ? path : item.CanPosition ? item.Target : null;
    public WindowLayout? Read(AppWindow window) => Positions.GetValueOrDefault(window);
    public bool Activate(AppWindow window) => Windows.Contains(window);
    public bool Place(AppWindow window, WindowLayout layout)
    {
        Moves.Add(window);
        if (!IgnorePlacement) Positions[window] = layout.On(Screen);
        return true;
    }
    public bool RequestClose(AppWindow window) { CloseRequests.Add(window); return AllowClose; }

    internal AppWindow Add(SessionItem item, WindowLayout? layout = null)
    {
        int n = ++_next;
        var id = item.Kind == ItemKind.PackagedApp ? item.Target : null;
        var instance = new WindowProcess(n, n, id == null ? Target(item)! : @"C:\Demo\App.exe", id);
        var window = new AppWindow(new WindowInfo(n, n, n, n), instance);
        Windows.Add(window);
        Positions[window] = layout ?? new(Screen, 100, 120, 650, 400);
        return window;
    }

    public WindowProcess? Start(SessionItem item)
    {
        Starts.Add(item);
        if (item.Target == ErrorTarget) throw new IOException("Synthetic failure");
        if (!item.CanPosition || ReturnExisting) return null;
        var result = Add(item);
        if (DelayWindow || item.Target == DelayedTarget) Windows.Remove(result);
        return result.Process;
    }
}

internal static class WindowSessionCheck
{
    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Switch-");
        try
        {
            SessionItem App(string name)
            {
                string path = Path.Combine(temp.FullName, name + ".exe");
                File.WriteAllText(path, "never executed");
                return new(ItemKind.Application, path, name);
            }
            var editor = App("Редактор");
            var player = App("Плеер");
            var work = App("Студия");
            var manual = App("Доска");
            var link = new SessionItem(ItemKind.Link, "https://example.org/study");
            var store = new SessionStore(temp.FullName);
            var first = store.Save(new Session { Title = "Учёба", Items = [editor, player] });
            var next = store.Save(new Session { Title = "Работа", Items = [editor, work] });
            var last = store.Save(new Session { Title = "Отдых", Items = [link] });
            var model = new ModelDesktop();
            var workspace = new WindowSessions(model, 0);
            var view = new MainWindow(store, _ => { }) { Workspace = workspace };
            await view.Resume(first);
            Click(view.Confirm);
            Assert(model.Starts.Count == 0 && model.CloseRequests.Count == 0, "Default mode never takes ownership of user windows");
            model.Add(manual);
            view.ApplyPreferences(new() { ClosePrevious = true });
            await view.Resume(first);
            Click(view.Confirm);
            Assert(model.Starts.SequenceEqual([editor, player]), "Only ordinary program launches become switch candidates");
            await view.RunVersionAsync(new(1, last));
            Click(view.Confirm);
            Assert(model.CloseRequests.Count == 0, "History launch leaves the active workspace intact");
            model.ErrorTarget = work.Target;
            await view.Resume(next);
            Assert(model.Starts.Count == 3 && model.CloseRequests.Count == 0 && view.Message.Text.Contains("оставлены"),
                "A common program is reused and partial launch cannot close the old workspace");
            model.ErrorTarget = null;
            await view.RetryAsync();
            Assert(model.CloseRequests.Single().Process.Matches(player.Target) && model.Starts.Count == 4,
                "A successful retry requests closure of only the previous session's exclusive window");
            Render(view, output, "switched");
            Click(view.Confirm);
            await view.Resume(next);
            Click(view.Confirm);
            Assert(model.CloseRequests.Count == 1 && model.Starts.Count == 4, "Reopening the active session does not close or duplicate its windows");
            await view.Resume(last);
            Click(view.Confirm);
            Assert(model.CloseRequests.Count == 3 && !model.CloseRequests.Any(w => w.Process.Matches(manual.Target)),
                "Shared ownership carries to the next switch, leaving unrelated windows alone");

            async Task<(ModelDesktop Desktop, WindowSessions Workspace)> Active(SessionItem? source = null)
            {
                var fake = new ModelDesktop();
                var owner = new WindowSessions(fake, 0);
                var run = owner.Begin(true);
                source ??= editor;
                run.Open(source);
                await run.FinishAsync(first, [source], true, CancellationToken.None);
                return (fake, owner);
            }

            Task<string> Switch(WindowSessions owner) => owner.Begin(true).FinishAsync(last, last.Items, true, CancellationToken.None);
            var (fake, owner) = await Active();
            fake.Add(editor);
            await Switch(owner);
            Assert(fake.CloseRequests.Count == 0, "A second window of the same application blocks an ambiguous close");
            var layout = new WindowLayout(fake.Screen, 0, 0, 900, 600);
            var configured = editor with { Layout = layout };
            bool refused = false;
            try { owner.Begin(false).Reuse(configured); }
            catch (InvalidOperationException) { refused = true; }
            var ambiguous = owner.Capture([editor]).Single();
            Assert(refused && ambiguous.Layout == null && ambiguous.Error != null && fake.Moves.Count == 0,
                "Neither capture nor placement guesses between two identical windows");

            (fake, owner) = await Active();
            var old = fake.Windows.Single();
            fake.Windows[0] = old with { Process = old.Process with { Created = old.Process.Created + 1 } };
            await Switch(owner);
            Assert(fake.CloseRequests.Count == 0, "A recycled handle and process id with a new creation time are ignored");
            (fake, owner) = await Active();
            await owner.Begin(true).FinishAsync(last, last.Items, true, new CancellationToken(true));
            Assert(fake.CloseRequests.Count == 0, "Cancellation keeps previous windows");
            owner.Forget();
            await Switch(owner);
            Assert(fake.CloseRequests.Count == 0, "Disabling automatic close forgets all candidates");
            (fake, owner) = await Active();
            fake.AllowClose = false;
            string detail = await Switch(owner);
            Assert(fake.CloseRequests.Count == 1 && detail.Contains("Оставлено"), "A failed close request is reported once without force");
            (fake, owner) = await Active();
            fake.DelayWindow = true;
            var missing = owner.Begin(true);
            missing.Open(work);
            await missing.FinishAsync(next, [work], true, CancellationToken.None);
            Assert(fake.CloseRequests.Count == 0, "An application that has no visible window yet cannot displace the previous session");
            (fake, owner) = await Active();
            var doc = new SessionItem(ItemKind.File, @"C:\Demo\Notes.txt");
            fake.Aliases[doc.Target] = editor.Target;
            await owner.Begin(true).FinishAsync(last with { Items = [doc] }, [doc], true, CancellationToken.None);
            Assert(fake.CloseRequests.Count == 0, "A document associated with a previously opened editor protects the editor");
            (fake, owner) = await Active(App("chrome"));
            await Switch(owner);
            Assert(fake.CloseRequests.Count == 0, "Opening a link protects the previous browser window");
            (fake, owner) = await Active(App("chrome"));
            var oldUrl = new SessionItem(ItemKind.File, Path.Combine(temp.FullName, "study.url"));
            File.WriteAllText(oldUrl.Target, "[InternetShortcut]\nURL=" + link.Target);
            var browser = owner.Begin(true);
            var resolved = (await new SessionRunner(browser.Open).RunAsync([oldUrl])).Single();
            await browser.FinishAsync(last with { Items = [oldUrl] }, [resolved.Resolved], resolved.Success, CancellationToken.None);
            Assert(resolved.Resolved.Kind == ItemKind.Link && fake.CloseRequests.Count == 0,
                "A legacy URL file protects the browser that handles the resolved web page");
            (fake, owner) = await Active(App("steam"));
            var game = new SessionItem(ItemKind.SteamGame, "440");
            await owner.Begin(true).FinishAsync(last with { Items = [game] }, [game], true, CancellationToken.None);
            Assert(fake.CloseRequests.Count == 0, "Opening a Steam game keeps the Steam client running");
            (fake, owner) = await Active();
            await owner.Begin(true).FinishAsync(next, [link], true, CancellationToken.None);
            Assert(fake.CloseRequests.Count == 0, "A shared application deselected for one run is protected");

            fake = new ModelDesktop { ReturnExisting = true };
            fake.Add(editor);
            owner = new WindowSessions(fake, 0);
            var batch = owner.Begin(true);
            batch.Open(editor);
            await batch.FinishAsync(first, [editor], true, CancellationToken.None);
            await Switch(owner);
            Assert(fake.CloseRequests.Count == 0, "A shell request handed to an existing process does not transfer ownership");
            batch = owner.Begin(false);
            Assert(batch.Reuse(configured), "A saved position can target a single existing window");
            await batch.FinishAsync(first, [configured], true, CancellationToken.None);
            Assert(fake.Positions.Values.Single() == layout, "An existing unambiguous window receives the requested bounds");

            (fake, owner) = await Active();
            fake.IgnorePlacement = true;
            batch = owner.Begin(true);
            var stubborn = work with { Layout = layout };
            batch.Open(stubborn);
            detail = await batch.FinishAsync(next, [stubborn], true, CancellationToken.None);
            Assert(batch.PlacementFailed && detail.Contains(work.Name) && !detail.Contains("Окон расставлено") &&
                fake.CloseRequests.Count == 0, "A program ignoring placement is named and previous windows stay open");

            fake = new ModelDesktop { Screen = new("Основной", 1365, 720), AppearAfterScans = 2 };
            owner = new WindowSessions(fake, 2);
            batch = owner.Begin(false);
            batch.Open(configured);
            detail = await batch.FinishAsync(first, [configured], true, CancellationToken.None);
            Assert(!batch.PlacementFailed && detail.Contains("Окон расставлено") &&
                fake.Positions.Values.Single() == layout.On(fake.Screen), "A slow window falls back to the resized primary display");
            fake.Screen = layout.Area;
            batch = owner.Begin(false);
            await batch.FinishAsync(first, [configured], true, CancellationToken.None);
            Assert(fake.Positions.Values.Single() == layout && !batch.PlacementFailed, "Reconnecting the saved monitor restores the original coordinates");

            var slow = App("IDE");
            var archive = new SessionItem(ItemKind.File, Path.Combine(temp.FullName, "archive.zip"));
            File.WriteAllText(archive.Target, "test fixture");
            var sessionA = store.Save(new Session { Title = "A", Items = [editor, slow, player] });
            var sessionB = store.Save(new Session { Title = "B", Items = [editor, player, archive] });
            fake = new ModelDesktop { DelayedTarget = slow.Target };
            view = new MainWindow(store, _ => throw new Exception("Unexpected real launch"))
                { Workspace = new WindowSessions(fake, 0) };
            view.ApplyPreferences(new() { ClosePrevious = true });
            await view.LaunchFromTrayAsync(sessionA.Id);
            // The IDE is still loading when the first queue finishes. Its window appears afterwards.
            var ide = fake.Positions.Keys.Single(w => w.Process.Matches(slow.Target));
            fake.Windows.Add(ide);
            await view.LaunchFromTrayAsync(sessionB.Id);
            Assert(fake.CloseRequests.SequenceEqual([ide]) && fake.Starts.SequenceEqual([editor, slow, player, archive]) &&
                !view.IsVisible, "A late IDE window closes on the next tray launch without relaunching the two shared apps");

            async Task<(ModelDesktop Desktop, WindowSessions Workspace, AppWindow Late)> Loading()
            {
                var system = new ModelDesktop { DelayedTarget = slow.Target };
                var sessions = new WindowSessions(system, 0);
                var run = sessions.Begin(true);
                run.Open(slow);
                run.Open(player);
                await run.FinishAsync(sessionA, [slow, player], true, CancellationToken.None);
                return (system, sessions, system.Positions.Keys.Single(w => w.Process.Matches(slow.Target)));
            }

            var (delayed, sessions, late) = await Loading();
            delayed.Windows.Add(late with { Process = late.Process with { Created = late.Process.Created + 1 } });
            detail = await Switch(sessions);
            Assert(delayed.CloseRequests.Single().Process.Matches(player.Target) && detail.Contains(slow.Name),
                "A reused PID cannot claim the late window, and the other original program is still tracked");
            (delayed, sessions, late) = await Loading();
            delayed.Windows.Add(late);
            delayed.Add(slow);
            await Switch(sessions);
            Assert(delayed.CloseRequests.Single().Process.Matches(player.Target), "Two late windows are never guessed between");
            (delayed, sessions, late) = await Loading();
            delayed.Windows.Add(late);
            sessions.Forget();
            await Switch(sessions);
            Assert(delayed.CloseRequests.Count == 0, "Disabling automatic close forgets pending processes too");
            (delayed, sessions, late) = await Loading();
            await sessions.Begin(true).FinishAsync(sessionB with { Items = [slow, archive] }, [slow, archive], true, CancellationToken.None);
            Assert(delayed.CloseRequests.Single().Process.Matches(player.Target),
                "A shared background app with no visible window does not block the switch to a ZIP file");
            (delayed, sessions, late) = await Loading();
            await sessions.Begin(true).FinishAsync(sessionB with { Items = [slow] }, [slow], true, CancellationToken.None);
            Assert(delayed.CloseRequests.Count == 0, "An entirely unconfirmed destination never displaces the previous session");
            (delayed, sessions, late) = await Loading();
            delayed.Windows.Add(late);
            var shared = sessions.Begin(true);
            Assert(shared.Reuse(slow), "A late window shared with the next session is reused");
            await shared.FinishAsync(next, [slow], true, CancellationToken.None);
            delayed.Windows.Remove(late);
            delayed.Windows.Add(late with { Handle = new WindowInfo(12, 12, 12, 12) });
            await Switch(sessions);
            Assert(delayed.CloseRequests.All(w => w.Process != late.Process), "A bound window cannot be silently replaced by another handle");

            fake = new ModelDesktop { AllowClose = false };
            view = new MainWindow(store, _ => throw new Exception("Unexpected real launch"))
                { Workspace = new WindowSessions(fake, 0) };
            view.ApplyPreferences(new() { ClosePrevious = true });
            await view.LaunchFromTrayAsync(sessionA.Id);
            await view.LaunchFromTrayAsync(sessionB.Id);
            Assert(!view.IsVisible && view.HasReport && view.Message.Text.Contains(slow.Name) &&
                view.Message.Text.Contains("не удалось отправить"), "A blocked close leaves a named diagnostic in the tray report");
        }
        finally { temp.Delete(true); }
    }
}
