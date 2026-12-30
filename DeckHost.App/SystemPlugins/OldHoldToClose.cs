using System;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.App.SystemPlugins;

/// <summary>
/// Before 0.2.0 Launch App had a setting "Hold the key to close it". Now holding is a row of the list
/// in Setup, so such a key is read as one with Launch App under Press and one that closes under Hold.
/// </summary>
internal static class OldHoldToClose
{
    internal const string Key = "holdToClose";

    /// <summary>The same control with both as steps (pure); any other binding as it is.</summary>
    /// <param name="workflow">The built-in Workflow action, which such a list is saved as.</param>
    public static ControlBinding Upgrade(ControlBinding binding, ActionReference workflow)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var settings = binding.Action.EffectiveSettings;
        if (binding.ActionKind != ProfileActionKind.Single || binding.Action.PluginId != SystemPluginSet.SystemControlsPluginId || binding.Action.ActionId != LaunchAppAction.ActionId ||
            !settings.GetBool(Key) || settings.Get(DeckActionBase.TriggerKey, "press") != "press")
        {
            return binding;
        }

        var start = binding.Action with { Settings = settings.With(Key, null) };
        var list = new KeyList
        {
            Press = [new KeyListStep(start)],
            Hold = [new KeyListStep(start with { Settings = start.EffectiveSettings.With(LaunchAppAction.DoesKey, LaunchAppAction.Closes) })],
        };

        // It only reacted to a press, not to the turns of a knob.
        return binding with { ActionKind = ProfileActionKind.Workflow, Action = workflow, Workflow = list.ToWorkflow(InputCapabilities.Press) };
    }
}
