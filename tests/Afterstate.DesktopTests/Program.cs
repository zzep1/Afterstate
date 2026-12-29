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
        if (WorkspaceWindowCheck.Child()) return 0;
        if (FocusWindowCheck.HandleChild(args)) return 0;
        if (args.Contains("--focus-window")) return FocusWindowCheck.Run();
        if (args.Contains("--steam"))
        {
            var games = SteamGames.Installed();
            Console.WriteLine($"Installed Steam games: {games.Length}");
            return games.All(g => g.IsValid() && g.Kind == ItemKind.SteamGame) ? 0 : 1;
        }
        if (ShortcutCheck.HandleChild(args)) return 0;
        // The shell integration test launches only this executable as a signal sender.
        if (Environment.GetEnvironmentVariable("AFTERSTATE_TEST_EVENT") is { } eventName)
        {
            using var signal = EventWaitHandle.OpenExisting(eventName);
            signal.Set();
            return 0;
        }
        if (args.Contains("--catalog")) return CatalogCheck.Run(args);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/Afterstate;component/Theme.xaml") };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (args is ["--browser-fixture", var releasePath])
                {
                    await BrowserFixture.Run(releasePath);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--native-host", var path])
                {
                    await TabCheck.Host(path);
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--workspace"))
                {
                    await WorkspaceWindowCheck.Run();
                    app.Shutdown(0);
                    return;
                }
                if (args.Contains("--controls"))
                {
                    await DesktopControlCheck.Run();
                    app.Shutdown(0);
                    return;
                }
                var output = args.FirstOrDefault(arg => arg != "--shell");
                SteamCheck.Run();
                FocusCheck.Run();
                await PreferencesCheck.Run(output);
                await TrayMenuCheck.Run();
                await WindowSessionCheck.Run(output);
                await LayoutCheck.Run(output);
                await TabCheck.Run(output);
                await QuickSaveCheck.Run(output);
                await HistoryCheck.Run(output);
                await SteamPickerCheck.Run(output);
                await LaunchCheck.Run(output);
                await Exercise(output);
                if (args.Contains("--shell"))
                {
                    await CheckShell();
                    await ShortcutCheck.Run();
                }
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
            Assert(view.Message.Text.Contains(study.Note) && view.Failures.Items.Cast<OpenResult>().Single().Item.Name == "Пример.docx", "Note and errors");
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

            await ExerciseProgramPicker(store, output);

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
            Assert(view.Cards.Items.Count == 3 && view.CategoryBox.Items.Count == 6, "Two gallery columns and unique category choices at minimum width");
            view.CategoryBox.SelectedValue = "Разработка";
            view.Query.Text = "проект";
            Assert(view.Count.Text == "1 из 6" && ((CardRow)view.Cards.Items[0]).Items.Single().Value.Title == "Новый проект",
                "Search is scoped to the selected category");
            view.Reload();
            Click(view.Clear);
            Assert(view.Count.Text == "2 из 6", "Refresh and clearing a query preserve the category");
            view.CategoryBox.SelectedIndex = view.CategoryBox.Items.Count - 1;
            Assert(((CardRow)view.Cards.Items[0]).Items.Single().Value.Title == "Личные заметки", "Uncategorized sessions are filterable");
            view.CategoryBox.SelectedIndex = 0;
            Render(view, output, "gallery-wide", 1800, 900);
            Assert(view.Cards.Items.Count == 2 && ((CardRow)view.Cards.Items[0]).Columns == 5,
                "Wide screens can display five gallery columns");
            Click(view.ListMode);
            Render(view, output, "list");
            Render(view, output, "list-small", 810, 560);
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
            for (int i = 120; i < 500; i++)
                store.Save(study with { Id = Guid.NewGuid(), Title = $"Место {i}" });
            var timer = System.Diagnostics.Stopwatch.StartNew();
            view = new MainWindow(store, FakeOpen);
            Render(view, null, "stress-library");
            long firstRender = timer.ElapsedMilliseconds;
            Assert(view.Cards.Items.Count == 167, "500 sessions fit in virtualized rows");
            timer.Restart();
            view.Query.Text = "Место 499";
            Render(view, null, "stress-filter");
            Assert(view.Cards.Items.Count == 1 && view.NoMatches.Visibility != Visibility.Visible, "Search 500 sessions");
            Console.WriteLine($"500 sessions: load and layout {firstRender} ms, search and layout {timer.ElapsedMilliseconds} ms");
        }
        finally { temp.Delete(true); }
    }

    private static async Task ExerciseProgramPicker(SessionStore store, string? output)
    {
        var opened = new List<SessionItem>();
        var view = new MainWindow(store, opened.Add);
        var editor = view.StartEdit();
        editor.TitleField.Text = "Учебный проект";
        editor.Note.Text = "Сверить список литературы";
        var chat = new SessionItem(ItemKind.PackagedApp, "OpenAI.Codex_2p2nqsd0c76g0!App", "ChatGPT");
        var calculator = new SessionItem(ItemKind.PackagedApp, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Калькулятор");
        var shortcut = new SessionItem(ItemKind.Shortcut, @"C:\Demo\Профиль.lnk");
        var another = shortcut with { Target = @"D:\Demo\Профиль.lnk" };
        var classic = new SessionItem(ItemKind.Application, @"C:\Demo\Editor.exe");
        var generated = Enumerable.Range(1, 200).Select(i =>
            new SessionItem(ItemKind.Shortcut, $@"C:\Demo\Приложение {i}.lnk"));
        int reads = 0;
        editor.RunningPrograms = () => [classic, chat];
        editor.InstalledPrograms = () =>
        {
            reads++;
            return [chat, chat with { DisplayName = "Duplicate" }, calculator, shortcut, another, .. generated];
        };

        await editor.OpenProgramsAsync(false);
        Assert(reads == 0 && editor.Programs.Items.Count == 2, "Opening running apps defers Start catalog");
        editor.ShowLink();
        editor.Address.Text = "invalid";
        await editor.OpenProgramsAsync(false);
        editor.Save();
        Assert(editor.Picker.Visibility == Visibility.Collapsed && editor.Error.Visibility == Visibility.Visible &&
            editor.Composition.Visibility == Visibility.Visible && editor.LinkBar.Visibility == Visibility.Visible,
            "An invalid link is visible for correction after leaving the picker");
        editor.Address.Clear();
        await editor.OpenProgramsAsync(true);
        Render(view, output, "installed");
        Render(view, output, "installed-small", 810, 560);
        Assert(reads == 1 && editor.Programs.Items.Count == 204, "Same ID removed, two different shortcut paths retained");
        editor.ProgramQuery.Text = "кАлЬ";
        Assert(editor.Programs.Items.Cast<SessionItem>().Single() == calculator, "Filter by localized name");
        editor.ProgramQuery.Text = "codex_";
        Assert(editor.Programs.Items.Cast<SessionItem>().Single() == chat, "Filter by registered ID");
        editor.PickProgram(chat);
        Assert(editor.Programs.Items.Count == 0, "Program cannot be added twice");
        await editor.OpenProgramsAsync(false);
        Assert(editor.Programs.Items.Count == 1, "Exclude the same app from the other source");
        editor.PickProgram(classic);
        editor.Back();
        editor.AddPaths([shortcut.Target], programsOnly: true);
        editor.AddPaths([@"C:\Demo\Invalid.txt"], programsOnly: true);
        Assert(editor.Error.Visibility == Visibility.Visible, "Manual program filter rejects documents");
        editor.Save();
        var original = store.Load().Sessions.Single();
        Assert(original.Items.SequenceEqual([chat, classic, shortcut]), "Manual shortcut and picker persisted in order");
        view = new MainWindow(store, opened.Add);
        Render(view, null, "app-card");
        await view.Resume(original);
        Assert(opened.SequenceEqual([chat]) && view.Failures.Items.Cast<OpenResult>().Any(r => r.Item == shortcut),
            "Mixed session after restart reports unavailable shortcut");
        Click(view.Confirm);

        editor = view.StartEdit(original);
        editor.InstalledPrograms = () => [calculator];
        await editor.OpenProgramsAsync(true, classic);
        editor.Back();
        Assert(!editor.Changed && editor.SaveButton.IsEnabled, "Cancel replacement preserves session");
        await editor.OpenProgramsAsync(true, classic);
        editor.PickProgram(calculator);
        Render(view, output, "replacement");
        editor.Save();
        var edited = store.Load().Sessions.Single();
        Assert(edited.Items.SequenceEqual([chat, calculator, shortcut]) && edited.Note == original.Note,
            "Replace in order, keep note and neighbors");

        editor = view.StartEdit(edited);
        editor.RunningPrograms = () => throw new UnauthorizedAccessException("Test");
        await editor.OpenProgramsAsync(false);
        Assert(editor.ProgramsStatus.Text.Contains("вручную"), "Source failure offers manual selection");
        using var release = new ManualResetEventSlim();
        editor.RunningPrograms = () => { release.Wait(TimeSpan.FromSeconds(4)); return [classic]; };
        editor.InstalledPrograms = () => [another];
        var slow = editor.OpenProgramsAsync(false);
        await editor.OpenProgramsAsync(true);
        release.Set();
        await slow;
        Assert(editor.Programs.Items.Cast<SessionItem>().Single() == another, "Late result cannot replace active source");
        editor.Back();
        editor.Back();
        store.Delete(edited);
    }

    internal static void Render(MainWindow view, string? output, string name, int width = 1080, int height = 800)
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

    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static void Assert(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine($"PASS  {name}");
    }
}
