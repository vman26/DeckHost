using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Beta.Messages;
using DeckHost.App.Mcp;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>Claude, through the official SDK.</summary>
internal sealed class ClaudeConversation : IAiModel
{
    private const int MaxTokens = 32000;
    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    private readonly AnthropicClient _client;
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _instructions;
    private readonly List<BetaToolUnion> _tools;
    private readonly List<BetaMessageParam> _messages = [];

    public ClaudeConversation(AssistantSettings settings, string instructions, IReadOnlyList<DeckTool> tools, HttpMessageHandler? handler)
    {
        _model = settings.Model;
        _instructions = instructions;
        _tools = [.. tools.Select(static tool => (BetaToolUnion)new BetaTool
        {
            Name = tool.Name,
            Description = tool.Function.Description,
            InputSchema = InputSchema.FromRawUnchecked(tool.Function.JsonSchema.EnumerateObject().ToDictionary(static property => property.Name, static property => property.Value.Clone())),
        })];
        (_http, _client) = Connect(settings, handler);
    }

    /// <summary>Everything is set here, so nothing from the environment (another key, another address) is used by accident.</summary>
    private static (HttpClient Http, AnthropicClient Client) Connect(AssistantSettings settings, HttpMessageHandler? handler)
    {
        var http = new HttpClient(handler ?? new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        return (http, new AnthropicClient { HttpClient = http, BaseUrl = settings.Address, ApiKey = settings.ApiKey, AuthToken = null });
    }

    /// <summary>Checks the key and the model without asking the model anything (it costs nothing). Null when it works.</summary>
    public static async Task<string?> CheckAsync(AssistantSettings settings, HttpMessageHandler? handler, CancellationToken cancellation)
    {
        var (http, client) = Connect(settings, handler);
        using (http)
        using (client)
        {
            try
            {
                await client.Models.Retrieve(settings.Model, cancellationToken: cancellation);
                return null;
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested && Explain(ex) is { } problem)
            {
                return problem;
            }
        }
    }

    public void AddQuestion(string question, string view) => _messages.Add(new BetaUserMessageParam
    {
        Content = new List<BetaContentBlockParam> { new BetaTextBlockParam { Text = question }, new BetaTextBlockParam { Text = view } },
    });

    public async Task<AiAnswer> AnswerAsync(Action<string> write, CancellationToken cancellation)
    {
        var parameters = new MessageCreateParams
        {
            Model = _model,
            MaxTokens = MaxTokens,
            System = _instructions,
            Tools = _tools,
            Messages = _messages.ToList(),
            CacheControl = new BetaCacheControlEphemeral(),
            OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
        };
        if (ClaudeModel.All.Any(model => model.Id == _model && model.HasFallback))
        {
            // A question one model's safety check declines by mistake goes to another one in the same request.
            parameters = parameters with { Betas = [FallbackBeta], Fallbacks = new Default() };
        }

        BetaMessage message;
        try
        {
            var whole = new BetaMessageContentAggregator();
            await foreach (var part in _client.Beta.Messages.CreateStreaming(parameters, cancellation).CollectAsync(whole).WithCancellation(cancellation))
            {
                if (part.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text) && text.Text.Length > 0)
                {
                    write(text.Text);
                }
            }

            message = whole.Message();
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested && Explain(ex) is { } problem)
        {
            throw new AssistantException(problem, ex);
        }

        var calls = message.Content.Select(static block => block.TryPickToolUse(out var call) ? new AiCall(call.ID, call.Name, call.Input) : null).OfType<AiCall>().ToList();
        var stop = message.StopReason?.Raw();
        if (stop != "tool_use" && calls.Count > 0)
        {
            // Cut off in the middle of a call: neither run it nor send it back.
            return new AiAnswer(AiStop.TooLong, []);
        }

        if (message.Content.Count > 0)
        {
            _messages.Add(new BetaAssistantMessageParam { Content = message.Content.Select(static block => new BetaContentBlockParam(block.Json)).ToList() });
        }

        return new AiAnswer(stop switch
        {
            "tool_use" when calls.Count > 0 => AiStop.Calls,
            "refusal" => AiStop.Declined,
            "max_tokens" => AiStop.TooLong,
            "model_context_window_exceeded" => AiStop.ChatFull,
            _ => AiStop.Done,
        }, calls);
    }

    public void AddResults(IReadOnlyList<(AiCall Call, CallToolResult Result)> results) => _messages.Add(new BetaUserMessageParam
    {
        Content = results.Select(static item => (BetaContentBlockParam)new BetaToolResultBlockParam { ToolUseID = item.Call.Id, IsError = item.Result.IsError == true, Content = ContentOf(item.Result) }).ToList(),
    });

    private static BetaToolResultBlockParamContent ContentOf(CallToolResult result) => new List<Block>(result.Content.Select(static block => block switch
    {
        ImageContentBlock image => (Block)new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(image.DecodedData.Span), MediaType = MediaType.ImagePng } },
        TextContentBlock text => new BetaTextBlockParam { Text = text.Text },
        _ => new BetaTextBlockParam { Text = "(something that can't be shown)" },
    }));

    /// <summary>What to tell the user; null for an error nobody expected.</summary>
    private static string? Explain(Exception exception) => exception switch
    {
        AnthropicUnauthorizedException => AiProblems.WrongKey("Claude"),
        AnthropicForbiddenException or AnthropicNotFoundException => AiProblems.WrongModel("Claude"),
        AnthropicRateLimitException => AiProblems.Limit("Claude"),
        AnthropicOverloadedException or Anthropic5xxException => AiProblems.Busy("Claude"),
        AnthropicBadRequestException or AnthropicServiceException => AiProblems.Refused("Claude", exception.Message),
        AnthropicIOException or HttpRequestException or System.IO.IOException => AiProblems.Unreachable("Claude"),
        TaskCanceledException or TimeoutException => AiProblems.TooSlow("Claude"),
        AnthropicException => AiProblems.Unreadable("Claude"),
        _ => null,
    };

    public void Dispose()
    {
        _client.Dispose();
        _http.Dispose();
    }
}
