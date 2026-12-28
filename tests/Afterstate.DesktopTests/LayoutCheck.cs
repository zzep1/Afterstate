using System.IO;
using System.Windows;
using System.Windows.Controls;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class LayoutCheck
{
    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Layout-");
        try
        {
            var store = new SessionStore(temp.FullName);
            var desktop = new ModelDesktop();
            var view = new MainWindow(store, _ => { }) { Workspace = new WindowSessions(desktop, 0) };
            var editor = new SessionItem(ItemKind.Application, @"C:\Demo\Editor.exe", "Редактор");
            var chrome = new SessionItem(ItemKind.Application, @"C:\Demo\Chrome.exe", "Google Chrome");
            var player = new SessionItem(ItemKind.PackagedApp, "Example.Desktop_1234567890abc!Main", "Плеер");
            var document = new SessionItem(ItemKind.File, @"C:\Учёба\План.docx");
            var first = store.Save(new Session { Title = "Подготовка к зачёту", Items = [editor, chrome, document, player] });
            var left = new WindowLayout(desktop.Screen, 0, 0, 960, 1040);
            var right = left with { X = 960 };
            var launch = view.Configure(first);
            Click(launch.LayoutButton);
            var detail = (LayoutPanel)view.DetailSlot.Content!;
            Assert(detail.Programs.Items.Count == 3 && !detail.Changed, "Only applications and shortcuts have layout controls");
            Click(detail.LeftButton);
            detail.Programs.SelectedIndex = 1;
            Click(detail.RightButton);
            detail.Programs.SelectedIndex = 0;
            Render(view, output, "layout");
            Render(view, output, "layout-small", 810, 560);
            Assert(detail.WidthField.Text == "960" && detail.XField.Text == "0" && detail.Changed && !launch.Changed,
                "Half-screen presets remain in the layout draft until accepted");
            detail.WidthField.Text = "5000";
            detail.Accept();
            Assert(!detail.DoneButton.IsEnabled && view.DetailSlot.Content == detail &&
                detail.Notice.Visibility == Visibility.Visible, "Out-of-bounds inputs cannot reach the session");
            detail.WidthField.Text = "800";
            detail.HeightField.Text = "600";
            detail.XField.Text = "123";
            detail.YField.Text = "234";
            detail.Programs.SelectedIndex = 2;
            Click((Button)detail.Screens.Children[1]);
            Click(detail.MaxButton);
            detail.Accept();
            var exact = new WindowLayout(desktop.Screen, 123, 234, 800, 600);
            Assert(launch.Rows[0].Item.Layout == exact && launch.Rows[1].Item.Layout == right &&
                launch.Rows[2].Item.Layout == null && launch.Rows[3].Item.Layout is { Maximized: true, Area.Width: 1365 } &&
                launch.Changed && store.History(first.Id).Previous.Count == 0,
                "Exact pixels, preset and a second monitor are attached to the correct rows without writing early");
            launch.Move(0, 1);
            await launch.SubmitAsync(false);
            var saved = store.Load().Sessions.Single();
            Assert(saved.Items[0].Target == chrome.Target && saved.Items[0].Layout == right && saved.Items[1].Layout == exact &&
                store.History(first.Id).Previous.Count == 1, "Saved layouts follow their programs through reordering and history");

            desktop.Add(editor, left);
            desktop.Add(chrome, left);
            desktop.Add(chrome, right);
            var page = view.StartEdit(saved);
            Click(page.LayoutButton);
            detail = (LayoutPanel)view.DetailSlot.Content!;
            await detail.CaptureAsync();
            Assert(detail.Notice.Text.Contains("1 из 3") && detail.Notice.Text.Contains("несколько окон") &&
                detail.Notice.Text.Contains("Нет доступного окна"), "Bulk capture explains unavailable and ambiguous applications");
            detail.Accept();
            page.Save();
            var refreshed = store.Load().Sessions.Single();
            Assert(refreshed.Items[0].Layout == right && refreshed.Items[1].Layout == left &&
                refreshed.Items[3].Layout == saved.Items[3].Layout,
                "Editor capture keeps unavailable layouts and changes only the unique window");
            launch = view.Configure(refreshed);
            Click(launch.LayoutButton);
            detail = (LayoutPanel)view.DetailSlot.Content!;
            Click(detail.ResetButton);
            detail.Back();
            Click(view.Confirm);
            Assert(!launch.Changed && view.EditorSlot.Content == launch && view.DetailSlot.Content == null,
                "Cancelling a layout edit leaves the previous launch draft intact");
            Click(launch.LayoutButton);
            detail = (LayoutPanel)view.DetailSlot.Content!;
            Click(detail.ResetButton);
            detail.Accept();
            await launch.SubmitAsync(false);
            Assert(store.Load().Sessions.Single().Items[0].Layout == null, "Reset removes the chosen program's layout");

            view.OpenPrograms = () => ([editor], []);
            await view.QuickSaveAsync();
            var quick = (QuickSavePanel)view.EditorSlot.Content;
            quick.NewTitle.Text = "Мой рабочий стол";
            Click(quick.LayoutButton);
            detail = (LayoutPanel)view.DetailSlot.Content!;
            await detail.CaptureAsync();
            detail.Accept();
            quick.Save();
            var created = store.Load().Sessions.Single(s => s.Id != first.Id);
            Assert(created.Items.Single().Layout == left && created.Preview == null && desktop.Moves.Count == 0,
                "Quick save captures positions without moving windows or taking screenshots");
        }
        finally { temp.Delete(true); }
    }
}
