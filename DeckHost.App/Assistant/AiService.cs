using System;
using System.Collections.Generic;
using System.Linq;

namespace DeckHost.App.Assistant;

/// <summary>How a service takes requests.</summary>
internal enum AiProtocol
{
    /// <summary>Anthropic's Messages API, through its own SDK.</summary>
    Claude,

    /// <summary>OpenAI's Responses API: the only one its newest models use tools through.</summary>
    Responses,

    /// <summary>The Chat Completions API that nearly every other service and local server has.</summary>
    ChatCompletions,
}

internal enum AiKey
{
    Needed,
    Optional,
    None,
}

/// <summary>A service the assistant can ask, in the user's own account.</summary>
/// <param name="Company">Who gets the questions and the bill.</param>
/// <param name="Address">Where its API is; the suggestion when <paramref name="HasAddress"/>.</param>
/// <param name="KeyPage">Where the user makes a key.</param>
/// <param name="Preferred">Models to suggest, best first, by the start of their name. The list itself comes from the service.</param>
internal sealed record AiService(string Id, string Name, string Company, string Address, AiProtocol Protocol, string? KeyPage, IReadOnlyList<string> Preferred)
{
    public const string ClaudeId = "claude";
    public const string OpenAiId = "openai";
    public const string OtherId = "other";
    public const string LocalId = "local";

    public AiKey Key { get; init; } = AiKey.Needed;

    /// <summary>The user fills in the address.</summary>
    public bool HasAddress { get; init; }

    /// <summary>Tool results may hold pictures. Elsewhere that is up to the model, and one that can't refuses the whole request.</summary>
    public bool SeesPictures { get; init; }

    /// <summary>What a name of a model that can chat and use tools starts with, where the service lists others too.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>The longest answer to ask for; null for the service's own limit.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>A page that only opens with a valid key, for a service whose list of models is public.</summary>
    public string? KeyCheck { get; init; }

    /// <summary>It refuses a question right after a tool's answer (after the user stopped it).</summary>
    public bool WantsAnswerAfterTools { get; init; }

    public bool IsLocal => Id == LocalId;

    /// <summary>In the order of the list: the services by name, then the ones with an address.</summary>
    public static IReadOnlyList<AiService> All { get; } =
    [
        new(ClaudeId, "Claude", "Anthropic", "https://api.anthropic.com", AiProtocol.Claude, "https://platform.claude.com/settings/keys", []) { SeesPictures = true },
        new("deepseek", "DeepSeek", "DeepSeek", "https://api.deepseek.com", AiProtocol.ChatCompletions, "https://platform.deepseek.com/api_keys", ["deepseek-v4-pro", "deepseek-flash"]),
        new("gemini", "Google Gemini", "Google", "https://generativelanguage.googleapis.com/v1beta/openai", AiProtocol.ChatCompletions, "https://aistudio.google.com/apikey", ["gemini-helium", "gemini-4-carbon", "gemini-3.8-flash", "gemini-4"]) { Models = ["gemini-"] },
        new("grok", "Grok", "xAI", "https://api.grok.com/v1", AiProtocol.Responses, "https://console.x.ai", ["grok-4.7", "grok-4"]) { Models = ["grok-"] },
        new("mistral", "Mistral", "Mistral AI", "https://api.mistral.ai/v1", AiProtocol.ChatCompletions, "https://console.mistral.ai/api-keys", ["mistral-large-latest", "mistral-large", "mistral-medium"]) { WantsAnswerAfterTools = true },
        new(OpenAiId, "OpenAI (ChatGPT)", "OpenAI", "https://api.openai.com/v1", AiProtocol.Responses, "https://platform.openai.com/api-keys", ["gpt-6.2-sol", "gpt-6.3-astra", "gpt-6"]) { SeesPictures = true, Models = ["gpt-5", "gpt-6", "gpt-7"] },
        new("openrouter", "OpenRouter (hundreds of models)", "OpenRouter", "https://openrouter.ai/api/v1", AiProtocol.ChatCompletions, "https://openrouter.ai/settings/keys", ["openrouter/auto"]) { MaxTokens = 16000, KeyCheck = "key" },
        new(OtherId, "Another service", "the service you fill in", "https://", AiProtocol.ChatCompletions, null, []) { Key = AiKey.Optional, HasAddress = true },
        new(LocalId, "A model on your computer", "the server you fill in", "http://localhost:11434", AiProtocol.ChatCompletions, null, []) { Key = AiKey.None, HasAddress = true, MaxTokens = 8000 },
    ];

    public static AiService? Find(string? id) => All.FirstOrDefault(service => service.Id == id);

    /// <summary>The model to suggest from what the service has.</summary>
    public string? Suggest(IReadOnlyList<string> models) => Preferred
        .Select(wanted => models.FirstOrDefault(model => model == wanted) ?? models.FirstOrDefault(model => model.StartsWith(wanted, StringComparison.Ordinal)))
        .FirstOrDefault(static model => model is not null) ?? models.FirstOrDefault();
}
