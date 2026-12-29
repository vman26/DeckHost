using DeckHost.Contracts.Models;

namespace DeckHost.Core.Plugins;

/// <summary>
/// An action that fits every control but works best on some: it says what the user gives up when
/// it goes on <paramref name="control"/> (a dial action on a key can't be turned). The editor shows
/// it in the action list's tool tip and on the control's Customize page.
/// </summary>
public interface IPlacementAdvice
{
    /// <summary>What doesn't work when the action is on <paramref name="control"/>; null when it all does.</summary>
    string? AdviceFor(PhysicalControl control);

    /// <summary>
    /// Whether the action was made for this kind of control. The action list's filter hides it when it
    /// wasn't; it can still be put there. Not the same as having no advice: a key action on a button
    /// without a display was made for it, although its picture isn't shown.
    /// </summary>
    bool IsMadeFor(PhysicalControl control);
}
