using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.Assistant;

/// <summary>Asks a local model server which models it has. Ollama, LM Studio and llama.cpp all answer <c>/v1/models</c>.</summary>
internal static class LocalModels
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public static async Task<IReadOnlyList<string>> ListAsync(string address, HttpMessageHandler? handler = null, CancellationToken cancellation = default)
    {
        if (!AssistantSettings.IsAddress(address))
        {
            throw new AssistantException("That isn't an address; Ollama's is http://localhost:11434, LM Studio's http://localhost:1234.");
        }

        try
        {
            using var http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = !new Uri(address).IsLoopback }) { Timeout = Patience };
            using var document = JsonDocument.Parse(await http.GetStringAsync(address.TrimEnd('/') + "/v1/models", cancellation));
            var names = document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.EnumerateArray().Select(static model => model.TryGetProperty("id", out var id) ? id.GetString() : null).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
            return names.Count > 0 ? names : throw new AssistantException($"The server at {address} has no models yet. Download one in it first.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellation.IsCancellationRequested)
        {
            throw new AssistantException($"No model server answers at {address}. Start Ollama, LM Studio or your own server first.", ex);
        }
    }
}
