using DeckHost.Contracts.Models;

namespace DeckHost.Core.Plugins;

/// <summary>
/// Tells the steps of one control apart for a Stream Deck plugin. A plugin's own settings are kept per control and
/// action; a Multi Action with the same action twice needs them per step. Such a step carries a name in its settings
/// (hidden: no action declares it), which moves and is copied along with the step.
/// </summary>
public static class StepInstance
{
    /// <summary>The key in the step's <see cref="ActionReference.Settings"/>.</summary>
    public const string Key = "deckhost.step";

    private const char Separator = '#';

    private const int NameLength = 8;

    /// <summary>A name no step had before, so a new step never finds the settings of a removed one.</summary>
    public static string NewName() => Guid.NewGuid().ToString("N")[..NameLength];

    /// <summary>The control as the plugin's settings are kept: <c>key.0</c>, or <c>key.0#2</c> for a step with a name.</summary>
    public static string Slot(string controlId, ActionSettings settings) => Slot(controlId, settings.Get(Key));

    public static string Slot(string controlId, string? step) => string.IsNullOrEmpty(step) ? controlId : controlId + Separator + step;

    /// <summary>The same slot on another control; null when <paramref name="slot"/> isn't one of <paramref name="controlId"/>.</summary>
    public static string? Move(string slot, string controlId, string targetControlId) =>
        slot == controlId ? targetControlId
        : slot.StartsWith(controlId + Separator, StringComparison.Ordinal) ? string.Concat(targetControlId, slot.AsSpan(controlId.Length))
        : null;
}
