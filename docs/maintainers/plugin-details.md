# Action plugins in detail

Look things up here once you have a working plugin. New to this? Start with [Make an action plugin](plugins.md).

## The plugin class

DeckHost creates your `IApplicationPlugin` with its public constructor without parameters. If it implements `IDisposable`,
`Dispose` runs when the plugin is turned off, updated or removed.

The project references the plugin API from NuGet, without copying it into the package, because DeckHost brings it:

```xml
<PackageReference Include="DeckHost.Contracts" Version="0.2.0" ExcludeAssets="runtime" PrivateAssets="all" />
```

The version is the oldest DeckHost your plugin needs. The template takes the newest one (`*-*`, pre-releases too), so before you release,
fill in the version you tested with.

Do you use other NuGet packages? Their `.dll` files have to be in your package. The project copies them with a line that has
`ReferenceCopyLocalPaths`; older templates don't have it. Add it above the line with `MakeDir`:

```xml
<Copy SourceFiles="@(ReferenceCopyLocalPaths->WithMetadataValue('Extension', '.dll'))" DestinationFolder="$(PluginStagingDirectory)" />
```

## Which controls an action fits

`RequiredInputs` / `RequiredOutputs` decide which controls the action fits: `Press` for keys,
`Rotate` for knobs, `Swipe` for touch strips; `OutputCapabilities.None` for actions that work
without a screen, `ColorImage` when they need one of their own.

Everything else on `IDeckAction` has a default: `Settings`, `ShowInPalette`, `ListIcon` (SVG path
data for the action list), `CanBeMultiActionStep`, `RefreshInterval` (redraw every so often, for
clocks and readings), `OnAppear`/`OnDisappear` (the action came on or left a visible page) and a
settings page (`HasSettingsPage`, `GetSettingsPageUri`) for a web page instead of generated fields.

## Execute: fast, and slow work elsewhere

`Execute` (and `Render`) run on DeckHost's worker, one call at a time, and must return quickly.
Network calls, process starts and anything that waits go on a background task, which then asks for
a redraw:

```csharp
public void Execute(ActionContext context)
{
    _ = Task.Run(async () =>
    {
        try
        {
            await DoTheSlowThingAsync(context.Settings);
            context.Variables.Publish(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), "");
        }
        catch (Exception ex)
        {
            // Errors show on the control.
            context.Variables.Publish(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), ex.Message);
        }

        context.Host.RequestRender(context.DeviceId);
    });
}
```

`context.EventType` is what happened: `Press`, `Release`, `LongPress`, `Rotate` (with
`context.Value` the steps, negative to the left) or `Swipe` (`Value` -1 left, 1 right).
`context.Host` (`IActionHost`) also switches profiles and pages and opens folders.

## Settings

`ActionSettingDefinition(key, label, kind, defaultValue, description, options, placeholder)` adds a
field to the control's editor; the user's values come back in `context.Settings`
(`Get`, `GetInt`, `GetDouble`, `GetBool`).

| Kind | |
|---|---|
| `Text`, `Secret` | A text box; `Secret` hides what's typed (passwords, tokens). |
| `Number` | Give it a `Range` (`new NumberRange(0, 100) { Unit = "%" }`): a slider and a number box. |
| `Toggle` | A check box (`"true"`/`"false"`). |
| `Choice` | A drop-down of `ActionSettingOption(value, label)`; an option's `Requires` hides it on controls without that input. |
| `FilePath` | A text box with **Browse…**. |
| `Hotkey` | Records a key combination. |

- `ShowWhen = new SettingCondition("mode", "custom")` shows a field only when another field has one of those values.
- `PerInput = true` lets a field differ per input on a control that has several (press, hold, turn left/right, swipe): `context.Settings` then holds the value for the input that happened. `InputDefaults` gives per-input defaults.

## Render: draw through the context

Draw only with the `IRenderContext` you get; it's sized to the control (`Width`, `Height`). Useful calls:

- `DrawLabel(text)`: the title, in the user's text style (`TextStyle`). Use it for anything that is the action's name.
- `DrawCenteredText`, `DrawText`, `DrawRightAlignedText`, `FillRoundedRect`, `FillGradientRect`, `Clear`.
- `DrawIcon(svgPathData, x, y, size, color)`: icons as SVG path data on a 24×24 grid (`DeckHost.Contracts.Icons` has DeckHost's own).
- `DrawImageFile(path)`, `DrawEncodedImage(bytes)` (PNG, JPEG, GIF), `DrawImage(rgba, w, h)`.
- From `RenderContextExtensions`: `DrawTile` (an icon on a colored tile, like DeckHost's own actions) and `DrawReading` (a label, a value and a bar, laid out for keys and touch strips).
- `IsCompact` is true when the action is drawn as one line on a strip (a knob's action on the touch strip above it): draw a single line then.

The user's own text, image and background for the control are in the variable store under
`VariableKeys.AppearanceText`, `AppearanceImage` and `AppearanceBackground`; respect them.

## Variables

`context.Variables` is DeckHost's shared store. Build keys with `VariableKeys`, never by hand:
`VariableKeys.For(deviceId, controlId, suffix)` for a control (`LastError`, `Status`, `Counter`, …)
and `VariableKeys.UserVariable(name)` for the variables workflows set and check.

## Your plugin runs in its own process

DeckHost runs each plugin in a process of its own ([decision 0007](adr/0007-in-process-plugins.md)).
You don't need to do anything for it, but:

- `Render` is recorded and replayed in DeckHost. It's asked for again when the settings, the size or
  the control's variables change, when you call `RequestRender`, and at your `RefreshInterval`. Don't
  keep the context.
- Variables cross to DeckHost as strings, numbers, booleans and `DateTimeOffset`s; other objects stay
  in your process.
- A crash or an unhandled exception on a background thread ends your process; DeckHost restarts it
  and calls `OnAppear` again for what's on the devices. Don't rely on state only `Execute` built.
- Console output goes to DeckHost's log.

## Compatibility

A plugin built for host API version 1 keeps loading in every DeckHost that supports version 1: the
plugin API only grows ([decision 0003](adr/0003-plugin-api.md)). When it can't, DeckHost raises the
version and refuses older plugins with a clear message. The full surface is in the
[API reference](../reference/api.md).
