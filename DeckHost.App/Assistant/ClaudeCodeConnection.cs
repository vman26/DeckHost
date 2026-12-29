using System;
using System.Linq;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Core.Api;

namespace DeckHost.App.Assistant;

/// <summary>
/// "Open in Claude": gives the user's own Claude Code access to DeckHost and opens it. Users with a Claude plan ask
/// there, since other apps may not use that plan. DeckHost never sees their sign-in, questions or answers.
/// </summary>
internal sealed class ClaudeCodeConnection(LocalApiService api, IClaudeCode claude)
{
    /// <summary>The app in the list of DeckHost settings → Local API and AI.</summary>
    internal const string AppName = "Claude Code";

    /// <summary>DeckHost's name in Claude Code, the same as in the command that the settings page copies.</summary>
    internal const string ServerName = "deckhost";

    internal const string FirstQuestion = "Use DeckHost to tell me what is on my deck.";

    /// <summary>Connects and opens it. Throws <see cref="AssistantException"/> with a text for the user.</summary>
    public async Task OpenAsync()
    {
        var program = await Task.Run(claude.Find) ?? throw new AssistantException("Claude Code isn't installed on this computer. Get it first, then click Open in Claude again.");
        var app = await GiveAccessAsync();
        try
        {
            await Task.Run(() =>
            {
                Connect(program, app.Id);
                claude.Open(program, FirstQuestion);
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            throw new AssistantException($"Claude Code couldn't be opened: {ex.Message}", ex);
        }
    }

    /// <summary>Turns the local API on and adds Claude Code to it. What the user set for it before stays.</summary>
    private async Task<ApiApp> GiveAccessAsync()
    {
        var settings = api.Settings;
        var app = settings.Apps.FirstOrDefault(static app => string.Equals(app.Name, AppName, StringComparison.OrdinalIgnoreCase));
        if (app is { Access: ApiAccess.Webhooks })
        {
            throw new AssistantException($"{app.Name} may only call webhooks. Change that in DeckHost settings → Local API and AI.");
        }

        if (app is null || !settings.Enabled)
        {
            var known = app ??= ApiApp.Create(AppName, ApiAccess.Change);
            await api.UpdateAsync(settings with { Enabled = true, Apps = [.. settings.Apps.Where(other => other.Id != known.Id), known] });
        }

        return api.Problem is { } problem ? throw new AssistantException(problem) : app;
    }

    /// <summary>Adds DeckHost to Claude Code, in place of an older entry: DeckHost may have moved since.</summary>
    private void Connect(string program, string appId)
    {
        try
        {
            claude.Run(program, ["mcp", "remove", "--scope", "user", ServerName]);
        }
        catch (InvalidOperationException)
        {
            // It wasn't there yet.
        }

        claude.Run(program, ["mcp", "add", "--scope", "user", ServerName, "--", LocalApiSettingsViewModel.ProgramPath, McpHost.Argument, appId]);
    }
}
