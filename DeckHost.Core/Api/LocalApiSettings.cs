using System.Security.Cryptography;
using System.Text.Json;

namespace DeckHost.Core.Api;

/// <summary>
/// The local API's settings and keys, in <c>api.json</c> in DeckHost's data folder. Only this user can read the file;
/// <c>DeckHost --mcp</c> takes the address and key from it.
/// </summary>
/// <param name="Enabled">Off until the user turns it on.</param>
/// <param name="AllowChanges">Whether callers may change what controls do; otherwise they can only look, press and switch.</param>
/// <param name="WebhooksOnNetwork">Whether other devices on the network can call webhooks (nothing else).</param>
/// <param name="Key">Opens the whole API.</param>
/// <param name="WebhookKey">Only calls webhooks, so it can be pasted into other apps.</param>
public sealed record LocalApiSettings(
    bool Enabled = false,
    bool AllowChanges = false,
    bool WebhooksOnNetwork = false,
    int Port = LocalApiSettings.DefaultPort,
    string Key = "",
    string WebhookKey = "")
{
    public const int DefaultPort = 9124;
    public const string FileName = "api.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "DeckHost", FileName);

    /// <summary>A new key: 32 random bytes, in characters that need no escaping in an address.</summary>
    public static string NewKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>The settings with keys made where there are none.</summary>
    public LocalApiSettings WithKeys() => this with
    {
        Key = Key.Length == 0 ? NewKey() : Key,
        WebhookKey = WebhookKey.Length == 0 ? NewKey() : WebhookKey,
    };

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
                    Key = settings.Key ?? string.Empty,
                    WebhookKey = settings.WebhookKey ?? string.Empty,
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
