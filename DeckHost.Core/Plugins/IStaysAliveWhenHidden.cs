using DeckHost.Contracts.Models;

namespace DeckHost.Core.Plugins;

/// <summary>
/// An action that is told when its layout merely went out of view (another profile, page or folder
/// is shown), apart from being taken off its control: it may keep running for when the user comes back.
/// </summary>
internal interface IStaysAliveWhenHidden
{
    /// <summary>
    /// Called instead of <see cref="Contracts.Interfaces.IDeckAction.OnDisappear"/> when the layout is still there but no longer shown.
    /// OnAppear follows when it is shown again.
    /// </summary>
    void OnLayoutHidden(ActionContext context);

    /// <summary>
    /// Every place the action has in layouts that aren't shown now, after a layout, profile or plugin
    /// changed: it can get those ready in the background, and forget the hidden ones no longer listed.
    /// </summary>
    void OnHiddenPlacesChanged(IReadOnlyList<ActionContext> places);
}
