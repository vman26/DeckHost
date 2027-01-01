# Make an action plugin

In this guide you make a plugin with an action that checks whether a website is up. At the end it runs on
a key, and you know where to put your own idea.

You need DeckHost and the .NET 10 SDK: see [What you need](make-a-plugin.md#what-you-need).

## 1. Create the project

```
dotnet new install DeckHost.Templates
dotnet new deckhost-plugin -n MyPlugin --pluginId you.plugin.myplugin --authorName "You"
cd MyPlugin
```

Choose the `pluginId` well: it's your plugin's name for DeckHost, and it can't change later. Use
lowercase letters, digits, dots and dashes.

| File | What it's for |
|---|---|
| `MyPlugin.cs` | The plugin, with one action: **Say hello** |
| `plugin.json` | Its name, version and author, for DeckHost and the store ([all fields](plugin-json.md)) |
| `MyPlugin.csproj` | The project. Building it also makes the package |
| `.github/workflows/build.yml` | Makes a release on GitHub when you push a tag |

## 2. Try it

```
dotnet build
```

This makes the package `bin/plugin/you.plugin.myplugin.zip`. In DeckHost:

1. Go to **Plugins** and click **From a file**. Pick the zip.
2. Go back to your deck and click a key.
3. Open **Actions** and click **Say hello**.
4. Press the key, or click **Try** under **Setup**. The number on the key goes up.

Now you know that everything works. The rest is your own code.

## 3. Write your own action

An action answers three questions: what can the user set (`Settings`), what happens on a press
(`Execute`), and what does the key show (`Render`)?

Make a file `SiteCheckAction.cs`:

```csharp
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace MyPlugin;

public sealed class SiteCheckAction : IDeckAction
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public string Id => "site-check";
    public string Name => "Check a website";
    public string? Description => "Shows whether a website answers.";
    public InputCapabilities RequiredInputs => InputCapabilities.Press;
    public OutputCapabilities RequiredOutputs => OutputCapabilities.None;

    // The fields the user fills in under Setup.
    public IReadOnlyList<ActionSettingDefinition> Settings { get; } =
    [
        new("address", "Address", Placeholder: "https://example.com"),
    ];

    // Something happened on the control.
    public void Execute(ActionContext context)
    {
        if (context.EventType == InputCapabilities.Press)
        {
            _ = Task.Run(() => CheckAsync(context));
        }
    }

    // Draw the control.
    public void Render(IRenderContext context)
    {
        var key = VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.Status);
        context.Variables.TryGetValue<string>(key, out var status);
        context.DrawLabel($"Website\n{status ?? "Press me"}");
    }

    private static async Task CheckAsync(ActionContext context)
    {
        Show(context, "Checking…");
        try
        {
            using var response = await Http.GetAsync(context.Settings.Get("address", "https://example.com"));
            Show(context, response.IsSuccessStatusCode ? "Up" : $"Error {(int)response.StatusCode}");
        }
        catch (Exception)
        {
            Show(context, "Down");
        }
    }

    private static void Show(ActionContext context, string status)
    {
        context.Variables.Publish(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.Status), status);
        context.Host.RequestRender(context.DeviceId);
    }
}
```

Then add it to the list in `MyPlugin.cs`:

```csharp
public IReadOnlyCollection<IDeckAction> Actions { get; } = [new HelloAction(), new SiteCheckAction()];
```

and change `permissions` in `plugin.json`: your plugin uses the network now, and DeckHost shows that to the user.

```json
"permissions": ["network"]
```

Three rules to remember:

- **Be quick.** `Execute` and `Render` must return right away. Slow work, such as the web request here, goes in a `Task`.
- **Store what you know in `context.Variables`**, then call `RequestRender`. DeckHost then calls `Render` to draw the key again.
- **One action, many keys.** The same action object serves every key it's on, so don't keep a key's state in a field.

## 4. Try it again

Run `dotnet build` and install the zip again with **From a file**: it replaces the version you had, and your keys keep
their settings. Put **Check a website** on a key, fill in an address under **Setup** and press the key.

![A deck with three keys: Hello Marco 2, Website Up and Website Down](../images/plugin-try.png)

Something wrong? **⋯** on the Plugins page opens the log folder. What your plugin writes with `Console.WriteLine` is in
there too. You can also attach your debugger: your plugin runs in a `DeckHost.App` process of its own, started with `--plugin-host`.

## 5. Check the package

```
DeckHost --check-plugin bin/plugin/you.plugin.myplugin.zip
```

`DeckHost` stands for the program on your system:

| | |
|---|---|
| Windows | `& "$env:LocalAppData\DeckHost\current\DeckHost.App.exe"` in PowerShell |
| macOS | `/Applications/DeckHost.app/Contents/MacOS/DeckHost.App` |
| Linux | `deckhost` after `install.sh`, or the path of the AppImage |

It loads your plugin without installing it, and tells you what is wrong. When it's fine, it says:

```
ok: MyPlugin 1.0.0 loads with 2 action(s). It can use the network.
  hello: Say hello
  site-check: Check a website
```

## 6. Release it

Before you share it, remove `HelloAction` and write a real description in `plugin.json` and `README.md`: people see both in
DeckHost. Then follow [Release your plugin](release-a-plugin.md).

## What next

- [Action plugins in detail](plugin-details.md): choices, sliders and other settings, icons and drawing, knobs, live values.
- [OBS Studio](https://github.com/vman26/DeckHost/tree/develop/plugins/DeckHost.Plugin.Obs) and
  [AI Sessions](https://github.com/vman26/DeckHost/tree/develop/plugins/DeckHost.Plugin.AiSessions): two complete plugins to look at.
