using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.Core.Api;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Mcp;

/// <summary>
/// Calls the local API of the running DeckHost for an AI tool. It reads <c>api.json</c> for every call, so it follows
/// a new port or a changed access, and says what to do when the API is off or DeckHost isn't running.
/// </summary>
internal sealed class DeckHostApiClient(string settingsPath, string? appId) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    // Straight to this computer, never through a proxy.
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>The answer as a tool result: JSON as text, a picture as an image, a refusal as an error the assistant can read.</summary>
    public async Task<CallToolResult> CallAsync(HttpMethod method, string path, object? body = null, CancellationToken cancellation = default)
    {
        var settings = LocalApiSettings.Load(settingsPath);
        if (!settings.Enabled)
        {
            return Failed("DeckHost's local API is off. Ask the user to turn it on in DeckHost settings → Local API and AI.");
        }

        if (settings.FindApp(appId) is not { } app)
        {
            return Failed("The user hasn't given this app access to DeckHost, or removed it. Ask them to add it in DeckHost settings → Local API and AI and to copy the new MCP configuration from there.");
        }

        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{settings.Port}/api/v1/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", app.Key);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType is { } type && type.StartsWith("image/", StringComparison.Ordinal))
            {
                return new CallToolResult { Content = [ImageContentBlock.FromBytes(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false), type)] };
            }

            var text = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? new CallToolResult { Content = [new TextContentBlock { Text = text }] } : Failed(ErrorIn(text));
        }
        catch (HttpRequestException)
        {
            return Failed("DeckHost isn't running, or its local API couldn't start. Ask the user to start DeckHost; its settings → Local API and AI say what is wrong.");
        }
        catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return Failed("DeckHost didn't answer in time.");
        }
    }

    private static string ErrorIn(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.GetProperty("error").GetString() ?? text;
        }
        catch (Exception ex) when (ex is JsonException or System.Collections.Generic.KeyNotFoundException or InvalidOperationException)
        {
            return text;
        }
    }

    private static CallToolResult Failed(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    public void Dispose() => _http.Dispose();
}
