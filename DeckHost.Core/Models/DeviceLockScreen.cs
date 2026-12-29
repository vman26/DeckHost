using DeckHost.Contracts.Models;

namespace DeckHost.Core.Models;

/// <summary>What the devices show while the computer is locked; their input does nothing meanwhile.</summary>
/// <param name="Background">Drawn over the whole layout, like a profile's background.</param>
/// <param name="LightsOff">The LEDs go dark; otherwise they show the device's own light (not a key's).</param>
/// <param name="Backlight">How bright the screen and lights are, as a share of the device's own brightness; with <paramref name="LightsOff"/> they are off.</param>
public sealed record DeviceLockScreen(ProfileBackground Background, bool LightsOff, int Backlight = 100)
{
    /// <summary>Black screens and dark lights.</summary>
    public static DeviceLockScreen Off { get; } = new(new ProfileBackground("#000000"), LightsOff: true, Backlight: 0);
}
