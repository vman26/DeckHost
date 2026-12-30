using System;
using System.Collections.Generic;
using System.Globalization;
using DeckHost.Contracts.Models;

namespace DeckHost.App.SystemPlugins;

/// <summary>
/// Sound App was an action of its own in 0.2.0-rc.1; App Volume does what it did. Its keys in profiles, backups and
/// shared profile files are read as App Volume.
/// </summary>
internal static class OldSoundApp
{
    internal const string ActionId = "media.sound-app";
    private const string PinnedKey = "app";

    /// <summary>The action that does what <paramref name="actionKey"/> did ("plugin:action", from the API).</summary>
    public static string UpgradeKey(string actionKey) =>
        string.Equals(actionKey, $"{SystemPluginSet.MediaPluginId}:{ActionId}", StringComparison.OrdinalIgnoreCase) ? $"{SystemPluginSet.MediaPluginId}:{AppVolumeAction.ActionId}" : actionKey;

    /// <summary>The same control as App Volume (pure); any other binding as it is.</summary>
    /// <param name="step">What one click of a Sound App knob changed: that was one setting for all of them.</param>
    public static ControlBinding Upgrade(ControlBinding binding, int step)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (binding.Action.PluginId != SystemPluginSet.MediaPluginId || binding.Action.ActionId != ActionId)
        {
            return binding;
        }

        var app = binding.Action.EffectiveSettings.Get(PinnedKey).Trim();
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AppVolumeAction.TargetKey] = app.Length == 0 ? AppVolumeAction.AnyApp : AppVolumeAction.ChosenApp,
        };
        if (app.Length > 0)
        {
            settings[AppVolumeAction.AppKey] = app;
            if (SoundAppDeck.IsKnob(binding.ControlId))
            {
                settings[AppVolumeAction.StepKey] = step.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                settings[AppVolumeAction.PressKey] = AppVolumeAction.PressVolumeKeys;
            }
        }

        return binding with { Action = binding.Action with { ActionId = AppVolumeAction.ActionId, ActionName = "App Volume", Settings = new ActionSettings(settings) } };
    }
}
