using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeckHost.Core.Api;

/// <summary>What an app may do through the local API.</summary>
public static class ApiAccess
{
    /// <summary>Only call webhooks, so its key can stand in an address.</summary>
    public const string Webhooks = "webhooks";

    /// <summary>Look at devices and layouts, press controls, switch profiles, set variables.</summary>
    public const string Use = "use";

    /// <summary>That, and change what controls do.</summary>
    public const string Change = "change";

    public static IReadOnlyList<string> All { get; } = [Webhooks, Use, Change];
}

/// <summary>An app the user gave access, with a key of its own so it can be removed without the others noticing.</summary>
/// <param name="Id">Names it without giving the key away: AI apps start <c>DeckHost --mcp &lt;id&gt;</c>.</param>
/// <param name="Access">One of <see cref="ApiAccess"/>.</param>
public sealed record ApiApp(string Id, string Name, string Access, string Key, DateTimeOffset Added)
{
    /// <summary>An app with a new key.</summary>
    public static ApiApp Create(string name, string access) =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)), name, access, NewKey(), DateTimeOffset.UtcNow);

    /// <summary>32 random bytes, in characters that need no escaping in an address.</summary>
    public static string NewKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    internal bool IsUsable => !string.IsNullOrEmpty(Id) && !string.IsNullOrEmpty(Key) && ApiAccess.All.Contains(Access);
}

/// <summary>
/// The local API's settings and the apps with access, in <c>api.json</c> in DeckHost's data folder. Only this user can
/// read the file; <c>DeckHost --mcp</c> takes the address and its app's key from it.
/// </summary>
/// <param name="Enabled">Off until the user turns it on.</param>
/// <param name="WebhooksOnNetwork">Whether other devices on the network can call webhooks (nothing else).</param>
public sealed record LocalApiSettings(bool Enabled = false, bool WebhooksOnNetwork = false, int Port = LocalApiSettings.DefaultPort)
{
    /// <summary>The apps with access. Nothing has access until the user adds it.</summary>
    public IReadOnlyList<ApiApp> Apps { get; init; } = [];

    public const int DefaultPort = 9124;
    public const string FileName = "api.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "DeckHost", FileName);

    public ApiApp? FindApp(string? id) => id is null ? null : Apps.FirstOrDefault(app => app.Id == id);

    /// <summary>The app a key belongs to. Every key is compared, in constant time.</summary>
    public ApiApp? FindByKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var given = Encoding.UTF8.GetBytes(key);
        ApiApp? found = null;
        foreach (var app in Apps)
        {
            if (app.IsUsable && CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(app.Key)))
            {
                found = app;
            }
        }

        return found;
    }

    /// <summary>The stored settings; the defaults (off) when there is no file or it can't be read.</summary>
    public static LocalApiSettings Load(string path)
    {
        try
        {
            var settings = File.Exists(path) ? JsonSerializer.Deserialize<LocalApiSettings>(File.ReadAllText(path), Options) : null;
            return settings is null
                ? new LocalApiSettings()
                : settings with
                {
                    Port = settings.Port is > 0 and <= 65535 ? settings.Port : DefaultPort,
                    Apps = [.. (settings.Apps ?? []).Where(static app => app is { IsUsable: true })],
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new LocalApiSettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            JsonSerializer.Serialize(stream, this, Options);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
