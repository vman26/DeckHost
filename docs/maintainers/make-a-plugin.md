# Make a plugin

A plugin teaches DeckHost something new. There are two kinds:

| You want… | Make | Guide |
|---|---|---|
| A key or knob that **does or shows** something: control an app, call a web service, show a value | An **action plugin** | [Make an action plugin](plugins.md) |
| DeckHost to **work with a deck** it doesn't know | A **device plugin** | [Make a device plugin](device-plugins.md) |

## Maybe you don't need one

- **A USB button box, pedal or jog wheel** without screens or lights: teach it in the app, without code.
  Click the device button (top left) → **Add a USB device**. See [Other USB devices](../devices.md#other-usb-devices-device-creator).
- **Start a program, send a hotkey, call a web address**: the [built-in actions](../reference/actions.md) do that,
  and a [workflow](../workflows.md) combines them.
- **A script that changes a key**: use the [local API](../api.md).
- **A Stream Deck or OpenAction plugin** you already have: it runs in DeckHost as it is. Install it with **Plugins → From a file**.

## What you need

- **DeckHost**, [installed](../download.md) on your computer.
- The **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**. `dotnet --version` should say 10 or higher.
- An editor for C#, such as Visual Studio, Rider or VS Code, and a little C#.
- To share your plugin: a **GitHub account**.

You don't need DeckHost's source code, and you don't need a deck: DeckHost shows every device on screen.

## The steps

Both guides take the same road:

1. **Create** the project from a template.
2. **Write** your action or your device.
3. **Try** it in DeckHost.
4. **Check** the package with one command.
5. **[Release](release-a-plugin.md)** it on GitHub and list it in DeckHost's store.

Your plugin can have any license, free or paid: the plugin API is MIT.

## Look something up

- [plugin.json](plugin-json.md): every field of the file that describes your plugin.
- [Action plugins in detail](plugin-details.md): settings, drawing, variables, the process your plugin runs in.
- [Device plugins in detail](device-plugin-details.md): controls, input, images, lights, settings, firmware.
- [Plugin API](../reference/api.md): every type and member.
