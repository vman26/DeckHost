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

!!! note "You need the templates of DeckHost 0.2.0 or newer"
    Does `dotnet new` say that it doesn't know `deckhost-device`? Then run `dotnet new update`.

## 1. Create the project

```
dotnet new install DeckHost.Templates
dotnet new deckhost-device -n AcmeDeck --pluginId you.device.acmedeck --authorName "You"
cd AcmeDeck
```

You get a complete plugin for the Acme Deck 6:

| File | What it's for |
|---|---|
| `AcmeDeckModel.cs` | What the deck looks like |
| `AcmeDeckProtocol.cs` | The bytes the deck sends and takes |
| `AcmeDeckPlugin.cs` | Connects the deck to DeckHost |
| `plugin.json` | The name, version and author, for DeckHost and the store ([all fields](plugin-json.md)) |

## 2. Try it without a deck

1. Run `dotnet build`.
2. In DeckHost, go to **Plugins → From a file** and pick `bin/plugin/you.device.acmedeck.zip`.
3. Turn on **Settings → Developer → Device simulator**.
4. Open **More → Device simulator** and choose **Acme Deck 6**. Was the simulator already open? Close it and open it again: it reads the
   list of decks when it starts.
5. Choose **Simulated Acme Deck 6** with the device button (top left), put an action on a key, and click that key in the simulator.

![The Acme Deck 6 in the device simulator, with actions on three keys](../images/plugin-try.png)

Now you know that everything works. Next, make it your deck.

## 3. Describe your deck

DeckHost needs to know which controls the deck has, where they are and how big their pictures are. That's `AcmeDeckModel.cs`:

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

Build, install the zip again and open the simulator again. Are the keys in the right place, and do the pictures fit? Then the description is right.

The simulator gets its list from `DescribeModels()` in `AcmeDeckPlugin.cs`. Do you support several decks? Return them all there.

## 4. Connect the real deck

First, your deck's language: which bytes mean "key 3 is down", and which bytes put a picture on it. The Acme deck sends
one byte per key, and takes a picture in parts of 1024 bytes. **This is the file that is different for every deck.** It has no USB
code, so you can test it without the deck. `AcmeDeckProtocol.cs`:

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

Then `AcmeDeckPlugin.cs`, which opens the deck with HidSharp. It has four parts, and every device plugin has them:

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
