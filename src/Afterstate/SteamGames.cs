using System.Security;
using Afterstate.Core;
using Microsoft.Win32;

namespace Afterstate;

internal static class SteamGames
{
    public static SessionItem[] Installed() => Scan(SteamRoots());

    private static IEnumerable<string> SteamRoots()
    {
        foreach (var (key, name) in new[]
        {
            (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Valve\Steam", "InstallPath"),
            (@"HKEY_LOCAL_MACHINE\Software\Valve\Steam", "InstallPath")
        })
        {
            string? path;
            try { path = Registry.GetValue(key, name, null) as string; }
            catch (Exception ex) when (Unavailable(ex)) { continue; }
            if (!string.IsNullOrWhiteSpace(path)) yield return path;
        }
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
    }

    internal static SessionItem[] Scan(IEnumerable<string> roots)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (AppsFolder(root) is not { } primary || !folders.Add(primary)) continue;
            try
            {
                var text = ReadText(Path.Combine(primary, "libraryfolders.vdf"));
                foreach (var library in SteamVdf.Parse(text, "libraryfolders").LibraryPaths())
                    if (AppsFolder(library) is { } folder) folders.Add(folder);
            }
            catch (Exception ex) when (Unavailable(ex) || ex is InvalidDataException)
            {
                // A missing or partially written index still leaves the primary library usable.
            }
        }

        var games = new Dictionary<string, SessionItem>();
        foreach (var folder in folders)
        {
            var common = Path.Combine(folder, "common");
            string[] manifests;
            try
            {
                if (!PlainDirectory(common)) continue;
                manifests = Directory.GetFiles(folder, "appmanifest_*.acf");
            }
            catch (Exception ex) when (Unavailable(ex)) { continue; }
            foreach (var manifest in manifests)
            {
                try
                {
                    if (ReadGame(manifest, common) is { } game) games.TryAdd(game.Target, game);
                }
                catch (Exception ex) when (Unavailable(ex) || ex is InvalidDataException)
                {
                    // Steam may be updating this manifest while the catalog is being read.
                }
            }
        }
        return games.Values.ToArray();
    }

    private static SessionItem? ReadGame(string manifest, string common)
    {
        var app = SteamVdf.Parse(ReadText(manifest), "AppState");
        var id = app["appid"];
        var name = app["name"]?.Trim();
        var directory = app["installdir"];
        // 228980 installs shared Steamworks components and has no game to launch.
        if (id == null || !SessionItem.IsSteamId(id) || id == "228980" || string.IsNullOrEmpty(name) ||
            !Path.GetFileName(manifest).Equals($"appmanifest_{id}.acf", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(app["StateFlags"], out var flags) || (flags & 4) == 0) return null;

        // Only a single, ordinary directory name inside steamapps\common is valid.
        if (string.IsNullOrWhiteSpace(directory) || directory.EndsWith('.') || directory.EndsWith(' ') ||
            directory.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !PlainDirectory(Path.Combine(common, directory))) return null;
        return new(ItemKind.SteamGame, id, name);
    }

    private static string? AppsFolder(string root)
    {
        if (!Path.IsPathFullyQualified(root) || !char.IsAsciiLetter(root[0]) || root[1] != ':') return null;
        try
        {
            var folder = Path.GetFullPath(Path.Combine(root, "steamapps"));
            return PlainDirectory(folder) ? folder : null;
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static bool PlainDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        return directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private static string ReadText(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 2 * 1024 * 1024)
            throw new IOException("Файл Steam недоступен или слишком велик.");
        return File.ReadAllText(path);
    }

    private static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;
}
