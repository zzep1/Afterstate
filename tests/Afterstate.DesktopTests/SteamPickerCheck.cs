using System.IO;
using System.Windows;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class SteamPickerCheck
{
    public static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-SteamPicker-");
        try
        {
            var store = new SessionStore(temp.FullName);
            var opened = new List<SessionItem>();
            var view = new MainWindow(store, opened.Add);
            var editor = view.StartEdit();
            editor.TitleField.Text = "Вечер с друзьями";
            editor.Category.Text = "Игры";
            editor.Note.Text = "Собрать команду и выбрать карту";
            var link = new SessionItem(ItemKind.Link, "https://example.org/team");
            var old = new SessionItem(ItemKind.Application, @"C:\Demo\Game.exe") { DelaySeconds = 3, FocusIfOpen = true };
            editor.Add(link);
            editor.Add(old);

            editor.SteamPrograms = () => [];
            await editor.OpenSteamAsync();
            Assert(editor.ProgramsStatus.Text.Contains(".url"), "Empty Steam catalog suggests a shortcut");

            var game = new SessionItem(ItemKind.SteamGame, "321001", "Северный порт");
            editor.SteamPrograms = () => [game, game with { DisplayName = "Копия" },
                new(ItemKind.SteamGame, "321002", "Лунная станция"), new(ItemKind.SteamGame, "321003", "Горный перевал")];
            await editor.OpenSteamAsync();
            Render(view, output, "steam");
            Render(view, output, "steam-small", 810, 560);
            Assert(editor.Programs.Items.Count == 3, "Steam picker deduplicates games by ID");
            editor.ProgramQuery.Text = "север";
            Assert(editor.Programs.Items.Cast<SessionItem>().Single() == game, "Steam search by name");
            editor.ProgramQuery.Text = "1001";
            editor.PickProgram(editor.Programs.Items.Cast<SessionItem>().Single());

            var path = Path.Combine(temp.FullName, "Лунная станция.URL");
            const string header = "[InternetShortcut]\nURL=steam://rungameid/";
            File.WriteAllText(path, header + game.Target);
            editor.AddPaths([path]);
            Assert(editor.Error.Visibility == Visibility.Visible && editor.Entries.Items.Count == 3,
                "A dropped shortcut cannot duplicate a selected game");

            await editor.OpenSteamAsync(old);
            File.WriteAllText(path, header + "321002?extra");
            editor.AddPaths([path], programsOnly: true);
            Assert(editor.Error.Visibility == Visibility.Visible && !editor.SaveButton.IsEnabled,
                "Rejected shortcut leaves replacement open");
            File.WriteAllText(path, header + "321002");
            editor.AddPaths([path], programsOnly: true);
            var programIcon = editor.FindResource("Application");
            Assert(editor.Entries.Items.Cast<Entry>().Skip(1).All(row => ReferenceEquals(row.Symbol, programIcon)),
                "Steam games use the program icon");
            editor.Save();
            var replacement = new SessionItem(ItemKind.SteamGame, "321002", "Лунная станция") { DelaySeconds = 3 };
            Assert(store.Load().Sessions.Single().Items.SequenceEqual([link, replacement, game]) && opened.Count == 0,
                "Steam replacement keeps position and delay, clears focus and opens nothing");
        }
        finally { temp.Delete(true); }
    }
}
