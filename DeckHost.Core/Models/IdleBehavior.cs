namespace DeckHost.Core.Models;

/// <summary>What a device does while nobody uses it: first dim, then sleep (black screen, dark lights, backlight off).</summary>
/// <param name="DimAfter">Unused for this long, its backlight and lights dim; null: never.</param>
/// <param name="DimPercent">How bright it stays then, as a share of its own brightness.</param>
/// <param name="SleepAfter">Unused for this long, it sleeps; null: never.</param>
public sealed record IdleBehavior(TimeSpan? DimAfter = null, int DimPercent = IdleBehavior.DefaultDimPercent, TimeSpan? SleepAfter = null)
{
    public const int DefaultDimPercent = 30;

    /// <summary>The device stays as it is.</summary>
    public static IdleBehavior AlwaysOn { get; } = new();
}
