using System.IO;
using System.Windows;
using System.Windows.Input;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class PreferencesCheck
{
    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Preferences-");
        try
        {
            var data = new PreferenceStore(temp.FullName);
            var store = new SessionStore(Path.Combine(temp.FullName, "Sessions"));
            var view = new MainWindow(store, _ => throw new Exception("Unexpected launch"), data);
            Assert(view.Options == new Preferences() && !view.Options.SystemWide && !view.Options.KeepInTray && !view.Options.ClosePrevious &&
                !File.Exists(Path.Combine(temp.FullName, "settings.json")), "First run uses only local hotkeys and creates no preferences");
            Click(view.PreferencesButton);
            var panel = (PreferencesPanel)view.EditorSlot.Content;
            Render(view, output, "settings");
            Render(view, output, "settings-small", 810, 560);
            Click(panel.RecordButton);
            panel.HandleKey(Key.S, ModifierKeys.Control);
            Assert(panel.Error.Visibility == Visibility.Visible && !panel.SaveButton.IsEnabled,
                "Recording does not allow assigning the ordinary save command");
            panel.HandleKey(Key.Escape, ModifierKeys.None);
            Assert(!panel.Changed && panel.SaveButton.IsEnabled, "Escape cancels recording without changing key");
            var chord = new QuickShortcut(ModifierKeys.Alt | ModifierKeys.Control, Key.F8);
            Click(panel.RecordButton);
            panel.HandleKey(chord.Key, chord.Modifiers);
            Assert(panel.Changed && panel.RecordButton.Content.ToString() == "Ctrl + Alt + F8",
                "Settings capture a different modifier pair and function key");
            panel.ClosePrevious.IsChecked = true;
            panel.HandleKey(Key.S, ModifierKeys.Control);
            Assert(data.Read().ClosePrevious && view.Options.ClosePrevious, "Closing previous sessions requires explicit opt-in");
            Assert(data.Read().Shortcut == chord && view.Options.Shortcut == chord &&
                view.LibraryQuick.ToolTip.ToString() == chord.ToString() && store.Load().Skipped.Count == 0,
                "Settings persist separately from the library and update shortcut hints");

            view = new MainWindow(store, _ => { }, data);
            Assert(view.Options.Shortcut == chord && view.Options.ClosePrevious, "A new instance reads the persisted chord and switch setting");
            Click(view.PreferencesButton);
            panel = (PreferencesPanel)view.EditorSlot.Content;
            Click(panel.DefaultButton);
            panel.HandleKey(Key.Escape, ModifierKeys.None);
            Click(view.Cancel);
            Assert(panel.Changed && data.Read().Shortcut == chord, "Back and cancel never apply a settings draft");
            Click(panel.SaveButton);
            Assert(data.Read() == new Preferences(), "Defaults restore local operation and the original chord");

            var bad = new[]
            {
                new QuickShortcut(ModifierKeys.Alt, Key.F4),
                new QuickShortcut(ModifierKeys.Control | ModifierKeys.Windows, Key.S),
                new QuickShortcut(ModifierKeys.Control | ModifierKeys.Shift, Key.F12),
                new QuickShortcut(ModifierKeys.Control | ModifierKeys.Alt, Key.Delete),
                new QuickShortcut(ModifierKeys.None, Key.A)
            };
            Assert(bad.All(shortcut => !shortcut.Valid) && new QuickShortcut(ModifierKeys.Control | ModifierKeys.Shift, Key.D5).ToString() == "Ctrl + Shift + 5",
                "Reserved, unmodified and unsupported keyboard combinations are rejected");

            var file = Path.Combine(temp.FullName, "settings.json");
            File.WriteAllText(file, "{broken");
            view = new MainWindow(store, _ => { }, data);
            Assert(view.Options == new Preferences() && view.Warning.Visibility == Visibility.Visible &&
                File.ReadAllText(file) == "{broken", "Damaged settings fall back without overwriting user data");
            Click(view.PreferencesButton);
            Click(((PreferencesPanel)view.EditorSlot.Content).SaveButton);
            Assert(view.Warning.Visibility == Visibility.Collapsed && data.Read() == new Preferences(),
                "An explicit save can repair a damaged preferences file");

            string name = $@"Local\Afterstate.Test.{Guid.NewGuid():N}";
            using var primary = new InstanceSignal(name);
            var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            primary.Listen(() => wake.TrySetResult());
            using var secondary = new InstanceSignal(name);
            Assert(primary.First && !secondary.First && secondary.ShowExisting(),
                "A second instance signals the first instead of creating another writer");
            await wake.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert(wake.Task.IsCompletedSuccessfully, "The existing instance receives the show request");
        }
        finally { temp.Delete(true); }
    }
}
