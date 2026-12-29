namespace DeckHost.Plugin.AiSessions;

/// <summary>An AI coding agent whose sessions the plugin can show.</summary>
/// <param name="Id">What the hook command and the settings call it.</param>
/// <param name="ShortName">For a key, where there is little room.</param>
/// <param name="Color">The app's name on a key.</param>
/// <param name="CanAnswer">Whether a hook can answer exactly the permission requests the app would ask the user about.</param>
internal sealed record AgentApp(string Id, string Name, string ShortName, uint Color, bool CanAnswer)
{
    public static readonly AgentApp Claude = new("claude", "Claude Code", "Claude", 0xFFF0A07C, CanAnswer: true);
    public static readonly AgentApp Codex = new("codex", "Codex", "Codex", 0xFF8FD3FF, CanAnswer: true);

    /// <summary>Its permission hook runs for every tool call, also those it wouldn't ask about, so the deck only shows its status.</summary>
    public static readonly AgentApp Copilot = new("copilot", "GitHub Copilot CLI", "Copilot", 0xFFC4B5FD, CanAnswer: false);
    public static readonly AgentApp Cursor = new("cursor", "Cursor", "Cursor", 0xFFE2E8F0, CanAnswer: false);
    public static readonly AgentApp Antigravity = new("antigravity", "Google Antigravity", "Antigravity", 0xFF9AE6B4, CanAnswer: false);

    public static IReadOnlyList<AgentApp> All { get; } = [Claude, Codex, Copilot, Cursor, Antigravity];

    public static AgentApp? Find(string? id) => All.FirstOrDefault(app => app.Id == id);
}
