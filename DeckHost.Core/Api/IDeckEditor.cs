namespace DeckHost.Core.Api;

/// <summary>
/// The part of the local API that reads and changes what controls do. The app implements it on top of its editor, so a
/// change through the API is the same as one made by hand: it shows on the canvas, is saved and can be undone. The
/// methods may be called from any thread and throw <see cref="ApiException"/> for a request that can't be done.
/// </summary>
public interface IDeckEditor
{
    Task<IReadOnlyList<ApiAction>> GetActionsAsync();

    /// <summary>A layout with what its controls do (secret settings hidden).</summary>
    Task<ApiLayout> GetLayoutAsync(string layoutId);

    Task<ApiChangeResult> SetControlAsync(string layoutId, string controlId, ApiControlChange change);

    Task<ApiChangeResult> ClearControlAsync(string layoutId, string controlId);

    Task<ApiLayout> CreateProfileAsync(string deviceId, string name);

    /// <summary>Adds a page to the profile a layout belongs to.</summary>
    Task<ApiLayout> AddPageAsync(string layoutId, string? name);
}
