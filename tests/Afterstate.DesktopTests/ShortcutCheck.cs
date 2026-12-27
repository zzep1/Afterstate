using System.IO;
using System.Runtime.InteropServices;
using Afterstate;
using Afterstate.Core;

internal static class ShortcutCheck
{
    private const string ChildSwitch = "--afterstate-shortcut-check";
    private const string Argument = "Тест с пробелами";

    public static bool HandleChild(string[] args)
    {
        if (args.Length == 0 || args[0] != ChildSwitch) return false;
        if (args.Length != 4 || !Guid.TryParseExact(args[1], "N", out _) ||
            args[2] != Argument || args[3] != Path.GetFileName(Environment.CurrentDirectory))
            throw new InvalidOperationException("The shortcut lost its arguments or working directory.");

        // Release the temporary working directory before the parent cleans it up.
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        using var signal = EventWaitHandle.OpenExisting("AfterstateShortcut-" + args[1]);
        signal.Set();
        return true;
    }

    public static async Task Run()
    {
        var executable = Environment.ProcessPath;
        if (executable == null || Path.GetFileName(executable) != "Afterstate.DesktopTests.exe")
            throw new InvalidOperationException("Run the shortcut check through the test executable.");

        var id = Guid.NewGuid().ToString("N");
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, "AfterstateShortcut-" + id);
        var temp = Directory.CreateTempSubdirectory("Afterstate shortcut ");
        var path = Path.Combine(temp.FullName, "Проверка ярлыка.lnk");
        try
        {
            CreateShortcut(path, executable, temp.FullName, $"{ChildSwitch} {id} \"{Argument}\" \"{temp.Name}\"");
            var item = SessionItem.FromPath(path);
            if (item.Kind != ItemKind.Shortcut || item.Target != path || !item.IsValid())
                throw new InvalidOperationException("A saved shortcut must retain its .lnk path.");

            await Task.Run(() => Desktop.Open(item));
            if (!signal.WaitOne(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("The shortcut did not confirm both arguments and working directory.");
            Console.WriteLine("PASS  Windows shortcut preserved arguments and working directory");
        }
        finally
        {
            File.Delete(path);
            temp.Delete();
        }
    }

    private static void CreateShortcut(string path, string executable, string workingDirectory, string arguments)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(path);
            try
            {
                shortcut.TargetPath = executable;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.Arguments = arguments;
                shortcut.Save();
            }
            finally { Marshal.ReleaseComObject((object)shortcut); }
        }
        finally { Marshal.ReleaseComObject((object)shell); }
    }
}
