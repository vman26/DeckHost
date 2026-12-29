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

    /// <summary>Gives a layout another name or place.</summary>
    Task<ApiLayout> ChangeLayoutAsync(string layoutId, ApiLayoutChange change);

    /// <summary>Copies a profile (with its pages and folders) or a page (with its folders).</summary>
    Task<ApiLayout> CopyLayoutAsync(string layoutId, string? name);

    /// <summary>Deletes a profile, page or folder with everything on it, after a backup.</summary>
    /// <returns>What was deleted.</returns>
    Task<ApiLayout> DeleteLayoutAsync(string layoutId);

    /// <summary>Moves or copies what a control does. A move onto a control that does something swaps the two.</summary>
    Task<ApiMoveResult> MoveControlAsync(string layoutId, string controlId, ApiMove move);

    Task<ApiChangeResult> EditWorkflowAsync(string layoutId, string controlId, ApiWorkflowEdit edit);

    /// <summary>The workflows that Call nodes run.</summary>
    Task<IReadOnlyList<ApiSharedWorkflow>> GetSharedWorkflowsAsync();

    /// <summary>Undo or redo in the editor, for the device being edited there.</summary>
    Task<ApiUndoResult> UndoAsync(bool redo);

    Task<IReadOnlyList<ApiBackup>> GetBackupsAsync();

    /// <summary>Backs up all profiles now.</summary>
    Task<ApiBackup> BackUpAsync();

    /// <summary>Puts a backup back; the state before it is backed up first.</summary>
    Task<ApiBackup> RestoreBackupAsync(string name);
}
