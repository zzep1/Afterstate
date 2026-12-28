using System.Text.Json;
using Microsoft.Win32;

namespace Afterstate;

internal interface IBrowserRegistration
{
    string? Read(string key);
    void Set(string key, string manifest);
    void Remove(string key, string manifest);
}

// Registration is per Windows user. No browser profile or extension settings are edited.
internal sealed class BrowserRegistration : IBrowserRegistration
{
    public string? Read(string key)
    {
        using var entry = Registry.CurrentUser.OpenSubKey(key);
        return entry?.GetValue(null) as string;
    }

    public void Set(string key, string manifest)
    {
        using var entry = Registry.CurrentUser.CreateSubKey(key);
        entry.SetValue("", manifest, RegistryValueKind.String);
    }

    public void Remove(string key, string manifest)
    {
        using var entry = Registry.CurrentUser.OpenSubKey(key, true);
        if (!string.Equals(entry?.GetValue(null) as string, manifest, StringComparison.OrdinalIgnoreCase)) return;
        entry!.DeleteValue("", false);
        if (entry.ValueCount == 0 && entry.SubKeyCount == 0)
            Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
    }
}

internal sealed class BrowserSetup(string root, string executable, IBrowserRegistration registry)
{
    internal const string Host = "app.afterstate.tabs";
    internal const string Origin = "chrome-extension://dkmioekiankgcadcogcncpfainfnoaeb/";
    private const string ResourcePrefix = "Afterstate.Browser.";
    private static readonly string[] Keys =
    [
        @"Software\Google\Chrome\NativeMessagingHosts\" + Host,
        @"Software\Microsoft\Edge\NativeMessagingHosts\" + Host
    ];

    internal string Folder => Path.Combine(root, "Extension");
    internal string Manifest => Path.Combine(root, "host.json");
    private byte[] Description => JsonSerializer.SerializeToUtf8Bytes(new
    {
        name = Host, description = "Afterstate", path = executable, type = "stdio", allowed_origins = new[] { Origin }
    });

    internal static BrowserSetup Local() => new(Path.Combine(Path.GetDirectoryName(App.DataPath)!, "Browser"),
        Environment.ProcessPath ?? throw new InvalidOperationException("Не найден файл Afterstate.exe."), new BrowserRegistration());

    internal bool Registered => Keys.Any(Owns);
    internal bool Ready => Keys.All(Owns) && File.Exists(Manifest) && new FileInfo(Manifest).Length < 8192 &&
        File.ReadAllBytes(Manifest).AsSpan().SequenceEqual(Description) && File.Exists(Path.Combine(Folder, "manifest.json"));

    private bool Owns(string key) => string.Equals(registry.Read(key), Manifest, StringComparison.OrdinalIgnoreCase);

    internal void Connect()
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new FileNotFoundException("Не найден исполняемый файл Afterstate.");
        foreach (var key in Keys)
        {
            if (registry.Read(key) is { } existing && !existing.Equals(Manifest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Уже зарегистрирована другая копия Afterstate. Отключите её перед подключением.");
        }

        Directory.CreateDirectory(Folder);
        var assembly = typeof(BrowserSetup).Assembly;
        foreach (string resource in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            string file = resource[ResourcePrefix.Length..];
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var contents = new MemoryStream();
            stream.CopyTo(contents);
            Write(Path.Combine(Folder, file), contents.ToArray());
        }
        if (!File.Exists(Path.Combine(Folder, "manifest.json"))) throw new InvalidDataException("Расширение отсутствует в сборке.");
        Write(Manifest, Description);
        var added = new List<string>();
        try
        {
            foreach (var key in Keys)
            {
                if (Owns(key)) continue;
                registry.Set(key, Manifest);
                added.Add(key);
            }
        }
        catch
        {
            foreach (var key in added) registry.Remove(key, Manifest);
            throw;
        }
    }

    internal void Disconnect()
    {
        foreach (var key in Keys)
            if (Owns(key)) registry.Remove(key, Manifest);
    }

    private static void Write(string file, byte[] bytes)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
