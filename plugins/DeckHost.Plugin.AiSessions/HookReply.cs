namespace DeckHost.Plugin.AiSessions;

/// <summary>What a hook prints. Each app reads its own shape; without a decision the app goes on as if there were no hook.</summary>
internal static class HookReply
{
    public const string None = "{}";
    public const string CursorPrompt = """{"continue":true}""";
    public const string AntigravityStop = """{"decision":"stop"}""";
    public const string Allow = """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}""";
    public const string Deny = """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"The user denied this on their deck."}}}""";

    /// <summary>The same as the relay scripts print while DeckHost isn't running (<see cref="HookRelay"/>).</summary>
    public static string Neutral(string app, string eventName) => (app, eventName) switch
    {
        ("cursor", "beforeSubmitPrompt") => CursorPrompt,
        ("antigravity", "Stop") => AntigravityStop,
        _ => None,
    };
}
