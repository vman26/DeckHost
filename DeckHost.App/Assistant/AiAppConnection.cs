using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Core.Api;

namespace DeckHost.App.Assistant;

/// <summary>
/// For users with a plan (ChatGPT, Claude, …) instead of an API key: gives the plan's own app access to DeckHost and
/// opens it. DeckHost never sees their sign-in, questions or answers there.
/// </summary>
internal sealed class AiAppConnection(LocalApiService api, IAiApps apps)
{
    internal const string FirstQuestion = "Use DeckHost to tell me what is on my deck.";

    /// <summary>Connects and opens it, and says what comes next. Throws <see cref="AssistantException"/> with a text for the user.</summary>
    public async Task<string> OpenAsync(AiApp app)
    {
        var program = await Task.Run(() => apps.Find(app)) ?? throw new AssistantException(NotInstalled(app));
        var access = await GiveAccessAsync(app);
        try
        {
            return await Task.Run(() =>
            {
                if (app.DesktopScheme is not null)
                {
                    return OpenDesktop(app, program, access.Id);
                }

                Connect(app, program, access.Id);
                apps.Open(app, program, FirstQuestion);
                return $"{app.Name} opens in a terminal. Ask there; your deck changes here.";
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new AssistantException($"{app.Name} couldn't be opened: {ex.Message}", ex);
        }
    }

    /// <summary>The company's desktop app has nearly the same name, so this says that it is another program and what to do with that one.</summary>
    private static string NotInstalled(AiApp app)
    {
        if (app.DesktopScheme is not null)
        {
            return T($"{app.Name} isn't installed on this computer. Get it first, then try again.");
        }

        return app.DesktopName == AiApp.ClaudeDesktop.Name && AiApp.ClaudeDesktop.WorksHere
            ? T($"{app.Name} isn't installed on this computer. It is a different program from {app.DesktopName}. If you have that one, choose “{AiApp.ClaudeDesktop.Title}” in the list above. Otherwise get {app.Name} first.")
            : T($"{app.Name} isn't installed on this computer. It is a different program from the {app.DesktopName} desktop app. Get it first, or add DeckHost to the desktop app yourself: DeckHost settings → Local API and AI.");
    }

    /// <summary>The first time Claude shows the extension, which only the user can install. Once it has started DeckHost, it opens a chat.</summary>
    private string OpenDesktop(AiApp app, string program, string appId)
    {
        var extension = Path.Combine(api.Folder, ClaudeExtension.FileName);
        var changed = ClaudeExtension.Write(extension, LocalApiSettingsViewModel.ProgramPath, appId, DateTimeOffset.UtcNow);
        if (!changed && api.LastUsed(appId) is not null)
        {
            apps.Open(app, program, FirstQuestion);
            return T($"{app.Name} opens with a question filled in. Send it, and ask there from now on; your deck changes here.");
        }

        try
        {
            apps.OpenFile(extension);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            throw new AssistantException(T($"{app.Name} didn't open DeckHost's extension. In {app.Name}, open Settings → Extensions and drag this file onto the page: {extension}"), ex);
        }

        return T($"{app.Name} asks whether to install DeckHost. Click Install there, then come back and click Open {app.Name} again.");
    }

    /// <summary>Turns the local API on and adds the app to it. What the user set for it before stays.</summary>
    private async Task<ApiApp> GiveAccessAsync(AiApp wanted)
    {
        var settings = api.Settings;
        var app = settings.Apps.FirstOrDefault(app => string.Equals(app.Name, wanted.Name, StringComparison.OrdinalIgnoreCase));
        if (app is { Access: ApiAccess.Webhooks })
        {
            throw new AssistantException($"{app.Name} may only call webhooks. Change that in DeckHost settings → Local API and AI.");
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

        apps.Run(program, app.AddArguments(LocalApiSettingsViewModel.ProgramPath, appId));
    }
}
