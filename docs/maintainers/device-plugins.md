# Make a device plugin

A device plugin tells DeckHost what a deck looks like, passes on what the user presses, and sends the pictures
to its keys. In this guide you do that for the **Acme Deck 6**, a made-up USB deck with six keys that each have a
small screen. Put your own deck in its place.

!!! tip "Only buttons and knobs, no screens or lights?"
    Then you probably don't need code. Click the device button (top left) → **Add a USB device** and
    [teach DeckHost your device](../devices.md#other-usb-devices-device-creator).

You need:

- DeckHost and the .NET 10 SDK: see [What you need](make-a-plugin.md#what-you-need).
- **To know how your deck talks**: which bytes it sends for a key, and which bytes put a picture on it. Look for the
  maker's documentation or SDK, or an open-source project that supports the deck. This is the hard part, so find it first.

You can do steps 1 to 3 without the deck.

## 1. Create the project

There's no template for device plugins yet, so start from the one for actions:

```
dotnet new install DeckHost.Templates
dotnet new deckhost-plugin -n AcmeDeck --pluginId you.device.acmedeck --authorName "You"
cd AcmeDeck
```

Delete `AcmeDeck.cs`, the example action, and add this line to `plugin.json`, above `"permissions"`:

```json
"kind": "device",
```

## 2. Describe the deck

DeckHost needs to know which controls the deck has, where they are and how big their pictures are. Make a file
`AcmeDeckModel.cs`:

```csharp
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace AcmeDeck;

/// <summary>What the deck looks like: six keys in two rows, each with a 72×72 screen.</summary>
public static class AcmeDeckModel
{
    public const string DeviceId = "acme.deck6";
    public const int KeyCount = 6;

    public static DeviceDefinition Describe(bool isConnected) =>
        new(DeviceId, "Acme Deck 6", [.. Enumerable.Range(0, KeyCount).Select(Key)], isConnected)
        {
            Identity = new DeviceIdentity("Acme", "Deck 6", Connection: "USB"),
            Capabilities = DeviceCapabilities.Images,
        };

    private static PhysicalControl Key(int index) => new(
        Id: $"key.{index}",
        DisplayName: $"Key {index + 1}",
        Type: ControlType.Key,
        Bounds: new Rect(X: index % 3 * 84, Y: index / 3 * 84, Width: 72, Height: 72),
        Inputs: InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.LongPress,
        Outputs: OutputCapabilities.ColorImage,
        RenderWidth: 72,
        RenderHeight: 72);
}
```

- **Ids:** call keys `key.0`, `key.1`, … in reading order and knobs `encoder.0`, `encoder.1`, … Then people can move their profiles to your deck.
- **Bounds** is the place on screen, and **RenderWidth/RenderHeight** the size of the picture in pixels. DeckHost makes pictures of exactly that size.

A knob, touch strip or light? See [Controls](device-plugin-details.md#controls).

Now the plugin itself. Make `AcmeDeckPlugin.cs`. It does nothing with USB yet:

```csharp
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace AcmeDeck;

public sealed class AcmeDeckPlugin : IDevicePlugin, IDeviceOutput, IDeviceModelCatalog
{
    public string Id => "you.device.acmedeck";   // the same as in plugin.json
    public string Name => "Acme decks";
    public IReadOnlyCollection<DeviceDefinition> Devices { get; } = [AcmeDeckModel.Describe(isConnected: false)];
    public IDeviceOutput Output => this;
    public event EventHandler? DevicesChanged;

    // The models the device simulator offers.
    public IReadOnlyList<DeviceDefinition> DescribeModels() => [AcmeDeckModel.Describe(isConnected: false)];

    public Task InitializeAsync(IDevicePluginContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    public bool TryPushImage(string deviceId, string controlId, ReadOnlySpan<byte> rgba, int width, int height, out string? error)
    {
        error = null;
        return true;
    }

    public bool TrySetLight(string deviceId, string controlId, byte red, byte green, byte blue, out string? error)
    {
        error = null;
        return true;
    }

    public void Clear(string deviceId) { }
    public void Dispose() { }
}
```

`DescribeModels` puts your deck in the device simulator. Leave it out and the simulator doesn't show your deck.

## 3. Try it without the deck

1. Run `dotnet build`. A warning that `DevicesChanged` is never used is fine: step 4 uses it.
2. In DeckHost, go to **Plugins → From a file** and pick `bin/plugin/you.device.acmedeck.zip`.
3. Turn on **Settings → Developer → Device simulator**.
4. Open **More → Device simulator** and choose **Acme Deck 6**. Was the simulator already open? Close it and open it again: it reads the
   list of decks when it starts.
5. Choose **Simulated Acme Deck 6** with the device button (top left), put an action on a key, and click that key in the simulator.

![The Acme Deck 6 in the device simulator, with actions on three keys](../images/plugin-try.png)

Are the keys in the right place, and do the pictures fit? Then the description is right.

## 4. Connect the real deck

The plugin needs two libraries: **HidSharp** to talk to USB devices and **SkiaSharp** to make JPEG pictures. Add them to
`AcmeDeck.csproj`, below `DeckHost.Contracts`:

```xml
<PackageReference Include="HidSharp" Version="2.6.4" />
<PackageReference Include="SkiaSharp" Version="4.151.1" ExcludeAssets="runtime;native" PrivateAssets="all" />
```

DeckHost brings its own SkiaSharp, so that one stays out of your package. HidSharp has to go in. Look in the same file
for a line with `ReferenceCopyLocalPaths`. Older templates don't have it: add it above the line with `MakeDir`.

```xml
<Copy SourceFiles="@(ReferenceCopyLocalPaths->WithMetadataValue('Extension', '.dll'))" DestinationFolder="$(PluginStagingDirectory)" />
```

Next, your deck's language. Keep it apart from the USB code, so you can test it without the deck. The Acme deck sends
one byte per key, and takes a picture in parts of 1024 bytes. **This is the file that is different for every deck.**
`AcmeDeckProtocol.cs`:

```csharp
using DeckHost.Contracts.Enums;

namespace AcmeDeck;

/// <summary>The deck's own language: bytes in, bytes out. No USB here, so it's easy to test.</summary>
public static class AcmeDeckProtocol
{
    public const int ReportLength = 1024;
    private const int HeaderLength = 4;

    /// <summary>An input report is [report id, key 1, key 2, …], 1 while the key is down. Returns what changed.</summary>
    public static IEnumerable<(int Key, InputCapabilities Event)> ReadKeys(byte[] report, bool[] down)
    {
        for (var key = 0; key < down.Length && key + 1 < report.Length; key++)
        {
            var isDown = report[key + 1] != 0;
            if (isDown != down[key])
            {
                down[key] = isDown;
                yield return (key, isDown ? InputCapabilities.Press : InputCapabilities.Release);
            }
        }
    }

    /// <summary>A picture goes out as JPEG in parts: [2, key, part, 1 when it's the last part, …].</summary>
    public static IEnumerable<byte[]> ImageReports(int key, byte[] jpeg)
    {
        const int room = ReportLength - HeaderLength;
        for (var start = 0; start < jpeg.Length; start += room)
        {
            var length = Math.Min(room, jpeg.Length - start);
            var report = new byte[ReportLength];
            report[0] = 2;
            report[1] = (byte)key;
            report[2] = (byte)(start / room);
            report[3] = (byte)(start + length == jpeg.Length ? 1 : 0);
            jpeg.AsSpan(start, length).CopyTo(report.AsSpan(HeaderLength));
            yield return report;
        }
    }
}
```

Last, replace `AcmeDeckPlugin.cs` with the version that uses the deck:

??? example "AcmeDeckPlugin.cs, complete"

    ```csharp
    using DeckHost.Contracts.Enums;
    using DeckHost.Contracts.Interfaces;
    using DeckHost.Contracts.Models;
    using HidSharp;
    using SkiaSharp;

    namespace AcmeDeck;

    public sealed class AcmeDeckPlugin : IDevicePlugin, IDeviceOutput, IDeviceModelCatalog
    {
        private const int VendorId = 0x1234;    // your device's USB ids
        private const int ProductId = 0x5678;

        private readonly Lock _sync = new();
        private IDevicePluginContext? _context;
        private DeviceDefinition _device = AcmeDeckModel.Describe(isConnected: false);
        private HidStream? _stream;
        private bool _disposed;

        public string Id => "you.device.acmedeck";
        public string Name => "Acme decks";
        public IReadOnlyCollection<DeviceDefinition> Devices => [_device];
        public IDeviceOutput Output => this;
        public event EventHandler? DevicesChanged;

        public IReadOnlyList<DeviceDefinition> DescribeModels() => [AcmeDeckModel.Describe(isConnected: false)];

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
                    _context?.ReportConnectionStatus(AcmeDeckModel.DeviceId, "Error", "Can't open the deck. Does another program use it?");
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
            _device = AcmeDeckModel.Describe(connected);
            _context?.ReportConnectionStatus(AcmeDeckModel.DeviceId, connected ? "Connected" : "Disconnected", _device.Name);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        // 2. The user presses keys: tell DeckHost. It doesn't time a long press for you, so do that here.
        private void ReadInput(HidStream stream)
        {
            var down = new bool[AcmeDeckModel.KeyCount];
            var holds = Enumerable.Range(0, down.Length)
                .Select(key => new Timer(_ => Report(key, InputCapabilities.LongPress)))
                .ToArray();
            try
            {
                while (true)
                {
                    foreach (var (key, change) in AcmeDeckProtocol.ReadKeys(stream.Read(), down))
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
            _context?.ReportInputEvent(AcmeDeckModel.DeviceId, $"key.{key}", change, change == InputCapabilities.Release ? 0 : 1);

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
                foreach (var report in AcmeDeckProtocol.ImageReports(int.Parse(controlId.AsSpan("key.".Length)), jpeg.ToArray()))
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
            for (var key = 0; key < AcmeDeckModel.KeyCount; key++)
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
    ```

It has four parts, and every device plugin has them:

| Part | What you do | What you call or get |
|---|---|---|
| 1. The deck comes and goes | Open it when it's plugged in, notice when it's gone | `ReportConnectionStatus`, and raise `DevicesChanged` |
| 2. The user presses a key | Read the bytes, say which key | `ReportInputEvent` |
| 3. A key has a new picture | Turn the pixels into what the deck wants, send them | `TryPushImage` |
| 4. DeckHost closes | Make the keys black, let go of the deck | `Clear` and `Dispose` |

Fill in your deck's `VendorId` and `ProductId`. To find them: Device Manager → Details → Hardware Ids on Windows, `lsusb` on
Linux, System Information → USB on macOS.

!!! note "Linux"
    Linux only lets programs open USB devices they're allowed to. Your users need a udev rule for your deck's ids. Put it in your README; see
    [how DeckHost does it](../devices.md#linux-the-device-rule) for the decks it knows.

## 5. Test it

Build and install the zip again. Then go through this list with the real deck:

- [ ] DeckHost lists the deck as connected.
- [ ] Every key does what's on that key, not on the one next to it.
- [ ] Pictures are the right way up, with the right colors (red isn't blue).
- [ ] Holding a key works: put an action under **Hold**.
- [ ] Unplug the deck and plug it in again: the pictures come back.
- [ ] Close DeckHost: the keys go black.

If it isn't right, look in **Help and support → Devices** and in the log (**⋯** on the Plugins page).

Then check the package:

```
DeckHost --check-plugin bin/plugin/you.device.acmedeck.zip
```

`DeckHost` stands for the program on your system:

| | |
|---|---|
| Windows | `& "$env:LocalAppData\DeckHost\current\DeckHost.App.exe"` in PowerShell |
| macOS | `/Applications/DeckHost.app/Contents/MacOS/DeckHost.App` |
| Linux | `deckhost` after `install.sh`, or the path of the AppImage |

It loads your plugin without starting it, and tells you what is wrong. When it's fine, the last part starts with `ok:`.

Your protocol class is easy to cover with unit tests too: bytes in, key presses out. `AcmeDeckModel.Describe(false).FindDescriptorProblems()`
returns what doesn't add up in your description, so test that it's empty.

## 6. Release it

Write in your README which decks and systems you tested, then follow [Release your plugin](release-a-plugin.md).

Do you think DeckHost should support the deck out of the box? [Open an issue](https://github.com/vman26/DeckHost/issues/new/choose) first.

## What next

- [Device plugins in detail](device-plugin-details.md): knobs, touch strips, lights, brightness, settings, firmware.
- [The Elgato plugin](https://github.com/vman26/DeckHost/tree/develop/DeckHost.Device.Elgato): a complete plugin over USB, for many models.
