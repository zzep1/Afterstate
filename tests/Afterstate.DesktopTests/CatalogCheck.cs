using System.Diagnostics;
using System.IO;
using Afterstate;
using Afterstate.Core;

// Opt-in checks in a real desktop profile. Never run these as part of unattended CI.
internal static class CatalogCheck
{
    private const string ChatGpt = "OpenAI.Codex_2p2nqsd0c76g0!App";
    private const string Calculator = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";

    public static int Run(string[] args)
    {
        try
        {
            // Use the same worker apartment as the picker and session runner.
            Task.Run(() =>
            {
                var timer = Stopwatch.StartNew();
                var catalog = AppCatalog.Installed();
                Console.WriteLine($"Installed: {catalog.Length}, packaged: {catalog.Count(i => i.Kind == ItemKind.PackagedApp)}, " +
                    $"shortcuts: {catalog.Count(i => i.Kind == ItemKind.Shortcut)}, elapsed: {timer.ElapsedMilliseconds} ms");
                if (catalog.Length == 0 || catalog.Any(i => !i.IsValid()) ||
                    catalog.DistinctBy(i => i.Target, StringComparer.OrdinalIgnoreCase).Count() != catalog.Length)
                    throw new InvalidOperationException("Invalid catalog");
                var running = Desktop.Applications();
                Console.WriteLine($"Open: {running.Length}. ChatGPT installed: {catalog.Any(i => i.Target == ChatGpt)}, " +
                    $"running by ID: {running.Any(i => i.Target == ChatGpt)}");
                if (args.Contains("--chatgpt"))
                {
                    var app = catalog.Single(i => i.Target == ChatGpt);
                    var session = new Session { Title = "Package check", Items = [app] };
                    var temp = Directory.CreateTempSubdirectory("Afterstate-Catalog-");
                    try
                    {
                        new SessionStore(temp.FullName).Save(session);
                        var saved = new SessionStore(temp.FullName).Load().Sessions.Single();
                        var result = SessionRunner.Run(saved, Desktop.Open).Single();
                        if (!result.Success) throw new InvalidOperationException(result.Error);
                        Console.WriteLine("PASS  Saved ChatGPT registration activated by Windows");
                        if (!SpinWait.SpinUntil(() => IsChatGptVisible(), TimeSpan.FromSeconds(15)))
                            throw new Exception("ChatGPT window not found");
                        var path = WindowPath()!;
                        if (PackagePath.Family(path) == null) throw new Exception("Expected a packaged process");
                        var original = new SessionItem(ItemKind.Application, path);
                        var second = SessionRunner.Run(session with { Items = [original] }, Desktop.Open).Single();
                        if (!second.Success) throw new Exception(second.Error);
                        Console.WriteLine("PASS  Legacy path resolved and activated");
                        if (!Desktop.Applications().Any(i => i.Target == ChatGpt))
                            throw new Exception("Open windows did not expose ChatGPT's registered ID");
                        Console.WriteLine("PASS  Open windows and Start agree on ChatGPT");
                    }
                    finally { temp.Delete(true); }
                }
                if (args.Contains("--calculator"))
                {
                    var app = catalog.Single(i => i.Target == Calculator);
                    bool alreadyRunning = Process.GetProcessesByName("CalculatorApp").Length > 0;
                    var pid = PackagedApp.Activate(app.Target);
                    using var process = Process.GetProcessById((int)pid);
                    Console.WriteLine($"PASS  Calculator activation returned a live process. Already running: {alreadyRunning}");
                    if (!alreadyRunning && process.ProcessName == "CalculatorApp")
                    {
                        process.WaitForInputIdle(4000);
                        process.CloseMainWindow();
                    }
                }
            }).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static bool IsChatGptVisible() => WindowPath() != null;

    private static string? WindowPath()
    {
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            using (process)
            {
                if (process.MainWindowHandle != 0) return process.MainModule?.FileName;
            }
        }
        return null;
    }
}
