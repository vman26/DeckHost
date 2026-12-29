using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeckHost.Core.Api;

namespace DeckHost.App.Assistant;

/// <summary>Where the assistant's answers come from.</summary>
internal static class AssistantSource
{
    /// <summary>The Claude API with the user's own key.</summary>
    public const string Claude = "claude";

    /// <summary>A model on this computer or network, behind a server that speaks the same API (Ollama, LM Studio, llama.cpp).</summary>
    public const string Local = "local";
}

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

/// <summary>
/// How the assistant connects, in <c>assistant.json</c> in DeckHost's data folder. Only this user can read the file,
/// and on Windows the key in it is encrypted for them.
/// </summary>
internal sealed record AssistantSettings
{
    public const string FileName = "assistant.json";
    public const string DefaultLocalAddress = "http://localhost:11434";

    private const string Encrypted = "dpapi:";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>One of <see cref="AssistantSource"/>; null until the user set it up.</summary>
    public string? Source { get; init; }

    public string ClaudeModel { get; init; } = Assistant.ClaudeModel.All[0].Id;

    /// <summary>The key as it stands in the file; <see cref="ApiKey"/> is the readable one.</summary>
    public string? StoredKey { get; init; }

    public string LocalAddress { get; init; } = DefaultLocalAddress;

    public string? LocalModel { get; init; }

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(LocalApiSettings.DefaultPath)!, FileName);

    [JsonIgnore]
    public string? ApiKey => Reveal(StoredKey);

    [JsonIgnore]
    public bool IsReady => Source switch
    {
        AssistantSource.Claude => !string.IsNullOrEmpty(ApiKey),
        AssistantSource.Local => !string.IsNullOrEmpty(LocalModel) && IsAddress(LocalAddress),
        _ => false,
    };

    /// <summary>The model the next question goes to.</summary>
    [JsonIgnore]
    public string Model => Source == AssistantSource.Local ? LocalModel ?? string.Empty : ClaudeModel;

    public static bool IsAddress(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0;

    public AssistantSettings WithApiKey(string? key) => this with { StoredKey = string.IsNullOrWhiteSpace(key) ? null : Protect(key.Trim()) };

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
