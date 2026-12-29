using System;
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

    /// <summary>Connects and opens it. Throws <see cref="AssistantException"/> with a text for the user.</summary>
    public async Task OpenAsync(AiApp app)
    {
        var program = await Task.Run(() => apps.Find(app)) ?? throw new AssistantException($"{app.Name} isn't installed on this computer. Get it first, then try again.");
        var access = await GiveAccessAsync(app);
        try
        {
            await Task.Run(() =>
            {
                Connect(app, program, access.Id);
                apps.Open(app, program, FirstQuestion);
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            throw new AssistantException($"{app.Name} couldn't be opened: {ex.Message}", ex);
        }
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
