# Device plugins in detail

Look things up here once your deck shows up in DeckHost. New to this? Start with [Make a device plugin](device-plugins.md).

## How DeckHost loads it

- `plugin.json` says `"kind": "device"`. The assembly has a public `IDevicePlugin` with the same `Id`, and a constructor without
  parameters (or with only optional ones).
- It runs **inside DeckHost**, not in a process of its own like an action plugin. An exception on a thread of yours can close
  DeckHost, so catch what USB code throws.
- `DeckHost.Contracts`, SkiaSharp and HidSharp come from DeckHost.
- Turning the plugin off and on works without a restart. An old copy stays in memory until DeckHost restarts.
- Native libraries go next to the assembly in the package: a `[LibraryImport]` looks there first. Need the folder itself? Read
  `AppContext.GetData("DeckHost.PluginDirectory.<assembly name>")`; the assembly is loaded from memory, so it has no `Location`.

## Describing a device

A `DeviceDefinition(id, name, controls, isConnected, detail)` per device. Keep devices listed while
they're unplugged (with `isConnected: false`), so their profiles can be edited; remember devices
seen before (the Elgato plugin keeps them in `devices/elgato-known.json`). Give each device a stable
id, ideally from its serial number (`elgato.<product>.<serial>`).

Describe the hardware itself too (the device descriptor, [decision 0011](adr/0011-device-descriptor.md));
all of it is optional, but the editor, the Plugins page and fallbacks use it:

```csharp
new DeviceDefinition(id, "My Deck", controls, isConnected, detail)
{
    Identity = new DeviceIdentity("Maker", "My Deck", serial, FirmwareVersion: firmware, Connection: "USB"),
    Displays = [new DeviceDisplay("main", 800, 480) { RotationDegrees = 180, ControlIds = ["key.0", "key.1"] }],
    Capabilities = DeviceCapabilities.Images | DeviceCapabilities.Brightness | DeviceCapabilities.RgbLights,
    Limits = new DeviceLimits { MaxFramesPerSecond = 30, Notes = ["The knob reports no release."] },
    PhysicalSize = new PhysicalSize(118, 84),
}
```

Controls whose images are on a display say so with `DisplayId` (and may give `PhysicalBounds` in
millimetres and a `Shape`). `definition.FindDescriptorProblems()` lists what doesn't add up; put it in
your tests.

## Controls

Each control is a `PhysicalControl`:

