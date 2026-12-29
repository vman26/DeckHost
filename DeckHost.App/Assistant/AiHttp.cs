using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>Requests to a service with OpenAI's API, or one made after it. Every failure is an <see cref="AssistantException"/> for the user.</summary>
internal sealed class AiHttp(AssistantSettings settings, HttpMessageHandler? handler) : IDisposable
{
    private const string EndOfStream = "[DONE]";

    /// <summary>Waits before another try when a service is busy.</summary>
    private static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)];

    private static readonly string[] ChatFullWords = ["context_length", "context length", "maximum context", "exceed_context_size", "context size"];

    /// <summary>Parts of names of models that don't chat.</summary>
    private static readonly string[] OtherKinds = ["embed", "tts", "whisper", "image", "audio", "realtime", "transcribe", "moderation", "live", "ocr", "video", "imagine", "robotics"];

    private readonly AiService _service = settings.Service!;

    // A local server on this computer never goes through a proxy. Models can think for minutes; the user has Stop.
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { UseProxy = !new Uri(settings.Address).IsLoopback, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The service in a sentence.</summary>
    private string Name => _service.HasAddress ? $"The server at {new Uri(settings.Address).Host}" : _service.Name.Split(" (")[0];

    /// <summary>Sends a request and returns the events of the answer as they come.</summary>
    public async IAsyncEnumerable<JsonElement> StreamAsync(string path, JsonObject body, [EnumeratorCancellation] CancellationToken cancellation)
    {
        var text = body.ToJsonString();
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Url(path)) { Content = new StringContent(text, Encoding.UTF8, "application/json") }, cancellation);
        await using var events = SseParser.Create(await response.Content.ReadAsStreamAsync(cancellation)).EnumerateAsync(cancellation).GetAsyncEnumerator(cancellation);
        while (await Guard(async () => await events.MoveNextAsync(), cancellation) && events.Current.Data != EndOfStream)
        {
            if (events.Current.Data.Length > 0)
            {
                yield return Parse(events.Current.Data);
            }
        }
    }

    private JsonElement Parse(string text)
    {
        try
        {
            var data = JsonElement.Parse(text);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("error", out var error) && error.ValueKind is JsonValueKind.Object or JsonValueKind.String)
            {
                throw Failed(ReasonIn(text));
            }

            return data;
        }
        catch (JsonException ex)
        {
            throw new AssistantException(AiProblems.Unreadable(Name), ex);
        }
    }

    /// <summary>The service broke off its answer with a reason.</summary>
    public AssistantException Failed(string reason) => new(IsChatFull(reason) ? ChatFull() : AiProblems.Refused(Name, reason));

    public AssistantException BrokeOff() => new(AiProblems.Unreadable(Name));

    /// <summary>The models that can chat and use tools, newest first when the service says how old they are. Also shows that the key works.</summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellation)
    {
        if (_service.KeyCheck is { } check)
        {
            (await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Url(check)), cancellation)).Dispose();
        }

        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Url("models")), cancellation);
        var text = await Guard(() => response.Content.ReadAsStringAsync(cancellation), cancellation);
        var list = Parse(text);
        if (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new AssistantException(AiProblems.Unreadable(Name));
        }

        var models = data.EnumerateArray()
            .Where(static model => model.ValueKind == JsonValueKind.Object && TextOf(model, "id") is not null && CanUseTools(model))
            .Select(static model => (Id: TextOf(model, "id")!, Created: model.TryGetProperty("created", out var created) && created.TryGetInt64(out var time) ? time : 0))
            .Select(static model => model with { Id = model.Id.StartsWith("models/", StringComparison.Ordinal) ? model.Id["models/".Length..] : model.Id })
            .Where(model => _service.HasAddress || (_service.Models.Count == 0 || _service.Models.Any(start => model.Id.StartsWith(start, StringComparison.Ordinal))) && !OtherKinds.Any(kind => model.Id.Contains(kind, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(model => _service.IsLocal ? 0 : model.Created).ThenBy(static model => model.Id, StringComparer.OrdinalIgnoreCase)
            .Select(static model => model.Id).Distinct().ToList();
        return models.Count > 0 ? models : throw new AssistantException(_service.IsLocal ? $"{Name} has no models yet. Download one in it first." : $"{Name} lists no models this key can use.");
    }

    /// <summary>False only when the service says so (Mistral, OpenRouter).</summary>
    private static bool CanUseTools(JsonElement model) =>
        !(model.TryGetProperty("capabilities", out var can) && can.ValueKind == JsonValueKind.Object && can.TryGetProperty("function_calling", out var calls) && calls.ValueKind == JsonValueKind.False) &&
        !(model.TryGetProperty("supported_parameters", out var takes) && takes.ValueKind == JsonValueKind.Array && !takes.EnumerateArray().Any(static name => name.ValueKind == JsonValueKind.String && name.GetString() == "tools"));

    private static string? TextOf(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>An address without a path gets the usual one, so the address a local server shows works as it is.</summary>
    private Uri Url(string path)
    {
        var address = settings.Address.TrimEnd('/');
        return new Uri($"{address}{(_service.HasAddress && new Uri(address).AbsolutePath == "/" ? "/v1" : string.Empty)}/{path}");
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> create, CancellationToken cancellation)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = create();
            if (_service.Key != AiKey.None && settings.ApiKey is { Length: > 0 } key)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }

            var response = await Guard(() => _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation), cancellation);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                var reason = ReasonIn(await Guard(() => response.Content.ReadAsStringAsync(cancellation), cancellation));
                var isBusy = (int)response.StatusCode is 429 or >= 500 && !reason.Contains("quota", StringComparison.OrdinalIgnoreCase) && !_service.IsLocal;
                if (!isBusy || attempt >= Pauses.Length)
                {
                    throw new AssistantException(Explain(response.StatusCode, reason));
                }
            }

            await Task.Delay(Pauses[attempt], cancellation);
        }
    }

    private async Task<T> Guard<T>(Func<Task<T>> work, CancellationToken cancellation)
    {
        try
        {
            return await work();
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            throw new AssistantException(_service.IsLocal ? $"Nothing answers at {settings.Address}. Start Ollama, LM Studio or your own server first." : AiProblems.Unreachable(Name), ex);
        }
    }

    private string Explain(HttpStatusCode status, string reason) => status switch
    {
        _ when IsChatFull(reason) => ChatFull(),
        HttpStatusCode.Unauthorized => AiProblems.WrongKey(Name),
        HttpStatusCode.BadRequest or HttpStatusCode.Forbidden when reason.Contains("api key", StringComparison.OrdinalIgnoreCase) => AiProblems.WrongKey(Name),
        HttpStatusCode.NotFound when _service.HasAddress => $"{Name} doesn't know {(settings.Model.Length > 0 ? $"the model {settings.Model}" : "this address")}, or doesn't work with DeckHost. ({AiProblems.Short(reason)})",
        HttpStatusCode.Forbidden or HttpStatusCode.NotFound => AiProblems.WrongModel(Name),
        HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests => AiProblems.Limit(Name),
        >= HttpStatusCode.InternalServerError when !_service.IsLocal => AiProblems.Busy(Name),
        _ when _service.IsLocal => $"The local model couldn't take the request. It needs to support tools and a context of at least 16,000 tokens. ({AiProblems.Short(reason)})",
        _ => AiProblems.Refused(Name, reason),
    };

    private static bool IsChatFull(string reason) => ChatFullWords.Any(word => reason.Contains(word, StringComparison.OrdinalIgnoreCase));

    private string ChatFull() => _service.IsLocal ? "This chat got too long for the model. Start a new chat, or give the model a longer context (at least 16,000 tokens) in its server." : AssistantTexts.ChatFull;

    /// <summary>The sentence in an error, whichever way the service wraps it.</summary>
    internal static string ReasonIn(string text)
    {
        try
        {
            var error = JsonElement.Parse(text);
            if (error.ValueKind == JsonValueKind.Array && error.GetArrayLength() > 0)
            {
                error = error[0];
            }

            while (error.ValueKind == JsonValueKind.Object)
            {
                var code = TextOf(error, "code") ?? TextOf(error, "type");
                if (TextOf(error, "message") is { } message)
                {
                    return code is null || message.Contains(code, StringComparison.OrdinalIgnoreCase) ? message : $"{message} ({code})";
                }

                if (!error.TryGetProperty("error", out var inner) && !error.TryGetProperty("detail", out inner))
                {
                    break;
                }

                error = inner;
            }

            return error.ValueKind == JsonValueKind.String ? error.GetString()! : error.GetRawText();
        }
        catch (JsonException)
        {
            return text;
        }
    }

    /// <summary>
    /// The tool's input as every service takes it: DeckHost's own has "text or nothing" types and references between
    /// its parts, which some refuse. Leaving a value out means the same as nothing.
    /// </summary>
    internal static JsonNode SchemaOf(DeckTool tool)
    {
        var root = JsonNode.Parse(tool.Function.JsonSchema.GetRawText())!;
        return Simple(root, root);
    }

    private static JsonNode Simple(JsonNode node, JsonNode root)
    {
        if (node is JsonArray list)
        {
            return new JsonArray([.. list.Select(item => item is null ? null : Simple(item, root))]);
        }

        if (node is not JsonObject part)
        {
            return node.DeepClone();
        }

        if (part["$ref"]?.GetValue<string>() is { } reference)
        {
            var target = reference.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries).Aggregate(root, static (at, step) => at is JsonArray array ? array[int.Parse(step, System.Globalization.CultureInfo.InvariantCulture)]! : at[step]!);
            var copy = Simple(target, root);
            if (part["description"] is { } description)
            {
                copy["description"] = description.DeepClone();
            }

            return copy;
        }

        var simple = new JsonObject();
        foreach (var (name, value) in part)
        {
            if (value is null)
            {
                continue;
            }

            simple[name] = name == "type" && value is JsonArray types ? types.First(static type => type!.GetValue<string>() != "null")!.DeepClone() : Simple(value, root);
        }

        return simple;
    }

    /// <summary>The input of a call, with why it can't be read when the model wrote something else than JSON.</summary>
    internal static AiCall CallOf(string id, string name, string arguments)
    {
        try
        {
            var input = JsonElement.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            if (input.ValueKind == JsonValueKind.Object)
            {
                // Some models write null for what they leave out.
                return new AiCall(id, name, input.EnumerateObject().Where(static property => property.Value.ValueKind != JsonValueKind.Null).GroupBy(static property => property.Name).ToDictionary(static group => group.Key, static group => group.Last().Value));
            }
        }
        catch (JsonException)
        {
            // Below.
        }

        return new AiCall(id, name, new Dictionary<string, JsonElement>(), "The input isn't a JSON object.");
    }

    internal static string TextOf(CallToolResult result)
    {
        var text = string.Join("\n", result.Content.Select(static block => block is TextContentBlock { Text: var text } ? text : "(something that can't be shown)"));
        return result.IsError == true ? $"Error: {text}" : text;
    }

    public void Dispose() => _http.Dispose();
}
