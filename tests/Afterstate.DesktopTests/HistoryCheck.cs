using System.IO;
using System.Windows;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class HistoryCheck
{
    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-History-");
        try
        {
            var store = new SessionStore(temp.FullName);
            var app = new SessionItem(ItemKind.PackagedApp, "Example.Desktop_1234567890abc!Main", "Доска")
                { FromQuickSave = true };
            var file = new SessionItem(ItemKind.File, @"C:\Учёба\План.docx");
            var link = new SessionItem(ItemKind.Link, "https://example.org/study");
            var first = store.Save(new Session
            {
                Title = "Учебный проект", Category = "Учёба", Note = "Открыть задачи", Items = [link],
                Modified = DateTimeOffset.UtcNow.AddDays(-4)
            });
            var opened = new List<SessionItem>();
            var view = new MainWindow(store, opened.Add);
            view.ShowHistory(first);
            var page = (HistoryPanel)view.EditorSlot.Content;
            Assert(page.Versions.Items.Count == 1 && !page.ClearButton.IsEnabled &&
                page.RestoreButton.Visibility == Visibility.Collapsed, "History starts at version one and cannot restore itself");
            Render(view, output, "history-first", 810, 560);
            view.FinishEdit(false);

            using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Afterstate;component/Assets/Lake1.jpg")).Stream;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var second = store.Save(first with
            {
                Items = [app, file, link], Note = "Согласовать план и добавить источники",
                Modified = DateTimeOffset.UtcNow.AddDays(-2)
            }, buffer.ToArray());
            var third = store.Save(second with
            {
                Items = [link, app with { DelaySeconds = 2 }], Note = "Повторить вопросы 12–18", Preview = null,
                Modified = DateTimeOffset.UtcNow.AddDays(-1)
            });
            var latest = store.Save(third with
            {
                Title = "Подготовка к зачёту", Items = [app, link], Note = "Проверить главу 4",
                Modified = DateTimeOffset.UtcNow
            });
            await view.Resume(latest);
            Click(view.Confirm);
            Assert(store.History(first.Id).Previous.Count == 3, "Continuing a session never creates a revision");
            opened.Clear();
            view = new MainWindow(store, opened.Add);
            view.ShowHistory(latest);
            page = (HistoryPanel)view.EditorSlot.Content;
            page.Versions.SelectedIndex = 2;
            Render(view, output, "history");
            Render(view, output, "history-small", 810, 560);
            Assert(page.Note.Text == second.Note && page.Heading.Text == second.Title && page.Cover.Visibility == Visibility.Visible &&
                page.Rows.Items.Count == 3 && page.RestoreButton.Visibility == Visibility.Visible,
                "Version two displays its original note, cover and contents after three changes");
            var fileName = Path.Combine(temp.FullName, $"{latest.Id:N}.json");
            var before = File.ReadAllBytes(fileName);
            await page.RunAsync();
            Assert(opened.SequenceEqual([app, link]) && view.Failures.Items.Cast<OpenResult>().Single() is { CanRepair: false } &&
                view.DialogTitle.Text.Contains("Версия 2"), "A historical launch opens only this version and cannot modify paths");
            await view.RetryAsync();
            Click(view.Confirm);
            Assert(opened.Count == 2 && before.SequenceEqual(File.ReadAllBytes(fileName)) && page.Versions.SelectedIndex == 2,
                "Historical launch and retry leave the entire current JSON unchanged");
            Click(page.RestoreButton);
            Click(view.Cancel);
            Assert(before.SequenceEqual(File.ReadAllBytes(fileName)), "Cancel restore keeps the latest session");
            Click(page.RestoreButton);
            Click(view.Confirm);
            var restored = store.History(first.Id);
            Assert(restored.Current.Number == 5 && restored.Current.State.Items.SequenceEqual(second.Items) &&
                restored.Current.State.Note == second.Note && restored.Previous.First().State.SameContent(latest) &&
                File.ReadAllBytes(store.PreviewPath(restored.Current.State)!).SequenceEqual(buffer.ToArray()),
                "Confirmed restore keeps the latest in history and recovers the archived cover");
            var other = new MainWindow(store, opened.Add);
            var editor = other.StartEdit(restored.Current.State);
            Click(editor.RemovePicture);
            Assert(editor.ArchivedCoverHint.Visibility == Visibility.Visible && editor.Changed,
                "Removing a cover explains that previous versions can still contain the image");
            editor.Back();
            Click(other.Confirm);
            Assert(store.History(first.Id).Current.Number == 5 && File.Exists(store.PreviewPath(restored.Current.State)),
                "Discarding a cover removal keeps the image and does not add a revision");
            page.Versions.SelectedIndex = 1;
            Click(page.RestoreButton);
            Click(view.Confirm);
            Assert(store.Load().Sessions.Single().SameContent(latest) && page.Cover.Visibility == Visibility.Collapsed,
                "Restoring the previous latest recovers its composition without an unrelated cover");
            Click(page.ClearButton);
            Click(view.Cancel);
            Assert(page.Versions.Items.Count == 6, "Cancelling clear keeps all prior versions");
            Click(page.ClearButton);
            Click(view.Confirm);
            Assert(page.Versions.Items.Count == 1 && !page.ClearButton.IsEnabled && store.Load().Sessions.Single().SameContent(latest),
                "Clear removes only the archive after confirmation");

            view.OpenPrograms = () => ([app], []);
            Click(page.RefreshButton);
            Assert(view.EditorSlot.Content is QuickSavePanel quick && quick.Target?.Id == latest.Id,
                "Update from the timeline targets the chosen session");

            var damaged = store.Save(latest with { Note = "Последняя проверка" });
            editor = other.StartEdit(damaged);
            File.WriteAllText(fileName, "{");
            Click(editor.DeleteButton);
            Click(other.Confirm);
            Assert(editor.Error.Visibility == Visibility.Visible && File.ReadAllText(fileName) == "{" &&
                Directory.EnumerateFiles(Path.Combine(temp.FullName, "History", first.Id.ToString("N")), "*.json").Any(),
                "If the current record becomes unreadable during editing, delete keeps it and its archive");
        }
        finally { temp.Delete(true); }
    }
}
