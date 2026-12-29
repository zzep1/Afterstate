using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Afterstate;
using Afterstate.Core;
using static Program;
using Forms = System.Windows.Forms;

// Optional integration check. Use only our own window handles and a temporary
// settings folder. Never send keyboard input to the user's desktop.
internal static class DesktopControlCheck
{
    internal static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Controls-");
        var data = new PreferenceStore(temp.FullName);
        var store = new SessionStore(Path.Combine(temp.FullName, "Sessions"));
        int scans = 0;
        var launched = new List<SessionItem>();
        var view = new MainWindow(store, launched.Add, data)
        {
            OpenPrograms = () =>
            {
                Interlocked.Increment(ref scans);
                return ([new(ItemKind.Application, @"C:\Demo\Editor.exe")], []);
            }
        };
        bool closed = false;
        view.Closed += (_, _) => closed = true;
        using var probe = new HwndSource(new HwndSourceParameters("Afterstate hotkey check")
        {
            ParentWindow = new nint(-3) // HWND_MESSAGE
        });
        const int reservation = 32;
        try
        {
            view.Show();
            var hwnd = new WindowInteropHelper(view).Handle;
            var free = Enumerable.Range(1, 11)
                .Select(index => new QuickShortcut(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift,
                    Key.F1 + (index - 1)))
                .Where(chord => Available(probe.Handle, chord)).Take(2).ToArray();
            if (free.Length < 2) throw new InvalidOperationException("Two unused Ctrl+Alt+Shift+F keys are required.");
            var active = new Preferences { Shortcut = free[0], SystemWide = true, KeepInTray = true };
            var other = active with { Shortcut = free[1] };

            Assert(!view.HandleShortcut(Key.S, ModifierKeys.Control) && scans == 0,
                "Unrelated local shortcuts do not start a scan");
            Assert(view.HandleShortcut(QuickShortcut.Default.Key, QuickShortcut.Default.Modifiers),
                "The local quick-save chord is recognized");
            await Until(() => view.EditorSlot.Content is QuickSavePanel { Rows.Count: 1 });
            ((QuickSavePanel)view.EditorSlot.Content).Back();

            view.ApplyPreferences(active);
            Assert(!Available(probe.Handle, active.Shortcut) && data.Read() == active,
                "Windows reserves the requested system-wide key");
            if (!Reserve(probe.Handle, reservation, other.Shortcut))
                throw new InvalidOperationException("Failed to reserve conflict probe");
            try
            {
                bool blocked = false;
                try { view.ApplyPreferences(other); }
                catch (InvalidOperationException) { blocked = true; }
                Assert(blocked && data.Read() == active && view.Options == active && !Available(probe.Handle, active.Shortcut),
                    "A busy system chord preserves both the old registration and preferences");
            }
            finally { UnregisterHotKey(probe.Handle, reservation); }

            var blockedPath = Directory.CreateDirectory(Path.Combine(temp.FullName, "settings.json.tmp"));
            bool failed = false;
            try { view.ApplyPreferences(other); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            blockedPath.Delete();
            Assert(failed && data.Read() == active && !Available(probe.Handle, active.Shortcut) &&
                Available(probe.Handle, other.Shortcut), "A failed disk write rolls back the replacement registration");

            view.Close();
            Assert(!closed && !view.IsVisible && scans == 1, "Opt-in close keeps the app in the tray without scanning");
            // Deliver the normal WM_HOTKEY notification to the test process only.
            nint parameter = (KeyInterop.VirtualKeyFromKey(active.Shortcut.Key) << 16) | (int)active.Shortcut.Modifiers;
            SendMessageW(hwnd, 0x0312, 1, parameter);
            await Until(() => view.IsVisible && view.EditorSlot.Content is QuickSavePanel { Rows.Count: 1 });
            Assert(scans == 2 && store.Load().Sessions.Count == 0, "WM_HOTKEY brings back the hidden window for review without saving");
            var quick = (QuickSavePanel)view.EditorSlot.Content;
            quick.Note.Text = "Не потерять";
            quick.Rows[0].Selected = false;
            view.Close();
            view.RequestQuickSave();
            await Until(() => quick.ScanButton.IsEnabled && scans == 3);
            Assert(quick.Note.Text == "Не потерять" && !quick.Rows[0].Selected && view.IsVisible,
                "Reopening quick save from tray refreshes the scan but keeps the note and explicit choices");
            quick.Back();
            Click(view.Confirm);
            var draft = view.StartEdit();
            draft.TitleField.Text = "Черновик";
            view.Close();
            view.RequestQuickSave();
            Assert(view.IsVisible && view.EditorSlot.Content == draft && draft.Changed && scans == 3,
                "Tray quick save cannot replace a hidden unsaved draft");
            Click(view.Confirm);
            view.Close();
            view.ExitApplication();
            Assert(view.IsVisible && !closed && view.Cancel.Visibility == Visibility.Visible, "Explicit tray exit checks for unsaved changes");
            Click(view.Cancel);
            draft.Back();
            Click(view.Confirm);

            view.ApplyPreferences(other);
            Assert(Available(probe.Handle, active.Shortcut) && !Available(probe.Handle, other.Shortcut),
                "A successful rebind releases the old chord");
            view.ApplyPreferences(other with { SystemWide = false });
            Assert(Available(probe.Handle, other.Shortcut), "System shortcut is released while tray mode stays enabled");
            var link = new SessionItem(ItemKind.Link, "https://example.org/study");
            var saved = store.Save(new Session { Title = "Проверка трея", Items = [link] });
            view.Reload();
            view.Close();
            using (var menu = new TrayMenu(view))
            {
                menu.Show(new System.Drawing.Point(20, 20));
                Assert(menu.Visible && !view.IsVisible, "Opening the Windows menu populates it without revealing the owner");
                menu.Items.Cast<Forms.ToolStripItem>().Single(i => Equals(i.Tag, saved.Id)).PerformClick();
                menu.Close();
                await Until(() => !view.Launching);
                Assert(launched.SequenceEqual([link]) && !view.IsVisible && !closed && !view.HasReport,
                    "A session starts while the WPF window remains hidden in tray mode");

                for (int i = 1; i <= 23; i++)
                    store.Save(new Session { Title = $"Проект {i:D2}", Items = [link with { Target = $"https://example.org/{i}" }] });
                view.Reload();
                menu.Show(new System.Drawing.Point(20, 20));
                var all = menu.Items.OfType<Forms.ToolStripMenuItem>().Single(i => i.HasDropDownItems);
                all.ShowDropDown();
                var pages = all.DropDownItems.OfType<Forms.ToolStripMenuItem>().ToArray();
                Assert(pages.Length == 2 && pages.All(page => page.DropDownItems.Count == 1),
                    "A large tray library starts with lazy submenus");
                pages[1].ShowDropDown();
                var target = store.Load().Sessions.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).Last();
                Assert(pages[1].DropDownItems.Count == 4 && pages[0].DropDownItems.Count == 1,
                    "Only the requested range gets populated");
                pages[1].DropDownItems.Cast<Forms.ToolStripItem>().Single(i => Equals(i.Tag, target.Id)).PerformClick();
                menu.Close();
                await Until(() => !view.Launching);
                Assert(launched.Count == 2 && launched[1] == target.Items.Single() && !view.IsVisible,
                    "Clicking a nested tray item launches the saved session without showing Afterstate");
            }
            view.ShowFromTray();
            Assert(view.IsVisible && !closed, "The tray can restore the app independently of the global key");
            view.ApplyPreferences(other with { KeepInTray = false });
            view.Close();
            Assert(closed && Available(probe.Handle, other.Shortcut), "Ordinary close releases the shortcut when background mode is off");
        }
        finally
        {
            if (!closed) { view.FinishEdit(false); view.ExitApplication(); }
            temp.Delete(true);
        }
    }

    private static async Task Until(Func<bool> ready)
    {
        var start = Environment.TickCount64;
        while (!ready())
        {
            if (Environment.TickCount64 - start > 5000) throw new TimeoutException("Timed out waiting for the desktop action.");
            await Task.Delay(25);
        }
    }

    private static bool Available(nint hwnd, QuickShortcut chord)
    {
        if (!Reserve(hwnd, 31, chord)) return false;
        return UnregisterHotKey(hwnd, 31);
    }

    private static bool Reserve(nint hwnd, int id, QuickShortcut chord) =>
        RegisterHotKey(hwnd, id, (uint)chord.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(chord.Key));

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint SendMessageW(nint window, int message, nint wParam, nint lParam);
}
