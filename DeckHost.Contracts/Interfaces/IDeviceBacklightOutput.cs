namespace DeckHost.Contracts.Interfaces;

/// <summary>
/// Optional addition to <see cref="IDeviceOutput"/> for devices whose screen has a backlight: the host dims it
/// while nobody uses the device, and turns it off while the device sleeps or the computer is locked.
/// The host calls it from the same worker thread as <see cref="IDeviceOutput"/>.
/// </summary>
public interface IDeviceBacklightOutput
{
    /// <summary>
    /// Sets the backlight to a share of the brightness the user chose for the device: 100 is that brightness, 0 is off.
    /// It isn't a setting and isn't saved as one. Keep it until the next call, also when the user changes the
    /// brightness or the device reconnects.
    /// </summary>
    bool TrySetBacklight(string deviceId, int percent, out string? error);
}
