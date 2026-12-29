using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>
/// The Chat Completions API: Gemini, Mistral, DeepSeek, OpenRouter, other services and local servers. The answer comes
/// in pieces and goes back whole, with what a service adds to it: Gemini and DeepSeek refuse the next request when
/// their signature or reasoning is missing.
/// </summary>
internal sealed class ChatConversation : IAiModel
{
    /// <summary>What services add to an answer and want back: text to put together, and lists to join.</summary>
    private static readonly string[] AddedTexts = ["reasoning_content", "reasoning"];
    private const string AddedList = "reasoning_details";
    private const string AddedObject = "extra_content";

    private readonly AssistantSettings _settings;
    private readonly AiService _service;
    private readonly AiHttp _http;
    private readonly JsonArray _tools;
    private readonly List<JsonObject> _messages;

    public ChatConversation(AssistantSettings settings, string instructions, IReadOnlyList<DeckTool> tools, HttpMessageHandler? handler)
    {
        _settings = settings;
        _service = settings.Service!;
        _http = new AiHttp(settings, handler);
        _tools = new JsonArray([.. tools.Select(static tool => new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Function.Description, ["parameters"] = AiHttp.SchemaOf(tool) },
        })]);
        _messages = [Message("system", instructions)];
    }

    private static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };

    public void AddQuestion(string question, string view)
    {
        if (_service.WantsAnswerAfterTools && _messages[^1]["role"]!.GetValue<string>() == "tool")
        {
            _messages.Add(Message("assistant", "Stopped."));
        }

        _messages.Add(Message("user", $"{question}\n\n{view}"));
    }

    public async Task<AiAnswer> AnswerAsync(Action<string> write, CancellationToken cancellation)
    {
        var body = new JsonObject
        {
            ["model"] = _settings.Model,
            ["messages"] = new JsonArray([.. _messages.Select(static message => message.DeepClone())]),
            ["tools"] = _tools.DeepClone(),
            ["stream"] = true,
        };
        if (_service.MaxTokens is { } most)
        {
            body["max_tokens"] = most;
        }

        var text = new StringBuilder();
        var added = new Dictionary<string, StringBuilder>();
        var message = new JsonObject { ["role"] = "assistant" };
        var calls = new List<(int Index, JsonObject Call, StringBuilder Arguments)>();
        string? stop = null;
        await foreach (var part in _http.StreamAsync("chat/completions", body, cancellation))
        {
            if (!part.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                continue;
            }

            if (Text(choices[0], "finish_reason") is { Length: > 0 } reason)
            {
                stop = reason;
            }

            if (!choices[0].TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (Written(delta) is { Length: > 0 } more)
            {
                text.Append(more);
                write(more);
            }

            foreach (var name in AddedTexts)
            {
                if (Text(delta, name) is { } piece)
                {
                    (added.TryGetValue(name, out var whole) ? whole : added[name] = new StringBuilder()).Append(piece);
                }
            }

            if (delta.TryGetProperty(AddedList, out var details) && details.ValueKind == JsonValueKind.Array)
            {
                var list = message[AddedList] as JsonArray ?? [];
                foreach (var detail in details.EnumerateArray())
                {
                    list.Add(JsonNode.Parse(detail.GetRawText()));
                }

                message[AddedList] = list;
            }

            Keep(delta, message);
            if (delta.TryGetProperty("tool_calls", out var pieces) && pieces.ValueKind == JsonValueKind.Array)
            {
                foreach (var piece in pieces.EnumerateArray())
                {
                    Collect(piece, calls);
                }
            }
        }

        if (stop is null && calls.Count == 0 && text.Length == 0)
        {
            throw _http.BrokeOff();
        }

        if (stop == "length" && calls.Count > 0)
        {
            return new AiAnswer(AiStop.TooLong, []);
        }

        foreach (var (_, call, arguments) in calls)
        {
            var given = arguments.ToString();
            call["function"]!["arguments"] = string.IsNullOrWhiteSpace(given) ? "{}" : given;
        }

        foreach (var (name, whole) in added)
        {
            message[name] = whole.ToString();
        }

        if (text.Length > 0 || calls.Count > 0)
        {
            message["content"] = text.Length > 0 ? text.ToString() : null;
            if (calls.Count > 0)
            {
                message["tool_calls"] = new JsonArray([.. calls.Select(static call => call.Call)]);
            }

            _messages.Add(message);
        }

        // Not every server says "tool_calls" when there are any.
        return new AiAnswer(
            calls.Count > 0 ? AiStop.Calls : stop switch { "length" => AiStop.TooLong, "content_filter" => AiStop.Declined, _ => AiStop.Done },
            [.. calls.Select(static call => AiHttp.CallOf(call.Call["id"]!.GetValue<string>(), call.Call["function"]!["name"]!.GetValue<string>(), call.Arguments.ToString()))]);
    }

    /// <summary>Puts a piece of a call with the ones before it. Some services send whole calls that all have the same index, or none.</summary>
    private void Collect(JsonElement piece, List<(int Index, JsonObject Call, StringBuilder Arguments)> calls)
    {
        var id = Text(piece, "id");
        var index = piece.TryGetProperty("index", out var number) && number.TryGetInt32(out var given) ? given : id is { Length: > 0 } ? calls.Count : Math.Max(0, calls.Count - 1);
        var at = calls.FindLastIndex(call => call.Index == index);
        if (at < 0 || id is { Length: > 0 } && calls[at].Call["id"]!.GetValue<string>() != id)
        {
            // Nine letters and digits, which is the only form Mistral takes.
            calls.Add((index, new JsonObject { ["id"] = id is { Length: > 0 } ? id : $"call{_messages.Count % 1000:D3}{calls.Count % 100:D2}", ["type"] = "function", ["function"] = new JsonObject { ["name"] = string.Empty } }, new StringBuilder()));
            at = calls.Count - 1;
        }

        Keep(piece, calls[at].Call);
        if (piece.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
        {
            if (Text(function, "name") is { Length: > 0 } name)
            {
                calls[at].Call["function"]!["name"] = name;
            }

            if (function.TryGetProperty("arguments", out var arguments) && arguments.ValueKind != JsonValueKind.Null)
            {
                calls[at].Arguments.Append(arguments.ValueKind == JsonValueKind.String ? arguments.GetString() : arguments.GetRawText());
            }
        }
    }

    private static void Keep(JsonElement from, JsonObject to)
    {
        if (from.TryGetProperty(AddedObject, out var extra) && extra.ValueKind == JsonValueKind.Object)
        {
            to[AddedObject] = JsonNode.Parse(extra.GetRawText());
        }
    }

    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The text for the user: plain, a refusal, or (Mistral) a list with the thinking next to it.</summary>
    private static string? Written(JsonElement delta) =>
        delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? string.Concat(content.EnumerateArray().Where(static part => part.ValueKind == JsonValueKind.Object && Text(part, "type") == "text").Select(static part => Text(part, "text")))
            : Text(delta, "content") is { Length: > 0 } text ? text : Text(delta, "refusal");

    public void AddResults(IReadOnlyList<(AiCall Call, CallToolResult Result)> results) =>
        _messages.AddRange(results.Select(static item => new JsonObject { ["role"] = "tool", ["tool_call_id"] = item.Call.Id, ["content"] = AiHttp.TextOf(item.Result) }));

    public void Dispose() => _http.Dispose();
}
