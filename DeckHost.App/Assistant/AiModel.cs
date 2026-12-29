using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>A tool the model wants to use.</summary>
/// <param name="Problem">Why its input can't be read; the model gets this back.</param>
internal sealed record AiCall(string Id, string Name, IReadOnlyDictionary<string, JsonElement> Input, string? Problem = null);

internal enum AiStop
{
    /// <summary>The answer is complete.</summary>
    Done,

    /// <summary>It waits for the tools it called.</summary>
    Calls,

    /// <summary>It got too long; calls in it are incomplete.</summary>
    TooLong,

    /// <summary>The conversation no longer fits the model.</summary>
    ChatFull,

    Declined,
}

internal sealed record AiAnswer(AiStop Stop, IReadOnlyList<AiCall> Calls);

/// <summary>
/// A conversation with one service. It keeps the history in the service's own form and only ever adds to it: services
/// tie a model's thinking to everything before it, and refuse a history that lost it.
/// </summary>
internal interface IAiModel : IDisposable
{
    /// <summary>Adds what the user asks, with what they are looking at.</summary>
    void AddQuestion(string question, string view);

    /// <summary>Lets the model answer; <paramref name="write"/> gets the text as it comes. Throws <see cref="AssistantException"/>.</summary>
    Task<AiAnswer> AnswerAsync(Action<string> write, CancellationToken cancellation);

    /// <summary>Adds what the tools answered, one result for each call.</summary>
    void AddResults(IReadOnlyList<(AiCall Call, CallToolResult Result)> results);
}

internal static class AiModel
{
    /// <param name="handler">Tests answer here; null for the network.</param>
    public static IAiModel Create(AssistantSettings settings, string instructions, IReadOnlyList<DeckTool> tools, HttpMessageHandler? handler = null) => settings.Service!.Protocol switch
    {
        AiProtocol.Claude => new ClaudeConversation(settings, instructions, tools, handler),
        AiProtocol.Responses => new ResponsesConversation(settings, instructions, tools, handler),
        _ => new ChatConversation(settings, instructions, tools, handler),
    };
}
