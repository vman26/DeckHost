using HidSharp;

namespace DeckHost.Device.Ajazz;

/// <summary>A deck that is plugged in.</summary>
/// <param name="Path">The system's path of its USB interface.</param>
/// <param name="Open">Opens it; null when the system or another program doesn't allow it.</param>
internal sealed record FoundDeck(AjazzModel Model, string? Serial, string Path, Func<IDeckConnection?> Open);

/// <summary>An open deck. Reading waits for the next report; closing it ends the wait with an exception.</summary>
internal interface IDeckConnection : IDisposable
{
    /// <summary>The longest packet the deck says it takes, without the report id.</summary>
    int PacketSize { get; }

    int Read(byte[] buffer);

    void Write(byte[] report);

    /// <summary>Asks for the firmware version; null when the deck or the system doesn't answer.</summary>
    string? ReadFirmware();
}

/// <summary>Finds the decks that are plugged in (tests replace it).</summary>
internal interface IDeckSource
{
    /// <summary>A USB device was plugged in or out.</summary>
    event EventHandler? Changed;

    IReadOnlyList<FoundDeck> List();
}

/// <summary>The real decks, through HidSharp.</summary>
internal sealed class HidDeckSource : IDeckSource
{
    /// <summary>The decks also act as a keyboard; their own protocol is on this interface.</summary>
    private const uint DeckUsage = 0xFFA0_0001;

    private readonly Dictionary<EventHandler, EventHandler<DeviceListChangedEventArgs>> _handlers = [];

    public event EventHandler? Changed
    {
        add
        {
            if (value is not null)
            {
                EventHandler<DeviceListChangedEventArgs> handler = (sender, _) => value(sender, EventArgs.Empty);
                _handlers[value] = handler;
                DeviceList.Local.Changed += handler;
            }
        }

        remove
        {
            if (value is not null && _handlers.Remove(value, out var handler))
            {
                DeviceList.Local.Changed -= handler;
            }
        }
    }

    public IReadOnlyList<FoundDeck> List()
    {
        var found = new List<FoundDeck>();
        foreach (var device in DeviceList.Local.GetHidDevices())
        {
            if (AjazzModel.Find(device.VendorID, device.ProductID) is { } model && IsDeckInterface(device))
            {
                found.Add(new FoundDeck(model, SerialOf(device), device.DevicePath, () => Open(device)));
            }
        }

        return found;
    }

    private static HidConnection? Open(HidDevice device)
    {
        if (!device.TryOpen(out var stream))
        {
            return null;
        }

        stream.ReadTimeout = Timeout.Infinite;
        stream.WriteTimeout = 2000;
        return new HidConnection(stream);
    }

    private static bool IsDeckInterface(HidDevice device)
    {
        try
        {
            return device.GetReportDescriptor().DeviceItems.Any(static item => item.Usages.GetAllValues().Contains(DeckUsage));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // Unreadable without the device rule on Linux: list it, so opening it can say what is wrong.
            return true;
        }
    }

    private static string? SerialOf(HidDevice device)
    {
        try
        {
            var serial = device.GetSerialNumber();
            return string.IsNullOrWhiteSpace(serial) ? null : serial.Trim();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class HidConnection(HidStream stream) : IDeckConnection
    {
        public int PacketSize { get; } = stream.Device.GetMaxOutputReportLength() - 1;

        public int Read(byte[] buffer) => stream.Read(buffer, 0, buffer.Length);

        public void Write(byte[] report) => stream.Write(report);

        public string? ReadFirmware()
        {
            try
            {
                var report = AjazzProtocol.FirmwareRequest();
                stream.GetFeature(report);
                return AjazzProtocol.FirmwareVersion(report);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or NotSupportedException or ObjectDisposedException or ArgumentException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            try
            {
                stream.Dispose();
            }
            catch (IOException)
            {
            }
        }
    }
}