| | |
|---|---|
| `DisplayId`, `PhysicalBounds`, `Shape` | The display it's on, where it is in millimetres, and whether it's round (a knob). |
| `Id` | `key.N` (reading order, left to right, top to bottom), `encoder.N` (knobs, left to right), `touch.N` (touch zones), `touch.swipe` (swipes over a strip). Using these lets profiles move between devices. |
| `DisplayName`, `Type` | "Key 1", and `Key`, `Encoder`, `TouchSurface`, `Display` or `Slider`. |
| `Bounds` | Where it sits in the editor, in layout units (a key is about 72). |
| `Inputs` | What it reports: `Press`, `Release`, `LongPress`, `Rotate`, `Swipe`, `Touch`. |
| `Outputs` | What it shows: `ColorImage`, `Text`, `SegmentLed`, `FullDisplay`, or `None`. |
| `RenderWidth`, `RenderHeight` | The pixel size of its own image (0 without a screen). DeckHost renders exactly that size. |
| `LedIndex` | Set when it has an RGB light. |
| `DisplayControlId` | For a control without a screen, the control whose screen belongs to it (a knob's touch zone): DeckHost draws the knob's action there. |
| `HardwareId` | The device's own number for it, for diagnostics. |

## Input

Report what happens with `context.ReportInputEvent(deviceId, controlId, event, value)`, from any
thread (it's queued for DeckHost's worker):

- keys: `Press` (value 1) and `Release` (0). If the hardware doesn't report holds, send
  `LongPress` yourself after about 500 ms of holding (the Elgato and HID plugins show how).
- knobs: `Rotate` with the steps (negative is left); `Press`/`Release` for a push.
- touch strips: `Press`/`Release` on a zone; `Swipe` on `touch.swipe` (-1 left, 1 right).

Report connection changes with `context.ReportConnectionStatus(deviceId, "Connected" | "Disconnected" | "Error", message)`
(shown in Help and support → Devices) and anything worth knowing with `context.Log`.

## Output

- `TryPushImage` gets the control's image as RGBA at `RenderWidth`×`RenderHeight`, only when its
  pixels changed. Convert it to what the device wants (rotation, JPEG/BMP, color order) and send it.
  Return false with an error message when it fails; DeckHost counts failures for diagnostics and
  tries again next time.
- `TrySetLight` sets a control's RGB light. Implement `IDeviceLightBatchOutput.TrySetLights` too when
  the device can set all lights in one go: DeckHost animates lights at about 30 frames a second.
- `IDeviceBackdropOutput.TrySetBackdrop`: devices with one screen behind all keys get the profile's
  background color there.
- `IDeviceBacklightOutput.TrySetBacklight`: scale the screen's brightness down (a percentage of the
  user's brightness setting, 0 = off) while the device isn't used or the PC is locked.
- If the device draws over your images by itself (a stored idle screen), call
  `context.RequestRedraw(deviceId)` and DeckHost sends every image again.

## Let go of a device

Implement `IDeviceRelease` when another program should be able to use the deck: DeckHost calls it when the user takes the deck out of
the device list, and again when it comes back.

## Settings and firmware

- `IConfigurableDevicePlugin`: settings for the device's page in **Settings** (brightness, idle screen, …) as
  `ActionSettingDefinition`s; you store them and apply them again when the device reconnects.
- `IDeviceFirmware`: report the firmware version; install firmware only with the maker's documented
  protocol. DeckHost handles downloads, checksums, confirmation and pausing the device
  ([decision 0009](adr/0009-firmware-updates.md)).

## Your models in the device simulator

Implement `IDeviceModelCatalog` (`DescribeModels()`): every model your plugin drives,
as an unplugged `DeviceDefinition`. The device simulator (**Settings → Developer → Device
simulator**, then **More → Device simulator** or `DeckHost --simulator`) then offers them; a simulator window acting as one appears as a connected
device (`simulator.<your device id>`), so you can try your layout, rendering and input mapping
without the hardware. The simulator uses only the descriptor, so a good descriptor (control bounds,
displays, `LedIndex`, `DisplayControlId`, capabilities such as `Haptics`) is what makes it look
and behave like the device.

Without it, your devices aren't in the simulator. The simulator window reads the list when it connects: open it again after you install or
update your plugin.

## Device plugins that ship with DeckHost

This part is for work on DeckHost itself. Its own device plugins are `DeckHost.Device.MiraBox` (N4 Pro and other StreamDocks, through the vendor
SDK), `DeckHost.Device.Elgato` (Stream Decks over USB), `DeckHost.Device.Web` (the Web Deck in a browser), `DeckHost.Device.Hid` (devices from the device
creator) and `DeckHost.Device.Simulator`.

They are packages too, in `plugins/bundled/<id with dashes for dots>` next to the app (macOS codesign takes a folder with a dot in its name for a
nested bundle). They can be turned off but not uninstalled, and an installed version of the same id replaces the bundled one.

- A project becomes one by setting `<BundledPluginId>` and importing `build/BundledDevicePlugin.targets`: see `DeckHost.Device.Web.csproj`.
  Extra files, such as native libraries, are `BundledPluginExtraFile` items: see `DeckHost.Device.MiraBox.csproj`. `DeckHost.App` copies them to `plugins/bundled`.
- A `public static (bool Ok, string Report) CheckRuntime()` on the plugin class is run by `DeckHost --check-native`.
- The architecture tests check that a device plugin references nothing of DeckHost but Contracts.
- The app also references the HID and simulator projects, for the device creator and the simulator window. Those copies never run the
  plugin; the creator writes the description files that the HID plugin watches.
