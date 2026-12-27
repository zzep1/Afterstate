using System.Runtime.InteropServices;
using System.Text;
using Afterstate.Core;
using Microsoft.Win32.SafeHandles;

namespace Afterstate;

internal static class PackagedApp
{
    private static readonly Guid ManagerClass = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

    public static uint Activate(string id)
    {
        if (!SessionItem.IsPackagedId(id)) throw new InvalidDataException("Проверьте идентификатор приложения.");
        var manager = (IApplicationActivationManager)Activator.CreateInstance(
            Type.GetTypeFromCLSID(ManagerClass, throwOnError: true)!)!;
        try
        {
            // Let the user's launch transfer focus when Windows permits it.
            CoAllowSetForegroundWindow(manager, 0);
            int result = manager.ActivateApplication(id, null, 0, out uint pid);
            if (result < 0)
                throw new InvalidOperationException($"Windows не удалось открыть приложение (0x{result:X8}). " +
                    "Проверьте его в меню «Пуск» или замените в редакторе сессии.");
            return pid;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    public static string? IdForProcess(SafeProcessHandle process)
    {
        var length = 129;
        var id = new StringBuilder(length);
        if (GetApplicationUserModelId(process, ref length, id) != 0) return null;
        string value = id.ToString();
        return SessionItem.IsPackagedId(value) ? value : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref int length, StringBuilder id);

    [DllImport("ole32.dll")]
    private static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object target, nint reserved);

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }
}
