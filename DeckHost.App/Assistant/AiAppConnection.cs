using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Core.Api;

namespace DeckHost.App.Assistant;

/// <summary>One thing for the user to do, with a text to copy for it.</summary>
/// <param name="Number">0 when it isn't one of several.</param>
/// <param name="ShowsCopy">Whether the text itself is shown too.</param>
public sealed record SetupStep(int Number, string Text, string? Copy = null, string CopyText = "", bool ShowsCopy = false)
{
    public bool HasNumber => Number > 0;

    public bool HasCopy => Copy is not null;
}

/// <summary>What DeckHost did for an app, and what is left for the user.</summary>
/// <param name="AppId">Its id in <c>api.json</c>.</param>
/// <param name="ToClipboard">What the next step pastes.</param>
internal sealed record AiAppSetup(string AppId, string Status, IReadOnlyList<SetupStep> Steps, string? ToClipboard = null);

/// <summary>
/// Gives an AI app of the user's own access to DeckHost, does as much of the setup there as it can, and opens it.
/// DeckHost never sees their sign-in, questions or answers there.
/// </summary>
internal sealed class AiAppConnection(LocalApiService api, IAiApps apps)
{
    internal static string FirstQuestion => T("Use DeckHost to tell me what is on my deck.");

    public LocalApiService Api => api;

    /// <summary>Whether the app has started DeckHost before.</summary>
    public bool HasConnected(AiApp app) => Known(app) is { } known && api.LastUsed(known.Id) is not null;

    /// <summary>Connects it and opens it when it can. Throws <see cref="AssistantException"/> with a text for the user.</summary>
    /// <param name="again">Goes through the setup, also when the app has connected before.</param>
    public async Task<AiAppSetup> ConnectAsync(AiApp app, bool again = false)
    {
        var program = await Task.Run(() => apps.Find(app)) ?? throw new AssistantException(NotInstalled(app));
        var access = await GiveAccessAsync(app);
        try
        {
            return await Task.Run(() =>
                app.IsByHand ? ByHand(app, access.Id)
                : app.DesktopScheme is not null ? OpenDesktop(app, program, access.Id, again)
                : app.ConfigFile is not null ? AddToFile(app, program, access.Id)
                : OpenTerminal(app, program, access.Id));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new AssistantException(T($"{app.Name} couldn't be connected: {ex.Message}"), ex);
        }
    }

