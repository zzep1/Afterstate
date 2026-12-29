using System.IO;
using System.Windows;
using Afterstate;
using Afterstate.Core;
using static Program;
using Forms = System.Windows.Forms;

internal static class TrayMenuCheck
{
    internal static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Tray-");
        try
        {
            var store = new SessionStore(temp.FullName);
            var opened = new List<string>();
            var view = new MainWindow(store, item => opened.Add(item.Target));
            using var menu = new TrayMenu(view);
            Forms.ToolStripMenuItem[] Entries() => menu.Items.OfType<Forms.ToolStripMenuItem>()
                .Where(item => item.Tag is Guid).ToArray();
            menu.Rebuild();
            Assert(Entries().Length == 0 && menu.Items.Cast<Forms.ToolStripItem>()
                .Any(item => item.Text == "Нет сохранённых сессий" && !item.Enabled), "Empty library has no tray launch actions");

            var link = new SessionItem(ItemKind.Link, "https://example.org/study");
            var other = new SessionItem(ItemKind.Link, "https://example.org/work");
            var study = store.Save(new Session { Title = "R&D", Category = "Курс", Items = [link, other] });
            var work = store.Save(new Session { Title = study.Title, Category = study.Category, Items = [other] });
            view.Reload();
            view.Query.Text = "Нет совпадений";
            menu.Rebuild();
            var entries = Entries();
            Assert(entries.Length == 2 && entries.All(i => i.Text!.StartsWith("R&&D")) &&
                entries[0].Text != entries[1].Text, "Tray ignores library filters and distinguishes identical titles and ampersands");
            entries.Single(i => Equals(i.Tag, study.Id)).PerformClick();
            await UntilIdle(view);
            Assert(!view.IsVisible && view.Overlay.Visibility == Visibility.Collapsed &&
                opened.SequenceEqual([link.Target, other.Target]) && store.Load().Sessions.First().Id == study.Id &&
                store.Load().Sessions.First().LastOpened != null && view.Query.Text == "Нет совпадений",
                "Tray click resumes the correct session in order without revealing the window or leaving a dialog");

            var renamed = store.Save(work with { Title = "Работа", Modified = DateTimeOffset.UtcNow });
            view.Reload();
            menu.Rebuild();
            var stale = Entries().Single(i => Equals(i.Tag, work.Id));
            Assert(stale.Text!.Contains("Работа"), "Tray reflects renames on the next opening");
            store.Delete(renamed);
            view.Reload();
            stale.PerformClick();
            await UntilIdle(view);
            menu.Rebuild();
            Assert(Entries().Length == 1 && opened.Count == 2, "A removed session is neither listed nor runnable through a stale menu item");

            var slow = store.Save(new Session { Title = "С паузой", Items = [link with { DelaySeconds = 60 }] });
            view.Reload();
            var launch = view.LaunchFromTrayAsync(slow.Id);
            await view.LaunchFromTrayAsync(study.Id);
            menu.Rebuild();
            Assert(Entries().Length == 0 && view.Launching, "Only one queue can run at a time");
            menu.Items.Cast<Forms.ToolStripItem>().Single(i => i.Text == "Остановить запуск").PerformClick();
            await launch.WaitAsync(TimeSpan.FromSeconds(4));
            Assert(!view.Launching && !view.IsVisible && opened.Count == 2 && !view.HasReport,
                "Tray stop interrupts a delay immediately without opening the window");

            var bad = store.Save(new Session { Title = "Нет файла", Items = [new(ItemKind.File, Path.Combine(temp.FullName, "gone.txt")), link] });
            view.Reload();
            await view.LaunchFromTrayAsync(bad.Id);
            menu.Rebuild();
            Assert(!view.IsVisible && view.HasReport && view.Failures.Items.Count == 1 &&
                view.Retry.Visibility == Visibility.Visible && menu.Items[0].Text == "Открыть отчёт" && opened.Count == 3,
                "Background errors remain available for repair and successful items still run");
            await view.LaunchFromTrayAsync(study.Id);
            Assert(!view.HasReport && opened.Count == 5 && !view.IsVisible, "A hidden report does not block the next tray launch");

            var draft = view.StartEdit();
            draft.TitleField.Text = "Черновик";
            menu.Rebuild();
            await view.LaunchFromTrayAsync(study.Id);
            Assert(Entries().Length == 0 && view.EditorSlot.Content == draft && draft.Changed &&
                opened.Count == 5 && !view.IsVisible, "A hidden draft cannot be overwritten by a tray command");
            view.FinishEdit(false);
            view.Dialog("Подтверждение", "Сохранить?", "Да", () => { });
            await view.LaunchFromTrayAsync(study.Id);
            Assert(view.DialogTitle.Text == "Подтверждение" && opened.Count == 5, "A pending confirmation survives stale menu clicks");
            Click(view.Cancel);

            for (int i = 1; i <= 8; i++)
                store.Save(new Session { Title = $"Проект {i}", Items = [link] });
            view.Reload();
            menu.Rebuild();
            var all = menu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.HasDropDownItems);
            Assert(Entries().Length == 5 && all.DropDownItems.Count == store.Load().Sessions.Count,
                "Five recent entries and the complete library are available in the tray");
            all.DropDownItems.Cast<Forms.ToolStripItem>().Single(i => Equals(i.Tag, study.Id)).PerformClick();
            await UntilIdle(view);
            Assert(opened.Count == 7 && !view.IsVisible, "Selecting a session from the full list launches in the background");
        }
        finally { temp.Delete(true); }
    }

    private static async Task UntilIdle(MainWindow view)
    {
        var timeout = Environment.TickCount64 + 5000;
        while (view.Launching)
        {
            if (Environment.TickCount64 >= timeout) throw new TimeoutException("Tray launch did not finish");
            await Task.Delay(20);
        }
    }
}
