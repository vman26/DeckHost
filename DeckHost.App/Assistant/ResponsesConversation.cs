using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>
/// The Responses API of OpenAI and xAI. DeckHost asks them not to store the conversation, so it sends the whole of it
/// each time, with the model's reasoning, which only the service can read.
/// </summary>
internal sealed class ResponsesConversation(AssistantSettings settings, string instructions, IReadOnlyList<DeckTool> tools, HttpMessageHandler? handler) : IAiModel
{
    private const string Reasoning = "reasoning.encrypted_content";

    private readonly AiHttp _http = new(settings, handler);
    private readonly bool _seesPictures = settings.Service!.SeesPictures;
    private readonly List<JsonNode> _items = [];
    private readonly JsonArray _tools = new([.. tools.Select(static tool => new JsonObject
    {
        ["type"] = "function",
        ["name"] = tool.Name,
        ["description"] = tool.Function.Description,
        ["parameters"] = AiHttp.SchemaOf(tool),
        ["strict"] = false,
    })]);

    public void AddQuestion(string question, string view) => _items.Add(new JsonObject { ["role"] = "user", ["content"] = $"{question}\n\n{view}" });

    public async Task<AiAnswer> AnswerAsync(Action<string> write, CancellationToken cancellation)
    {
        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["instructions"] = instructions,
            ["input"] = new JsonArray([.. _items.Select(static item => item.DeepClone())]),
            ["tools"] = _tools.DeepClone(),
            ["store"] = false,
            ["include"] = new JsonArray(Reasoning),
            ["stream"] = true,
        };
        var items = new List<JsonElement>();
        JsonElement? end = null;
        await foreach (var part in _http.StreamAsync("responses", body, cancellation))
        {
            switch (Text(part, "type"))
            {
                case "response.output_text.delta" or "response.refusal.delta" when Text(part, "delta") is { Length: > 0 } more:
                    write(more);
                    break;
                case "response.output_item.done":
                    items.Add(part.GetProperty("item"));
                    break;
                case "response.completed" or "response.incomplete":
                    end = part.GetProperty("response");
                    break;
                case "response.failed":
                    throw _http.Failed(AiHttp.ReasonIn(part.GetProperty("response").GetRawText()));
                case "error":
                    throw _http.Failed(AiHttp.ReasonIn(part.GetRawText()));
            }
        }

        if (end is not { } response)
        {
            throw _http.BrokeOff();
        }

        var cut = response.TryGetProperty("incomplete_details", out var details) && details.ValueKind == JsonValueKind.Object ? Text(details, "reason") : null;
        var calls = items.Where(static item => Text(item, "type") == "function_call").ToList();
        if (cut is not null)
        {
            // Reasoning or a call without its end can't go back.
            return new AiAnswer(cut == "content_filter" ? AiStop.Declined : AiStop.TooLong, []);
        }

        _items.AddRange(items.Select(static item => JsonNode.Parse(item.GetRawText())!));
        return new AiAnswer(calls.Count > 0 ? AiStop.Calls : AiStop.Done, [.. calls.Select(static call => AiHttp.CallOf(Text(call, "call_id")!, Text(call, "name")!, Text(call, "arguments") ?? string.Empty))]);
    }

    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void AddResults(IReadOnlyList<(AiCall Call, CallToolResult Result)> results) =>
        _items.AddRange(results.Select(item => new JsonObject { ["type"] = "function_call_output", ["call_id"] = item.Call.Id, ["output"] = OutputOf(item.Result) }));

    private JsonNode OutputOf(CallToolResult result) => _seesPictures && result.Content.OfType<ImageContentBlock>().Any()
        ? new JsonArray([.. result.Content.Select(static block => block is ImageContentBlock image
            ? new JsonObject { ["type"] = "input_image", ["image_url"] = $"data:{image.MimeType};base64,{Convert.ToBase64String(image.DecodedData.Span)}" }
            : new JsonObject { ["type"] = "input_text", ["text"] = (block as TextContentBlock)?.Text ?? string.Empty })])
        : AiHttp.TextOf(result);

    public void Dispose() => _http.Dispose();
}
