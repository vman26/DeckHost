using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeckHost.Core.Api;

namespace DeckHost.App.Assistant;

/// <summary>A Claude model the user can pick.</summary>
/// <param name="HasFallback">Whether the API can hand a declined question to another model.</param>
internal sealed record ClaudeModel(string Id, string Name, bool HasFallback)
{
    public static IReadOnlyList<ClaudeModel> All { get; } =
    [
        new("claude-opus-5-6", "Claude Opus 5.6 (best)", HasFallback: true),
        new("claude-sonnet-5-6", "Claude Sonnet 5.6 (cheaper)", HasFallback: true),
        new("claude-haiku-5-5", "Claude Haiku 5.5 (cheapest)", HasFallback: false),
    ];
}

/// <summary>What the user filled in for one service.</summary>
/// <param name="StoredKey">The key as it stands in the file; <see cref="AssistantSettings.KeyOf"/> gives the readable one.</param>
internal sealed record AiConnection(string? StoredKey = null, string? Model = null, string? Address = null);

/// <summary>
/// How the assistant connects, in <c>assistant.json</c> in DeckHost's data folder. Only this user can read the file,
/// and on Windows the keys in it are encrypted for them.
/// </summary>
internal sealed record AssistantSettings
{
    public const string FileName = "assistant.json";

    private const string Encrypted = "dpapi:";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The <see cref="AiService.Id"/> that answers; null until the user set it up.</summary>
    public string? Source { get; init; }

    /// <summary>What the user filled in for each service, so switching back needs no key again.</summary>
    public IReadOnlyDictionary<string, AiConnection> Connections { get; init; } = new Dictionary<string, AiConnection>();

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(LocalApiSettings.DefaultPath)!, FileName);

    [JsonIgnore]
    public AiService? Service => AiService.Find(Source);

    [JsonIgnore]
    public string? ApiKey => KeyOf(Source);

    /// <summary>The model the next question goes to.</summary>
    [JsonIgnore]
    public string Model => ConnectionOf(Source).Model ?? string.Empty;

    [JsonIgnore]
    public string Address => Service is { HasAddress: false } service ? service.Address : ConnectionOf(Source).Address ?? Service?.Address ?? string.Empty;

    [JsonIgnore]
    public bool IsReady => HasAccess && Model.Length > 0;

    /// <summary>Everything but the model is filled in.</summary>
    [JsonIgnore]
    public bool HasAccess => Service is { } service && IsAddress(Address) && (service.Key != AiKey.Needed || !string.IsNullOrEmpty(ApiKey));

    public static bool IsAddress(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0;

    public AiConnection ConnectionOf(string? service) => service is not null && Connections.TryGetValue(service, out var connection) ? connection : new AiConnection();

    /// <summary>The readable key of a service.</summary>
    public string? KeyOf(string? service) => Reveal(ConnectionOf(service).StoredKey);

    /// <summary>With another service, or other values for it. An empty key keeps the one that is there, unless the address is another one: that server mustn't get it.</summary>
    public AssistantSettings With(string service, string? key = null, string? model = null, string? address = null) => this with
    {
        Source = service,
        Connections = new Dictionary<string, AiConnection>(Connections)
        {
            [service] = new(!string.IsNullOrWhiteSpace(key) ? Protect(key.Trim()) : ConnectionOf(service).Address == address ? ConnectionOf(service).StoredKey : null, model, address),
        },
    };

    private static string Protect(string key) => OperatingSystem.IsWindows()
        ? Encrypted + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser))
        : key;

    private static string? Reveal(string? stored)
    {
        if (stored is null || !stored.StartsWith(Encrypted, StringComparison.Ordinal))
        {
            return stored;
        }

        try
        {
            return OperatingSystem.IsWindows()
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[Encrypted.Length..]), null, DataProtectionScope.CurrentUser))
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // From another computer or user: it has to be typed again.
            return null;
        }
    }

    public static AssistantSettings Load(string path)
    {
        try
        {
            return (File.Exists(path) ? JsonSerializer.Deserialize<AssistantSettings>(File.ReadAllText(path), Options) : null) ?? new AssistantSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AssistantSettings();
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
