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
        // WScript.Shell uses the system code page when saving .lnk files on some
        // Windows configurations. Build the fixture with the native Unicode API.
        var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!;
        var link = (IShellLinkW)Activator.CreateInstance(type)!;
        try
        {
            link.SetPath(executable);
            link.SetWorkingDirectory(workingDirectory);
            link.SetArguments(arguments);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint file, int length, nint data, uint flags);
        void GetIDList(out nint id);
        void SetIDList(nint id);
        void GetDescription(nint text, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory(nint directory, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments(nint arguments, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation(nint file, int length, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint owner, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
