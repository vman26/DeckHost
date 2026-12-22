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
}

/// <summary>A control on one layout (profile, page or folder) of a device.</summary>
public readonly record struct ControlSlot(string DeviceId, string ProfileId, string ControlId);
