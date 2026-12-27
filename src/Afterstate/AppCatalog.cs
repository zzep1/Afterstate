using System.Runtime.InteropServices;
using System.Text;
using Afterstate.Core;

namespace Afterstate;

internal static class AppCatalog
{
    // Called on demand, on a worker thread. Never persist the user's whole catalog.
    public static SessionItem[] Installed()
    {
        var entries = ReadShell(packagesOnly: false);
        var known = entries.Select(item => item.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // AppsFolder may coalesce two different .lnk files pointing to the same executable.
        foreach (var path in StartMenuLinks())
        {
            if (known.Add(path)) entries.Add(new(ItemKind.Shortcut, path));
        }
        return entries.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static SessionItem[] Packages() => ReadShell(packagesOnly: true).ToArray();

    private static List<SessionItem> ReadShell(bool packagesOnly)
    {
        var entries = new List<SessionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shellType = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? folder = null, items = null;
        try
        {
            folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) throw new InvalidOperationException("Каталог Windows недоступен.");
            items = folder.Items();
            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? entry = null;
                try
                {
                    entry = items.Item(i);
                    if (entry == null) continue;
                    string? id = entry.Path;
                    if (string.IsNullOrEmpty(id)) continue;
                    SessionItem? app = null;
                    if (SessionItem.IsPackagedId(id))
                        app = new(ItemKind.PackagedApp, id, (string?)entry.Name);
                    else if (!packagesOnly && entry.ExtendedProperty("System.AppUserModel.BestShortcut") is byte[] data
                        && ShortcutPath(data) is { } path)
                        app = new(ItemKind.Shortcut, path, (string?)entry.Name);
                    if (app != null && app.IsValid() && seen.Add(app.Target)) entries.Add(app);
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
                {
                    // A broken Start entry must not hide the rest of the catalog.
                }
                finally { Release(entry); }
            }
        }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }
        return entries;
    }

    private static void Release(object? instance)
    {
        if (instance != null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
    }

    // BestShortcut is a Windows item identifier list, not the shortcut's target.
    private static string? ShortcutPath(byte[] data)
    {
        if (data.Length < 4 || data[^1] != 0 || data[^2] != 0) return null;
        var path = new StringBuilder(1024);
        return SHGetPathFromIDListEx(data, path, path.Capacity, 0) ? path.ToString() : null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SHGetPathFromIDListEx(byte[] pidl, StringBuilder path, int size, uint flags);

    private static IEnumerable<string> StartMenuLinks()
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        foreach (var location in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            string root = Environment.GetFolderPath(location);
            if (!Directory.Exists(root)) continue;
            string[] links;
            try { links = Directory.GetFiles(root, "*.lnk", options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var path in links) yield return path;
        }
    }
}
