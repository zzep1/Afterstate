using System.IO;
using System.Windows;
using System.Windows.Controls;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class LaunchCheck
{
    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Launch-");
        try
        {
            var store = new SessionStore(temp.FullName);
            var opened = new List<string>();
            var view = new MainWindow(store, item => opened.Add(item.Target));

            var example = new Session
            {
                Title = "Подготовка к зачёту",
                Items =
                [
                    new(ItemKind.PackagedApp, "OpenAI.Codex_2p2nqsd0c76g0!App", "ChatGPT") { FocusIfOpen = true },
                    new(ItemKind.Folder, @"C:\Учёба\История"),
                    new(ItemKind.File, @"C:\Учёба\История\Конспект.docx") { DelaySeconds = 2 },
                    new(ItemKind.Link, "https://example.org/study"),
                    new(ItemKind.Application, @"C:\Demo\Editor.exe")
                ]
            };
            var panel = view.Configure(example);
            panel.Rows[1].Selected = false;
            Render(view, output, "launch");
            Render(view, output, "launch-small", 810, 560);
            Assert(!panel.Changed && panel.LaunchButton.IsEnabled, "One-time selection never edits the library");
            panel.SelectAll(false);
            await panel.SubmitAsync(true);
            Assert(!panel.LaunchButton.IsEnabled && panel.Error.Visibility == Visibility.Visible &&
                store.Load().Sessions.Count == 0, "Empty selection rejected");
            panel.Rows[0].Delay = "61";
            await panel.SubmitAsync(false);
            Assert(panel.Error.Visibility == Visibility.Visible && !opened.Any(), "Bad delays cannot be saved");
            panel.Back();
            Click(view.Confirm);

            SessionItem Document(string name)
            {
                var path = Path.Combine(temp.FullName, name);
                File.WriteAllText(path, "demo");
                return SessionItem.FromPath(path);
            }

            var first = Document("Первая.txt");
            var second = Document("Вторая.txt");
            var missing = Document("Перемещена.txt");
            var folder = SessionItem.FromPath(temp.FullName);
            var moved = Path.Combine(temp.FullName, "Новый путь.txt");
            var study = store.Save(new Session
            {
                Title = "Учёба", Note = "Глава 4", Items = [first, missing, second, folder]
            }, [1, 2]);
            File.Move(missing.Target, moved);
            panel = view.Configure(study);
            panel.Move(2, 0);
            panel.Rows[3].Selected = false;
            panel.Rows[3].Delay = "2";
            await panel.SubmitAsync(true);
            Assert(opened.SequenceEqual([second.Target, first.Target]) &&
                view.Retry.Visibility == Visibility.Visible, "Both documents opened in order and the folder stayed closed");
            var saved = store.Load().Sessions.Single();
            Assert(saved.Items.SequenceEqual([second, first, missing, folder with { DelaySeconds = 2 }]) &&
                saved.LastOpened != null && saved.Preview == study.Preview, "Full session, order and delay survive partial launch");
            var error = view.Failures.Items.Cast<OpenResult>().Single();
            view.Repair(error, first);
            Assert(view.ReportDetails.Visibility == Visibility.Visible && store.Load().Sessions.Single().Items[2] == missing, "Repair refuses a duplicate");
            view.Repair(error, SessionItem.FromPath(moved));
            Assert(opened.Count == 2, "Fixing a path does not start anything");
            await view.RetryAsync();
            Assert(opened.SequenceEqual([second.Target, first.Target, moved]) && view.Retry.Visibility == Visibility.Collapsed,
                "Retry dispatches only the repaired file");
            saved = store.Load().Sessions.Single();
            Assert(saved.Items[2].Target == moved && saved.Items.Length == 4 && saved.Note == study.Note &&
                saved.Preview == study.Preview, "Repaired file, full composition, note and preview survive restart");
            Click(view.Confirm);

            var program = new SessionItem(ItemKind.Application, Path.Combine(temp.FullName, "missing.exe"));
            var demo = example.Items[0] with { FocusIfOpen = false };
            view.InstalledPrograms = () => [demo];
            var work = store.Save(saved with { Items = [program, first] });
            await view.Resume(work);
            var failure = view.Failures.Items.Cast<OpenResult>().Single();
            var load = view.PickReplacementAsync(failure);
            var editor = (SessionEditor)view.EditorSlot.Content;
            editor.Back();
            await load;
            Assert(view.Failures.Items.Cast<OpenResult>().Single() == failure, "Cancelled program repair restores the original error");
            load = view.PickReplacementAsync(failure);
            editor = (SessionEditor)view.EditorSlot.Content;
            editor.PickProgram(demo);
            await load;
            await view.RetryAsync();
            Assert(opened.Skip(3).SequenceEqual([first.Target, demo.Target]) &&
                store.Load().Sessions.Single().Items.SequenceEqual([demo, first]), "Program repair does not open successful documents twice");
            Click(view.Confirm);

            var duplicate = store.Save(work with { Items = [demo, program] });
            await view.Resume(duplicate);
            var oldPath = new SessionItem(ItemKind.Application,
                @"C:\Program Files\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0\ChatGPT.exe");
            view.Repair(view.Failures.Items.Cast<OpenResult>().Single(), oldPath);
            Assert(view.ReportDetails.Visibility == Visibility.Visible && store.Load().Sessions.Single().Items[1] == program,
                "A successful app cannot be selected as its own legacy alias during repair");
            Click(view.Confirm);

            panel = view.Configure(store.Save(work with { Items = [demo, first] }));
            panel.Rows[0].FocusIfOpen = true;
            panel.Move(0, 1);
            await panel.SubmitAsync(false);
            Assert(opened.Count == 6 && store.Load().Sessions.Single().Items[1].FocusIfOpen, "Save focus and order without opening");
            var launch = view.Resume(work with { Items = [first with { DelaySeconds = 60 }, second] });
            Click(view.Confirm);
            await launch.WaitAsync(TimeSpan.FromSeconds(4));
            Assert(view.Message.Text.Contains("остановлен") && opened.Count == 6 && view.Confirm.IsEnabled,
                "Stop interrupts a long wait and returns to a usable dialog");
        }
        finally { temp.Delete(true); }
    }
}
