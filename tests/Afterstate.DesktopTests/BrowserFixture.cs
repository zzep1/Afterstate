using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Afterstate;
using Afterstate.Core;
using static Program;

// Real registration is only used on a disposable GitHub-hosted Windows runner.
// The normal test suite uses in-memory registry keys and fake browser messages.
internal static class BrowserFixture
{
    internal static async Task Run(string path)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
            throw new InvalidOperationException("Run the browser fixture on a hosted Windows runner only.");

        string exe = Path.GetFullPath(path);
        string chromium = @"Software\Chromium\NativeMessagingHosts\" + BrowserSetup.Host;
        var registry = new BrowserRegistration();
        var temp = Directory.CreateTempSubdirectory("Afterstate-Browser-");
        var setup = new BrowserSetup(Path.Combine(temp.FullName, "Browser"), exe, registry);
        var store = new SessionStore(Path.Combine(temp.FullName, "Sessions"));
        var opened = new List<SessionItem>();
        var view = new MainWindow(store, opened.Add) { TabSetup = setup, TabPipe = TabBridge.PipeFor(exe) };
        try
        {
            if (registry.Read(chromium) != null) throw new InvalidOperationException("Expected a clean browser registry.");
            setup.Connect();
            registry.Set(chromium, setup.Manifest);
            var editor = view.StartEdit();
            editor.TitleField.Text = "Десять страниц";
            Click(editor.TabsButton);
            var picker = (TabPanel)view.DetailSlot.Content;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(110));
            using var browser = Process.Start(new ProcessStartInfo("node")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                ArgumentList = { "tests/browser/extension.integration.mjs", setup.Folder }
            }) ?? throw new Exception("Could not start Chromium test");
            try
            {
                string? status = await browser.StandardOutput.ReadLineAsync(timeout.Token);
                Assert(status == "TRANSFERRED" && picker.Rows.Count == 3 && store.Load().Sessions.Count == 0 && opened.Count == 0,
                    "Three of ten Chromium pages reached the draft through the packaged Afterstate.exe");
                picker.Accept();
                editor.Save();
                var saved = store.Load().Sessions.Single();
                setup.Disconnect();
                registry.Remove(chromium, setup.Manifest);
                await view.Resume(saved);
                Assert(opened.Select(i => i.Name).SequenceEqual(["Страница 1", "Страница 4", "Страница 8"]) &&
                    opened.All(i => i.Browser == TabBrowser.Chrome), "Saving and reloading preserves tab order, titles and browser");
                var requests = opened.Select(BrowserLaunch.Request).Select(r => r.UseShellExecute ? r.FileName : r.ArgumentList.Single());
                await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(requests));
                browser.StandardInput.Close();
                string? result = await browser.StandardOutput.ReadLineAsync(timeout.Token);
                await browser.WaitForExitAsync(timeout.Token);
                Assert(browser.ExitCode == 0 && result == "RESTORED", "A clean Chromium profile reopens only the selected URLs without the extension");
            }
            finally { browser.StandardInput.Close(); }
        }
        finally
        {
            view.CloseDetail();
            registry.Remove(chromium, setup.Manifest);
            setup.Disconnect();
            temp.Delete(true);
        }
    }
}
