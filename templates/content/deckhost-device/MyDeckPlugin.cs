using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using HidSharp;
using SkiaSharp;

namespace MyDeck;

/// <summary>
/// Connects the deck to DeckHost. The example is a made-up USB deck with six keys, the Acme Deck 6: put your own in its place.
/// </summary>
public sealed class MyDeckPlugin : IDevicePlugin, IDeviceOutput, IDeviceModelCatalog
{
    private const int VendorId = 0x1234;    // your device's USB ids
    private const int ProductId = 0x5678;

    private readonly Lock _sync = new();
    private IDevicePluginContext? _context;
    private DeviceDefinition _device = MyDeckModel.Describe(isConnected: false);
    private HidStream? _stream;
    private bool _disposed;

    public string Id => "you.device.example";
    public string Name => "Acme decks";
    public IReadOnlyCollection<DeviceDefinition> Devices => [_device];
    public IDeviceOutput Output => this;
    public event EventHandler? DevicesChanged;

    public IReadOnlyList<DeviceDefinition> DescribeModels() => [MyDeckModel.Describe(isConnected: false)];

    // 1. DeckHost starts the plugin: look for the deck now, and again when something is plugged in.
    public Task InitializeAsync(IDevicePluginContext context, CancellationToken cancellationToken)
    {
        _context = context;
        DeviceList.Local.Changed += OnUsbChanged;
        Connect();
        return Task.CompletedTask;
    }

    private void OnUsbChanged(object? sender, DeviceListChangedEventArgs e) => ThreadPool.QueueUserWorkItem(_ => Connect());

    private void Connect()
    {
        lock (_sync)
        {
            if (_disposed || _stream is not null ||
                DeviceList.Local.GetHidDeviceOrNull(VendorId, ProductId) is not { } deck)
            {
                return;
            }

            if (!deck.TryOpen(out var stream))
            {
                _context?.ReportConnectionStatus(MyDeckModel.DeviceId, "Error", "Can't open the deck. Does another program use it?");
                return;
            }

            stream.ReadTimeout = Timeout.Infinite;
            _stream = stream;
            new Thread(() => ReadInput(stream)) { IsBackground = true, Name = "Acme Deck" }.Start();
        }

        SetConnected(true);
    }

    private void SetConnected(bool connected)
    {
        _device = MyDeckModel.Describe(connected);
        _context?.ReportConnectionStatus(MyDeckModel.DeviceId, connected ? "Connected" : "Disconnected", _device.Name);
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    // 2. The user presses keys: tell DeckHost. It doesn't time a long press for you, so do that here.
    private void ReadInput(HidStream stream)
    {
        var down = new bool[MyDeckModel.KeyCount];
        var holds = Enumerable.Range(0, down.Length)
            .Select(key => new Timer(_ => Report(key, InputCapabilities.LongPress)))
            .ToArray();
        try
        {
            while (true)
            {
                foreach (var (key, change) in MyDeckProtocol.ReadKeys(stream.Read(), down))
                {
                    holds[key].Change(change == InputCapabilities.Press ? 500 : Timeout.Infinite, Timeout.Infinite);
                    Report(key, change);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
        {
            // Unplugged, or DeckHost is closing.
        }

        foreach (var hold in holds)
        {
            hold.Dispose();
        }

        lock (_sync)
        {
            stream.Dispose();
            _stream = null;
        }

        if (!_disposed)
        {
            SetConnected(false);
        }
    }

    private void Report(int key, InputCapabilities change) =>
        _context?.ReportInputEvent(MyDeckModel.DeviceId, $"key.{key}", change, change == InputCapabilities.Release ? 0 : 1);

    // 3. DeckHost has a new picture for a key: send it.
    public bool TryPushImage(string deviceId, string controlId, ReadOnlySpan<byte> rgba, int width, int height, out string? error)
    {
        error = null;
        if (_stream is not { } stream)
        {
            error = "The deck isn't connected.";
            return false;
        }

        using var image = SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Rgba8888), rgba);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        try
        {
            foreach (var report in MyDeckProtocol.ImageReports(int.Parse(controlId.AsSpan("key.".Length)), jpeg.ToArray()))
            {
                stream.Write(report);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TrySetLight(string deviceId, string controlId, byte red, byte green, byte blue, out string? error)
    {
        error = null;    // This deck has no lights.
        return true;
    }

    // 4. DeckHost closes, or the plugin is turned off: leave black keys and let go of the deck.
    public void Clear(string deviceId)
    {
        var black = new byte[72 * 72 * 4];
        for (var key = 0; key < MyDeckModel.KeyCount; key++)
        {
            TryPushImage(deviceId, $"key.{key}", black, 72, 72, out _);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        DeviceList.Local.Changed -= OnUsbChanged;
        _stream?.Dispose();
    }
}
