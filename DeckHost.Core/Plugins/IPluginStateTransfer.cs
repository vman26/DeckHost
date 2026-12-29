namespace DeckHost.Core.Plugins;

/// <summary>
/// Moves plugin-held state along with the editor's bindings, so duplicating a profile or dragging a
/// control keeps the plugins' own settings (Stream Deck plugins store theirs outside the profile).
/// </summary>
public interface IPluginStateTransfer
{
    void CopyProfileSettings(string sourceProfileId, string targetProfileId);

    void MoveControlSettings(string deviceId, string profileId, string sourceControlId, string targetControlId, bool copy);

    /// <summary>
    /// Moves (or copies) the plugin settings of a control to a control of another layout (a page,
    /// a folder, or a paste elsewhere), so the action there starts with the same settings.
    /// </summary>
    void TransferControlSettings(ControlSlot source, ControlSlot target, bool copy);

    /// <summary>
    /// Gives a plugin's action on a control its settings (an imported Stream Deck profile brings them along), also for a
    /// plugin that isn't installed yet: it finds them once it is.
    /// </summary>
    /// <param name="step">The step's name when the action is a Multi Action step (<see cref="StepInstance"/>).</param>
    void SetControlSettings(ControlSlot control, string actionUuid, System.Text.Json.Nodes.JsonObject settings, string? step = null);

    /// <summary>What a plugin's action keeps for a control; null when it keeps nothing.</summary>
    /// <param name="step">The step's name when the action is a step (<see cref="StepInstance"/>).</param>
    System.Text.Json.Nodes.JsonObject? GetControlSettings(ControlSlot control, string actionUuid, string? step = null) => null;
}

/// <summary>A control on one layout (profile, page or folder) of a device.</summary>
public readonly record struct ControlSlot(string DeviceId, string ProfileId, string ControlId);
