using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Afterstate;
using Afterstate.Core;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The shell integration test launches only this executable as a signal sender.
        if (Environment.GetEnvironmentVariable("AFTERSTATE_TEST_EVENT") is { } eventName)
        {
            using var signal = EventWaitHandle.OpenExisting(eventName);
            signal.Set();
            return 0;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/Afterstate;component/Theme.xaml") };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await Exercise(args.FirstOrDefault(arg => arg != "--shell"));
                if (args.Contains("--shell")) await CheckShell();
                Console.WriteLine("Desktop checks passed");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        });
        return app.Run();
    }

    private static async Task CheckShell()
    {
        string signalName = $"AfterstateTest-{Guid.NewGuid():N}";
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, signalName);
        var executable = Environment.ProcessPath!;
        Assert(Path.GetFileName(executable) == "Afterstate.DesktopTests.exe", "Using the test executable");
        try
        {
            Environment.SetEnvironmentVariable("AFTERSTATE_TEST_EVENT", signalName);
            var app = new SessionItem(ItemKind.Application, executable);
            await Task.Run(() => Desktop.Open(app));
            Assert(signal.WaitOne(TimeSpan.FromSeconds(10)), "Windows shell opened the test app");
        }
        finally { Environment.SetEnvironmentVariable("AFTERSTATE_TEST_EVENT", null); }
    }

    private static async Task Exercise(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-UI-");
        try
        {
            var store = new SessionStore(temp.FullName);
            List<string> opened = [];
            void FakeOpen(SessionItem item) => opened.Add(item.Target);
            var view = new MainWindow(store, FakeOpen);
            Render(view, output, "welcome");
            Render(view, output, "welcome-small", 810, 560);
            Assert(view.Welcome.ScrollableHeight == 0, "Quick start fits minimum window size");
            Assert(view.Welcome.Visibility == Visibility.Visible, "First run");
            Click(view.Start);
            var editor = (SessionEditor)view.EditorSlot.Content;
            editor.Save();
            Assert(editor.Error.Visibility == Visibility.Visible, "Empty session rejected");
            editor.TitleField.Text = "Дипломный проект";
            editor.Category.Text = "Учёба";
            editor.Note.Text = "Проверить главу 4 перед сдачей";
            editor.Add(new SessionItem(ItemKind.File, Path.Combine(temp.FullName, "Пример.docx")));
            editor.ShowLink();
            editor.Address.Text = "file:///test";
            editor.Save();
            Assert(store.Load().Sessions.Count == 0, "Invalid link rejected");
            editor.Address.Text = "https://example.org/study";
            editor.Save();
            var study = store.Load().Sessions.Single();
            Assert(study.Items.Length == 2, "Link saved with draft");

            view = new MainWindow(store, FakeOpen);
            Render(view, null, "restart");
            Assert(view.Cards.Items.Count == 1, "Reload saved session");
            view.Query.Text = "глаВУ";
            Assert(view.Cards.Items.Count == 1, "Search note");
            view.Query.Text = "пусто";
            Assert(view.NoMatches.Visibility == Visibility.Visible, "Empty search");
            Click(view.Clear);
            await view.Resume(study);
            Assert(opened.SequenceEqual(["https://example.org/study"]), "Only valid path opened");
            Assert(view.Message.Text.Contains(study.Note) && view.ReportDetails.Text.Contains("Пример.docx"), "Note and errors");
            Render(view, output, "report");
            Click(view.Confirm);

            editor = view.StartEdit(study);
            editor.TitleField.Text = "Отменённая правка";
            editor.Back();
            Click(view.Confirm);
            Assert(store.Load().Sessions.Single().Title == study.Title, "Discard edits");
            editor = view.StartEdit(study);
            editor.Category.Text = "Университет";
            editor.Add(new SessionItem(ItemKind.Folder, temp.FullName));
            Render(view, output, "editor");
            Render(view, output, "editor-small", 810, 560);
            editor.Save();
            var updated = store.Load().Sessions.Single();
            Assert(updated.Items.Length == 3 && updated.Category == "Университет", "Edit session");
            editor = view.StartEdit(updated);
            Click(editor.DeleteButton);
            Click(view.Cancel);
            Assert(store.Load().Sessions.Count == 1, "Cancel deletion");
            Click(editor.DeleteButton);
            Click(view.Confirm);
            Assert(store.Load().Sessions.Count == 0, "Confirm deletion");

            string[] names = ["Afterstate", "Подготовка к зачёту", "Вечер с друзьями", "Домашняя студия", "Новый проект", "Личные заметки"];
            string[] tags = ["Разработка", "Учёба", "Игры", "Музыка", "Разработка", ""];
            string[] notes = ["Оформить карточки", "Повторить вопросы 12–18", "Выбрать карту", "Дополнить плейлист", "Начать с описания", "Планы на неделю"];
            for (int i = names.Length - 1; i >= 0; i--)
            {
                var bytes = Guid.NewGuid().ToByteArray();
                bytes[0] = (byte)(i + 1);
                SessionItem[] examples =
                [
                    new(ItemKind.Application, @"C:\Demo\Editor.exe"),
                    new(ItemKind.Folder, @"C:\Demo\Project"),
                    new(ItemKind.Link, "https://example.org/study"),
                    new(ItemKind.File, @"C:\Demo\Notes.txt")
                ];
                int[][] targets = [[0, 1, 2, 3], [3, 2], [0, 2], [0, 1], [1, 2, 3], [3]];
                store.Save(study with { Id = new Guid(bytes), Title = names[i], Category = tags[i], Note = notes[i],
                    Items = targets[i].Select(index => examples[index]).ToArray(),
                    Modified = DateTimeOffset.UtcNow.AddHours(-i * 3) });
            }
            view = new MainWindow(store, FakeOpen);
            Render(view, output, "gallery");
            Render(view, output, "gallery-small", 810, 560);
            Click(view.ListMode);
            Render(view, output, "list");
            Assert(view.Cards.Items.Count == names.Length, "Both modes keep sessions");

            var resource = new Uri("pack://application:,,,/Afterstate;component/Assets/Lake1.jpg");
            using var source = Application.GetResourceStream(resource).Stream;
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            var image = buffer.ToArray();
            var preview = store.Save(study, image);
            Assert(Desktop.Preview(store.PreviewPath(preview))?.PixelWidth == 540, "Scaled JPEG preview");
            File.WriteAllBytes(store.PreviewPath(preview)!, [1, 2, 3]);
            Assert(Desktop.Preview(store.PreviewPath(preview)) == null, "Damaged image falls back to artwork");
            store.Delete(preview);
            for (int i = names.Length; i < 120; i++)
                store.Save(study with { Id = Guid.NewGuid(), Title = $"Место {i}", Modified = DateTimeOffset.UtcNow }, image);
            view = new MainWindow(store, FakeOpen);
            Render(view, null, "long-library");
            int active = Enumerable.Range(0, view.Cards.Items.Count)
                .Count(i => view.Cards.ItemContainerGenerator.ContainerFromIndex(i) != null);
            Console.WriteLine($"120 sessions: {active} of {view.Cards.Items.Count} rows rendered");
            Assert(active is > 0 and < 10 && view.Cards.Items.Count == 40, "Offscreen rows deferred");
            view.Query.Text = "Место 119";
            Render(view, null, "filtered");
            Assert(view.Cards.Items.Count == 1, "Search covers offscreen rows");
        }
        finally { temp.Delete(true); }
    }

    private static void Render(MainWindow view, string? output, string name, int width = 1080, int height = 800)
    {
        var root = (FrameworkElement)view.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        if (output == null) return;
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(stream);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Assert(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine($"PASS  {name}");
    }
}