    /// <summary>Notes where this DeckHost is, for the AI apps that start one from a note: it may have moved, or be another build.</summary>
    public static void NoteProgram(LocalApiService api)
    {
        try
        {
            Mcp.McpBridge.NoteProgram(api.Folder, LocalApiSettingsViewModel.ProgramPath);
            if (File.Exists(Path.Combine(api.Folder, ClaudeExtension.FileName)))
            {
                ClaudeExtension.NoteProgram(api.Folder, LocalApiSettingsViewModel.ProgramForAiApps(api));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // They then start the DeckHost that was noted before.
        }
    }

    private ApiApp? Known(AiApp wanted) => api.Settings.Apps.FirstOrDefault(app => string.Equals(app.Name, wanted.Name, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<SetupStep> Steps(params (string Text, string? Copy, string CopyText, bool Shows)[] steps) =>
        [.. steps.Select(static (step, index) => new SetupStep(index + 1, step.Text, step.Copy, step.CopyText, step.Shows))];

    private static (string, string?, string, bool) Do(string text) => (text, null, string.Empty, false);

    private static (string, string?, string, bool) Ask(string text) => (text, FirstQuestion, T("Copy the question"), true);

    private AiAppSetup OpenTerminal(AiApp app, string program, string appId)
    {
        Connect(app, program, appId);
        apps.Open(app, program, FirstQuestion);
        return new AiAppSetup(appId, T($"DeckHost is added to {app.Name}, and {app.Name} opens in a terminal window."), Steps(
            Do(T("Go to that window. The first time, sign in there with your account.")),
            Ask(T("Send this question there:")),
            Do(T($"If {app.Name} asks whether it may use DeckHost, allow it."))));
    }

    private AiAppSetup AddToFile(AiApp app, string file, string appId)
    {
        try
        {
            McpServersFile.Add(file, LocalApiSettingsViewModel.ProgramForAiApps(api), appId);
        }
        catch (JsonException)
        {
            return new AiAppSetup(appId, T($"DeckHost can't change {file} safely, so add this part yourself."), Steps(
                (T("Open that file and add this. If it already has mcpServers, add only the deckhost part to it:"), McpServersFile.Example(LocalApiSettingsViewModel.ProgramForAiApps(api), appId), T("Copy"), true),
                Do(T($"Save it and restart {app.Name}.")),
                Ask(T("Ask this in a new chat:"))));
        }

        return new AiAppSetup(appId, T($"DeckHost is added to {app.Name}."), Steps(
            Do(T($"If {app.Name} is open, close it completely. Then start it.")),
            Do(T($"If {app.Name} asks whether to use the new MCP server deckhost, turn it on. You also find it in its settings, under MCP.")),
            Ask(T("Ask this in a new chat:"))));
    }

    private AiAppSetup ByHand(AiApp app, string appId)
    {
        var program = LocalApiSettingsViewModel.ProgramForAiApps(api);
        var entry = McpServersFile.Example(program, appId);
        var status = T("DeckHost is ready for it. Now add DeckHost to the app:");
        return app == AiApp.Other
            ? new AiAppSetup(appId, status, Steps(
                Do(T("In the AI app's settings, look for “MCP servers”. Often there is a button that opens a file such as mcp.json.")),
                (T("If it opens a file, add this there, not in a chat. If the file already has mcpServers, add only the deckhost part to it:"), entry, T("Copy"), true),
                (T("If it asks for a command and arguments instead, use these:"), $"\"{program}\" {Mcp.McpHost.Argument} {appId}", T("Copy"), true),
                Do(T("Save, close the app completely and start it again.")),
                Ask(T("Ask this in a new chat:"))))
            : new AiAppSetup(appId, status, Steps(
                Do(T($"In {app.Name}, open the Program tab of the right sidebar and click Install → Edit mcp.json.")),
                (T("Add this there and save. If the file already has mcpServers, add only the deckhost part to it:"), entry, T("Copy"), true),
                Do(T("In the same tab, under Integrations, turn on mcp/deckhost.")),
                Ask(T("Load a model that can use tools, and ask:"))));
    }

    /// <summary>The company's desktop app has nearly the same name, so this says that it is another program and what to do with that one.</summary>
    private static string NotInstalled(AiApp app)
    {
        if (app.Command.Length == 0)
        {
            return T($"{app.Name} isn't installed on this computer. Get it first, then try again.");
        }

        return app.DesktopName == AiApp.ClaudeDesktop.Name && AiApp.ClaudeDesktop.WorksHere
            ? T($"{app.Name} isn't installed on this computer. It is a different program from {app.DesktopName}. If you have that one, choose “{AiApp.ClaudeDesktop.Title}” in the list. Otherwise get {app.Name} first.")
            : T($"{app.Name} isn't installed on this computer. It is a different program from the {app.DesktopName} desktop app. Get it first, or choose “{AiApp.Other.Title}” in the list to add DeckHost to the desktop app yourself.");
    }

    /// <summary>
    /// Only the user can install the extension. They choose the file in Claude's own settings: opening it with Claude (what
    /// a double click does) or dropping it on the window attaches it to a chat in some versions on Windows.
    /// Its settings have two layouts (support.claude.com/en/articles/10949351), so the steps name both. DeckHost doesn't write
    /// claude_desktop_config.json: its folder differs per install on Windows, and Claude has removed servers added to it.
    /// Once Claude has started DeckHost, this opens a chat.
    /// </summary>
    private AiAppSetup OpenDesktop(AiApp app, string program, string appId, bool again)
    {
        var extension = Path.Combine(api.Folder, ClaudeExtension.FileName);
        var changed = ClaudeExtension.Write(extension, LocalApiSettingsViewModel.ProgramForAiApps(api), appId, DateTimeOffset.UtcNow);
        if (!changed && !again && api.LastUsed(appId) is not null)
        {
            apps.Open(app, program, FirstQuestion);
            return new AiAppSetup(appId, T($"{app.Name} opens with a question filled in. Send it, and ask there from now on; your deck changes here."), []);
        }

        apps.Open(app, program, string.Empty);
        return new AiAppSetup(appId, T($"{app.Name} opens. Add DeckHost there once:"), Steps(
            Do(T("In Claude, open Settings → Desktop app and click Manage next to Extensions. If your Settings has no Desktop app, open Extensions there.")),
            Do(T("Click Advanced settings, then Install Extension….")),
            (OperatingSystem.IsMacOS()
                ? T("Claude asks for a file. Press ⌘⇧G, paste (⌘V) and press Enter twice. DeckHost has already copied where the file is:")
                : T("Claude asks for a file. Paste (Ctrl+V) in the box File name and press Enter. DeckHost has already copied where the file is:"), extension, T("Copy again"), true),
            Do(T("Click Install, and confirm. DeckHost made this extension on your computer, so Claude may say that it isn't verified.")),
            Do(T("Later, after each DeckHost update: quit Claude completely, also from the tray or menu bar, and open it again. Then it gets DeckHost's new tools."))), extension);
    }

    /// <summary>Turns the local API on and adds the app to it. What the user set for it before stays.</summary>
    private async Task<ApiApp> GiveAccessAsync(AiApp wanted)
    {
        var settings = api.Settings;
        var app = Known(wanted);
        if (app is { Access: ApiAccess.Webhooks })
        {
            throw new AssistantException(T($"{app.Name} may only call webhooks. Change that in DeckHost settings → Local API and AI."));
        }

        if (app is null || !settings.Enabled)
        {
            var known = app ??= ApiApp.Create(wanted.Name, ApiAccess.Change);
            await api.UpdateAsync(settings with { Enabled = true, Apps = [.. settings.Apps.Where(other => other.Id != known.Id), known] });
        }

        return api.Problem is { } problem ? throw new AssistantException(problem) : app;
    }

    /// <summary>Adds DeckHost to the app, in place of an older entry: DeckHost may have moved since.</summary>
    private void Connect(AiApp app, string program, string appId)
    {
        try
        {
            apps.Run(program, app.RemoveArguments);
        }
        catch (InvalidOperationException)
        {
            // It wasn't there yet.
        }

        apps.Run(program, app.AddArguments(LocalApiSettingsViewModel.ProgramForAiApps(api), appId));
    }
}
