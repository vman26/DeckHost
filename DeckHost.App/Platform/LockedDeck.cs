using System;
using System.Threading;
using DeckHost.Contracts.Models;
using DeckHost.Core.Models;

namespace DeckHost.App.Platform;

/// <summary>What the devices do while the computer is locked (<see cref="AppSettingsData.WhenLocked"/>).</summary>
public static class LockedDeckModes
{
    /// <summary>Black screens and dark lights; keys do nothing.</summary>
    public const string Off = "off";

    /// <summary>The user's lock background on every key; keys do nothing.</summary>
    public const string Background = "background";

    /// <summary>Everything stays as it is, keys included.</summary>
    public const string KeepOn = "on";
}

/// <summary>Shows the lock screen on the devices as the lock state and the settings ask for it.</summary>
internal sealed class LockedDeck(Action<DeviceLockScreen?> show, AppSettingsData settings)
{
    private readonly Lock _lock = new();
    private AppSettingsData _settings = settings;
    private bool _locked;

    public void SetLocked(bool locked)
    {
        lock (_lock)
        {
            _locked = locked;
            show(ScreenFor(_locked, _settings));
        }
    }

    public void SetSettings(AppSettingsData settings)
    {
        lock (_lock)
        {
            _settings = settings;
            show(ScreenFor(_locked, _settings));
        }
    }

    /// <summary>The lock screen to show, or null for the devices as usual. An unknown mode (a newer DeckHost's) turns off.</summary>
    internal static DeviceLockScreen? ScreenFor(bool locked, AppSettingsData settings) => !locked || settings.WhenLocked == LockedDeckModes.KeepOn
        ? null
        : settings.WhenLocked == LockedDeckModes.Background
            ? new DeviceLockScreen(settings.LockBackground ?? new ProfileBackground(), LightsOff: false, Math.Clamp(settings.LockBacklight, AppSettingsData.MinimumBacklight, 100))
            : DeviceLockScreen.Off;
}
