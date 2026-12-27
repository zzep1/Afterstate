using System.Text.RegularExpressions;

namespace Afterstate.Core;

public static class PackagePath
{
    // v0.1 saved the version-specific executable path of packaged apps. Only
    // consider canonical WindowsApps package folders. Never guess by file name.
    public static string? Family(string path)
    {
        var match = Regex.Match(path,
            @"\A[A-Z]:\\(?:Program Files\\)?WindowsApps\\(?<name>[A-Z0-9.-]{3,50})_" +
            @"[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+_[A-Z0-9]+_[A-Z0-9.-]*_(?<publisher>[A-Z0-9]{13})\\",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? $"{match.Groups["name"].Value}_{match.Groups["publisher"].Value}" : null;
    }

    public static SessionItem Resolve(string family, IEnumerable<SessionItem> installed)
    {
        var candidates = installed.Where(app => app.Kind == ItemKind.PackagedApp &&
            app.Target.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(app => app.Target, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return candidates.Length switch
        {
            1 => candidates[0],
            0 => throw new FileNotFoundException("Приложение не установлено. Замените его в редакторе сессии."),
            _ => throw new InvalidOperationException("В пакете несколько приложений. Выберите замену в редакторе сессии.")
        };
    }
}
