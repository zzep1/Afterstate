using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Afterstate;
using Afterstate.Core;
using static Program;

internal static class TabCheck
{
    private sealed class Registration : IBrowserRegistration
    {
        internal readonly Dictionary<string, string> Keys = [];
        internal bool FailSecond;
        public string? Read(string key) => Keys.GetValueOrDefault(key);
        public void Set(string key, string manifest)
        {
            if (FailSecond && Keys.Count == 1) throw new UnauthorizedAccessException("Partial registration");
            Keys[key] = manifest;
        }

        public void Remove(string key, string manifest)
        {
            if (Read(key) == manifest) Keys.Remove(key);
        }
    }

    private static readonly byte[] Pages = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, browser = "chrome",
        tabs = new[]
        {
            new { title = "План работы", url = "https://example.org/study/plan", incognito = false },
            new { title = "Список литературы", url = "https://example.org/books", incognito = false },
            new { title = "Задания к семинару", url = "https://example.org/course/4", incognito = false }
        }
    });

    internal static async Task Run(string? output)
    {
        var temp = Directory.CreateTempSubdirectory("Afterstate-Tabs-");
        try
        {
            Assert(TabBridge.PipeFor(@"C:\First\Afterstate.exe") != TabBridge.PipeFor(@"C:\Second\Afterstate.exe"),
                "A browser registration can reach only the intended copy of Afterstate");
            string pipe = "AfterstateTestTabs-" + Guid.NewGuid().ToString("N");
            var registrations = new Registration { FailSecond = true };
            var setup = new BrowserSetup(Path.Combine(temp.FullName, "Browser"), Environment.ProcessPath!, registrations);
            var store = new SessionStore(Path.Combine(temp.FullName, "Sessions"));
            var opened = new List<SessionItem>();
            var view = new MainWindow(store, opened.Add) { TabSetup = setup, TabPipe = pipe };
            var editor = view.StartEdit();
            editor.TitleField.Text = "Учебный проект";
            editor.Add(new(ItemKind.Application, @"C:\Demo\Editor.exe", "Редактор"));
            Render(view, output, "editor-tabs-small", 810, 560);
            Click(editor.TabsButton);
            var page = (TabPanel)view.DetailSlot.Content;
            Assert(!setup.Ready && !Directory.Exists(setup.Folder) && !page.DoneButton.IsEnabled,
                "The tab picker starts offline without registration or reading a browser");
            Click(page.ConnectButton);
            Click(view.Cancel);
            Assert(!setup.Registered && !Directory.Exists(setup.Folder), "Cancelling browser setup writes nothing");
            Click(page.ConnectButton);
            Click(view.Confirm);
            Assert(registrations.Keys.Count == 0 && !setup.Registered && page.Notice.Visibility == Visibility.Visible,
                "Partial browser setup rolls back the first registration");
            registrations.FailSecond = false;
            Click(page.ConnectButton);
            Click(view.Confirm);
            Assert(registrations.Keys.Count == 2 && setup.Ready && page.Help.Visibility == Visibility.Visible &&
                Directory.GetFiles(setup.Folder).Length == 9, "Opt-in setup extracts the embedded extension and maps both browsers");
            var manifest = JsonDocument.Parse(File.ReadAllBytes(setup.Manifest)).RootElement;
            Assert(manifest.GetProperty("allowed_origins").GetArrayLength() == 1 &&
                manifest.GetProperty("allowed_origins")[0].GetString() == BrowserSetup.Origin &&
                manifest.GetProperty("path").GetString() == Environment.ProcessPath,
                "Native host is limited to this executable and a single extension identity");
            Click(page.HelpButton);
            var denied = await Forward("chrome-extension://other/", Pages, pipe);
            Assert(denied.Code != 0 && page.Rows.Count == 0, "A foreign extension origin cannot submit any pages");
            var malformed = await Forward(BrowserSetup.Origin, Encoding.UTF8.GetBytes("{}"), pipe);
            Assert(!malformed.Ok && page.Rows.Count == 0, "Invalid native input is rejected before delivery");
            var hidden = await Forward(BrowserSetup.Origin, Encoding.UTF8.GetBytes(
                """{"version":1,"browser":"chrome","tabs":[{"url":"https://example.org/private","incognito":true}]}"""), pipe);
            Assert(!hidden.Ok && page.Rows.Count == 0, "A private page cannot reach the picker");
            var good = await Forward(BrowserSetup.Origin, Pages, pipe);
            Assert(good.Ok && good.Count == 3 && page.Rows.Count == 3 && store.Load().Sessions.Count == 0 && opened.Count == 0,
                "The local pipe transfers three ordinary pages to a draft without persisting or opening them");
            Render(view, output, "tabs");
            Render(view, output, "tabs-small", 810, 560);
            var repeated = await Forward(BrowserSetup.Origin, Pages, pipe);
            Assert(!repeated.Ok && page.Rows.Count == 3, "Duplicate browser transmissions do not create duplicate pages");
            page.Addresses.Text = "https://example.org/study/plan\nhttps://example.org/notes\nfile:///C:/test";
            Click(page.AddButton);
            Assert(page.Rows.Count == 4 && page.Notice.Text.Contains("2"), "Manual and captured lists share validation and deduplication");
            Assert(page.Addresses.Text == "file:///C:/test", "Only incorrect lines stay in the text box for editing");
            page.Addresses.Clear();
            Click(page.SelectButton);
            Assert(!page.DoneButton.IsEnabled, "An empty selection cannot be applied");
            Click(page.SelectButton);
            page.Rows[3].Selected = false;
            page.Back();
            Click(view.Cancel);
            Assert(view.DetailSlot.Content == page && editor.TitleField.Text == "Учебный проект",
                "Cancelling exit keeps the received list and original editor");
            Click(page.DisconnectButton);
            Click(view.Confirm);
            Assert(!setup.Registered && registrations.Keys.Count == 0 && page.Rows.Count == 4,
                "Disconnect keeps the current draft and removes both owned entries");
            page.Accept();
            Assert(view.DetailSlot.Content == null && editor.Entries.Items.Count == 4 && opened.Count == 0,
                "Only checked tabs are attached to the editor without opening any program");
            editor.Save();
            var saved = store.Load().Sessions.Single();
            var tabs = saved.Items.Where(i => i.Kind == ItemKind.Link).ToArray();
            Assert(tabs.Select(i => i.Name).SequenceEqual(["План работы", "Список литературы", "Задания к семинару"]) &&
                tabs.All(t => t.Browser == TabBrowser.Chrome), "Three selected titles, URLs and their browser survive reload");
            var latest = store.Save(saved with { Items = tabs });
            await view.Resume(latest);
            Assert(opened.SequenceEqual(tabs), "The saved pages can be reopened in order with the extension disconnected");
            Click(view.Confirm);
            var command = BrowserLaunch.Request(tabs[0]);
            Assert(command.UseShellExecute ? command.FileName == tabs[0].Target :
                command.ArgumentList.SequenceEqual([tabs[0].Target]) && Path.GetFileName(command.FileName) == "chrome.exe",
                "Opening a tab uses one URL argument or a system browser fallback");
            Assert(BrowserLaunch.Request(tabs[1] with { Browser = TabBrowser.Default }).UseShellExecute,
                "A manual link still opens via Windows");
            bool blocked = false;
            try { BrowserLaunch.Request(tabs[1] with { Target = "--private" }); }
            catch (InvalidDataException) { blocked = true; }
            Assert(blocked, "Command-line switches cannot serve as tab addresses");

            view.OpenPrograms = () => ([], []);
            await view.QuickSaveAsync();
            var quick = (QuickSavePanel)view.EditorSlot.Content;
            quick.NewTitle.Text = "Ссылки";
            Click(quick.TabsButton);
            page = (TabPanel)view.DetailSlot.Content!;
            page.Addresses.Text = "https://example.org/reading\nhttps://example.org/test";
            page.Accept();
            Assert(quick.SaveButton.IsEnabled && quick.Manual.Items.Count == 2 && quick.Changed,
                "Quick save supports manual pages even with no visible applications");
            quick.Destinations.SelectedIndex = 0;
            Assert(quick.Manual.Items.Count == 3, "New pages stay with their intended draft");
            Click(quick.NewTarget);
            quick.Save();
            var added = store.Load().Sessions.Single(s => s.Id != saved.Id);
            Assert(added.Items.Length == 2 && added.Items.All(i => !i.FromQuickSave && i.Browser == TabBrowser.Default),
                "A tab-only quick session keeps its URLs protected at the next refresh");

            setup.Connect();
            var foreign = registrations.Keys.Keys.First();
            registrations.Keys[foreign] = "foreign-host.json";
            setup.Disconnect();
            Assert(registrations.Keys.Single().Value == "foreign-host.json", "Disconnect leaves another registration untouched");
            bool refused = false;
            try { setup.Connect(); } catch (InvalidOperationException) { refused = true; }
            Assert(refused && registrations.Keys[foreign] == "foreign-host.json", "Setup never overwrites another registered native host");
        }
        finally { temp.Delete(true); }
    }

    private static async Task<(int Code, bool Ok, int Count)> Forward(string origin, byte[] request, string pipe)
    {
        using var input = new MemoryStream();
        await TabBridge.WriteAsync(input, request, CancellationToken.None);
        input.Position = 0;
        using var output = new MemoryStream();
        int code = await Task.Run(() => TabBridge.ForwardAsync(origin, input, output, pipe));
        if (code != 0) return (code, false, 0);
        var result = Parse(output.ToArray());
        return (code, result.GetProperty("ok").GetBoolean(), result.GetProperty("count").GetInt32());
    }

    private static JsonElement Parse(byte[] bytes)
    {
        if (bytes.Length < 4 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != bytes.Length - 4)
            throw new InvalidDataException("Unexpected native message length");
        using var doc = JsonDocument.Parse(bytes.AsMemory(4));
        return doc.RootElement.Clone();
    }

    internal static async Task Host(string exe)
    {
        exe = Path.GetFullPath(exe);
        foreach (var other in Process.GetProcessesByName("Afterstate"))
        {
            using (other)
                if (string.Equals(other.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Run the isolated host check on an unused test build.");
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        TabSelection? received = null;
        var listen = TabBridge.ListenAsync(TabBridge.PipeFor(exe), selection =>
        {
            if (!selection.Items.SequenceEqual(BrowserTabs.FromMessage(Pages).Items)) return Task.FromResult(0);
            received = selection;
            return Task.FromResult(selection.Items.Length);
        }, stop.Token);
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(Path.GetFullPath(exe))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { BrowserSetup.Origin, "--parent-window=0" }
            }) ?? throw new Exception("Test host did not start");
            using var bytes = new MemoryStream();
            var copy = proc.StandardOutput.BaseStream.CopyToAsync(bytes, stop.Token);
            var errors = proc.StandardError.ReadToEndAsync(stop.Token);
            await TabBridge.WriteAsync(proc.StandardInput.BaseStream, Pages, stop.Token);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(stop.Token);
            await copy;
            if (proc.ExitCode != 0) throw new Exception($"Host exit {proc.ExitCode}: {await errors}");
            var reply = Parse(bytes.ToArray());
            Assert(reply.GetProperty("ok").GetBoolean() && reply.GetProperty("count").GetInt32() == 3 &&
                received?.Items.Length == 3, "The real Windows EXE accepts one framed browser request and replies over standard output");
        }
        finally { stop.Cancel(); await listen; }
    }
}
