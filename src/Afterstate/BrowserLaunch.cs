using System.Diagnostics;
using Afterstate.Core;

namespace Afterstate;

internal static class BrowserLaunch
{
    internal static string? Find(TabBrowser browser)
    {
        string? relative = browser switch
        {
            TabBrowser.Chrome => @"Google\Chrome\Application\chrome.exe",
            TabBrowser.Edge => @"Microsoft\Edge\Application\msedge.exe",
            _ => null
        };
        if (relative == null) return null;
        foreach (var location in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData })
        {
            var root = Environment.GetFolderPath(location);
            if (string.IsNullOrEmpty(root)) continue;
            var executable = Path.Combine(root, relative);
            if (File.Exists(executable)) return executable;
        }
        return null;
    }

    internal static ProcessStartInfo Request(SessionItem item)
    {
        if (item.Kind != ItemKind.Link || !item.IsValid()) throw new InvalidDataException("Проверьте адрес страницы.");
        var url = new Uri(item.Target).AbsoluteUri;
        string? browser = Find(item.Browser);
        if (browser == null) return new(url) { UseShellExecute = true };
        return new(browser) { UseShellExecute = false, ArgumentList = { url } };
    }
}
