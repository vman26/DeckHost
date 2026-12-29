using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using DeckHost.Core.Api;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>The local API for the assistant in DeckHost's own window: the same routes without the network, also while the API is off.</summary>
internal sealed class InProcessDeckApi(LocalApi api) : IDeckApi
{
    private const int FirstError = 400;

    /// <summary>What the log calls it.</summary>
    private static readonly ApiApp Self = ApiApp.Create("Ask DeckHost", ApiAccess.Change);

    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    public async Task<CallToolResult> CallAsync(HttpMethod method, string path, object? body = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var parts = path.Split('?', 2);
        var query = parts.Length == 1 ? [] : parts[1].Split('&').Select(static pair => pair.Split('=', 2)).ToDictionary(static pair => pair[0], static pair => Uri.UnescapeDataString(pair.ElementAtOrDefault(1) ?? string.Empty));
        var request = new ApiRequest(
            method.Method,
            ["api", "v1", .. parts[0].Split('/').Select(Uri.UnescapeDataString)],
            query,
            NoHeaders,
            body is null ? string.Empty : JsonSerializer.Serialize(body, DeckHostApiClient.Json),
            FromThisComputer: true);
        var response = await api.HandleAsync(request, Self);
        if (response.Status >= FirstError)
        {
            return DeckHostApiClient.Failed(DeckHostApiClient.ErrorIn(Encoding.UTF8.GetString(response.Body)));
        }

        return new CallToolResult
        {
            Content = [response.ContentType.StartsWith("image/", StringComparison.Ordinal)
                ? ImageContentBlock.FromBytes(response.Body, response.ContentType)
                : new TextContentBlock { Text = Encoding.UTF8.GetString(response.Body) }],
        };
    }
}
