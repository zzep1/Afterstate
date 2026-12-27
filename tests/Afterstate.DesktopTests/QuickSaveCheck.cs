using System.IO;
using System.Windows;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class QuickSaveCheck
{
    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Quick-");
        try
        {
            var store = new SessionStore(temp.FullName);
            var app = new SessionItem(ItemKind.Application, @"C:\Tools\Editor.exe", "Редактор");
            var second = new SessionItem(ItemKind.PackagedApp, "Example.Desktop_1234567890abc!Main", "Доска");
            var added = new SessionItem(ItemKind.Application, @"C:\Tools\Studio.exe", "Студия");
            var manual = new SessionItem(ItemKind.Application, @"C:\Tools\Reader.exe", "Читалка");
            var link = new SessionItem(ItemKind.Link, "https://example.org/study");
            var file = new SessionItem(ItemKind.File, @"C:\Учёба\План.docx");
            var opened = new List<SessionItem>();
            var view = new MainWindow(store, opened.Add) { OpenPrograms = () => ([second, app, second], []) };
            await view.QuickSaveAsync();
            var panel = (QuickSavePanel)view.EditorSlot.Content!;
            Assert(panel.Rows.Count == 2 && panel.Target == null && !panel.Changed && panel.SaveButton.IsEnabled,
                "Empty library can review open apps without saving or creating duplicates");
            panel.NewTitle.Text = "";
            panel.Save();
            Assert(panel.Error.Visibility == Visibility.Visible && store.Load().Sessions.Count == 0,
                "Quick save validates the draft title");
            panel.NewTitle.Text = "Учебный проект";
            panel.Note.Text = "Проверить главу 4";
            Click(panel.SelectButton);
            Assert(!panel.SaveButton.IsEnabled, "An empty quick save cannot replace a session");
            Click(panel.SelectButton);
            Render(view, output, "quick-new", 810, 560);
            panel.Save();
            var created = store.Load().Sessions.Single();
            Assert(created.Items.All(item => item.FromQuickSave) && created.Items.Length == 2 &&
                created.Preview == null && created.Note == "Проверить главу 4", "New quick session contains only reviewed programs and no screenshot");

            var pinned = store.Save(created with
            {
                Items = [manual, second with { FromQuickSave = true, FocusIfOpen = true, DelaySeconds = 5 },
                    file, app with { FromQuickSave = true }, link],
                Category = "Учёба"
            }, [12]);
            store.Save(created with { Id = Guid.NewGuid(), Title = "Домашняя студия", Modified = DateTimeOffset.UtcNow.AddDays(-1) });
            store.Save(created with { Id = Guid.NewGuid(), Title = "Личные заметки", Modified = DateTimeOffset.UtcNow.AddDays(-2) });
            view = new MainWindow(store, opened.Add) { OpenPrograms = () => ([added, manual, second], []) };
            await view.QuickSaveAsync();
            panel = (QuickSavePanel)view.EditorSlot.Content!;
            panel.NewTitle.Text = "Черновик";
            panel.Note.Text = "Для новой сессии";
            panel.Filter.Text = "гЛаВу 4";
            Assert(panel.Destinations.Items.Count == 3, "Quick target search includes notes");
            panel.Filter.Text = "учебный";
            panel.Destinations.SelectedIndex = 0;
            panel.Filter.Clear();
            Assert(panel.Target?.Id == pinned.Id && panel.Note.Text == pinned.Note && panel.Rows.Count == 3 &&
                panel.Manual.Items.Count == 3 && panel.Rows.All(row => row.Item.Target != manual.Target),
                "Existing manual programs, files and links are protected from the window selection");
            panel.Note.Text = "Сверить список литературы";
            var closed = panel.Rows.Single(row => !row.Open);
            Assert(closed.Item.Target == app.Target && !closed.Selected, "A previously captured but closed program is visible");
            closed.Selected = true;
            Click(panel.NewTarget);
            Assert(panel.Note.Text == "Для новой сессии" && panel.NewTitle.Text == "Черновик", "Switching targets preserves the new-session draft");
            panel.Destinations.SelectedIndex = 0;
            Assert(panel.Rows.Single(row => !row.Open).Selected && panel.Note.Text == "Сверить список литературы",
                "Switching back preserves selections and note per target");
            panel.Rows.Single(row => !row.Open).Selected = false;
            Render(view, output, "quick");
            Render(view, output, "quick-small", 810, 560);
            panel.Save();
            Assert(view.Overlay.Visibility == Visibility.Visible && view.Message.Text.Contains(app.Name), "Removal requires explicit review");
            Click(view.Cancel);
            Assert(store.History(pinned.Id).Current.State.SameContent(pinned), "Cancelling review keeps the full original session");
            panel.Save();
            Click(view.Confirm);
            var updated = store.History(pinned.Id).Current.State;
            Assert(updated.Items.SequenceEqual([manual, pinned.Items[1], file, link, added with { FromQuickSave = true }]) &&
                updated.Note == "Сверить список литературы" && updated.Preview == pinned.Preview && updated.Category == "Учёба",
                "Refresh persists new programs, order, delay, focus, manual rows and preview");
            var editor = view.StartEdit(updated);
            editor.Pin(updated.Items.Last());
            editor.Save();
            updated = store.History(pinned.Id).Current.State;
            Assert(!updated.Items.Last().FromQuickSave && QuickSave.Merge(updated.Items, []).Contains(added),
                "Pinning a captured app protects it from the next refresh");

            view.OpenPrograms = () => throw new UnauthorizedAccessException("Test");
            await view.QuickSaveAsync(updated);
            panel = (QuickSavePanel)view.EditorSlot.Content!;
            panel.Save();
            Assert(!panel.SaveButton.IsEnabled && panel.Error.Visibility == Visibility.Visible &&
                store.History(pinned.Id).Current.State.SameContent(updated), "An unavailable desktop cannot silently erase captured programs");
            view.OpenPrograms = () => ([second, added], []);
            await panel.ScanAsync();
            int historyCount = store.History(pinned.Id).Previous.Count;
            panel.Save();
            Assert(store.History(pinned.Id).Previous.Count == historyCount && view.EditorSlot.Content == null,
                "Retrying program discovery and saving an unchanged target adds no extra history");

            var legacy = new SessionItem(ItemKind.Application,
                @"C:\Program Files\WindowsApps\Example.Desktop_1.2.3.4_x64__1234567890abc\Launcher.exe");
            var oldSession = store.Save(new Session { Title = "Сессия 0.1", Items = [legacy] });
            view = new MainWindow(store, opened.Add) { OpenPrograms = () => ([second], [second]) };
            await view.QuickSaveAsync(oldSession);
            panel = (QuickSavePanel)view.EditorSlot.Content!;
            Assert(panel.Rows.Count == 0 && panel.Manual.Items.Count == 1,
                "A resolved legacy WindowsApps path prevents adding the same packaged program twice");
            var sibling = second with { Target = "Example.Desktop_1234567890abc!Tools" };
            view.OpenPrograms = () => ([second], [second, sibling]);
            await panel.ScanAsync();
            Assert(panel.Rows.Single().Item == second && panel.Manual.Items.Count == 1,
                "An ambiguous old WindowsApps path does not hide another application in its package");
            panel.Back();

            using var release = new ManualResetEventSlim();
            view.OpenPrograms = () => { release.Wait(TimeSpan.FromSeconds(4)); return ([second], []); };
            var slow = view.QuickSaveAsync();
            panel = (QuickSavePanel)view.EditorSlot.Content!;
            panel.Back();
            var draft = view.StartEdit();
            draft.TitleField.Text = "Не потерять";
            release.Set();
            await slow;
            await view.QuickSaveAsync();
            Assert(view.EditorSlot.Content == draft && draft.TitleField.Text == "Не потерять" && opened.Count == 0,
                "A late scan and a repeated shortcut never replace an active edit or launch anything");
        }
        finally { temp.Delete(true); }
    }
}
