using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.Core.Api;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeckHost.App.Mcp;

/// <summary>
/// <c>DeckHost --mcp &lt;app id&gt;</c>: a Model Context Protocol server on standard input and output, which AI apps such as Claude
/// Desktop and Claude Code start themselves. It has no window and does nothing on its own: each tool is a call to the
/// local API of the running DeckHost, so what the user allows that app there counts here too.
/// </summary>
internal static class McpHost
{
    public const string Argument = "--mcp";

    private const string Instructions =
        """
        DeckHost runs physical control surfaces (Stream Deck, MiraBox N4 Pro, a Web Deck in a browser). A device shows one layout at a time: a profile, one of its pages, or a folder. Each control (key.0, encoder.0, touch.0, …) of a layout has one assignment: an action with settings, or a workflow of nodes and links.

        To set up a control: list_devices for the control ids and what each can do, list_layouts and get_layout for what is there, find_actions for an action and its settings, then set_control. Read describe_workflows before building a workflow (several actions, waits, conditions, or something that starts by itself on a time, a variable, an app, a hotkey, a webhook or a device).
        Look before you change: set_control refuses to put something over another assignment unless replace is true; ask the user first when they didn't ask for that. Their undo (Ctrl+Z in DeckHost) takes changes to the device they are editing back.
        press_control does what the key does for real (it can start programs or switch a stream), so only press what the user asked for. Secret settings read as "(hidden)"; send that back to keep them.
        """;

    /// <summary>Serves until the AI app closes the connection.</summary>
    public static async Task<int> RunAsync(string? appId)
    {
        await using var transport = new StdioServerTransport("DeckHost", NullLoggerFactory.Instance);
        return await RunAsync(transport, LocalApiSettings.DefaultPath, appId, CancellationToken.None).ConfigureAwait(false);
    }

    internal static async Task<int> RunAsync(ITransport transport, string settingsPath, string? appId, CancellationToken cancellation)
    {
        using var client = new DeckHostApiClient(settingsPath, appId);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "DeckHost", Version = AppInfo.Version },
            ServerInstructions = Instructions,
            ToolCollection = [.. new DeckTools(client).All()],
        };
        await using var server = McpServer.Create(transport, options, NullLoggerFactory.Instance);
        await server.RunAsync(cancellation).ConfigureAwait(false);
        return 0;
    }
}

/// <summary>A workflow node as an assistant writes it.</summary>
internal sealed record McpNode(
    [property: Description("A short id used by the links, e.g. n1.")] string Id,
    [property: Description("trigger, action, wait, if, … (describe_workflows).")] string Kind,
    [property: Description("The node's own settings (describe_workflows).")] Dictionary<string, JsonElement>? Settings = null,
    [property: Description("For an action node: the action's id from find_actions.")] string? Action = null,
    [property: Description("For an action node: the action's settings.")] Dictionary<string, JsonElement>? ActionSettings = null,
    [property: Description("A name shown on the node; leave out for the default.")] string? Title = null);

internal sealed record McpLink(
    [property: Description("The node the link leaves.")] string From,
    [property: Description("The node it leads to.")] string To,
    [property: Description("The output it leaves by; 'next' when left out.")] string? Port = null);

internal sealed record McpWorkflow(
    IReadOnlyList<McpNode> Nodes,
    IReadOnlyList<McpLink> Links,
    [property: Description("When it is triggered while still running: restart (default), ignore, parallel or stop.")] string? WhileRunning = null);

/// <summary>The tools an AI assistant gets. Each one is one call to the local API.</summary>
internal sealed class DeckTools(DeckHostApiClient client)
{
    private const string DeviceHelp = "The device's id from list_devices.";
    private const string LayoutHelp = "The layout's id from list_layouts.";
    private const string ControlHelp = "The control's id, e.g. key.0.";

    public IEnumerable<McpServerTool> All()
    {
        yield return Look("list_devices", "List devices", "Every device with its controls, what each control can do, and the layout it shows now.",
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Get, "devices", null, c));
        yield return Look("list_layouts", "List layouts", "Profiles, their pages and folders, for all devices or one.",
            ([Description("Only this device's layouts.")] string? device = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Get, string.IsNullOrEmpty(device) ? "layouts" : $"layouts?device={Part(device)}", null, c));
        yield return Look("get_layout", "Read a layout", "What every control of a layout does, with settings and workflows.",
            ([Description(LayoutHelp)] string layout, CancellationToken c = default) => client.CallAsync(HttpMethod.Get, $"layouts/{Part(layout)}", null, c));
        yield return Look("find_actions", "Find actions", "Actions that can go on a control, with their settings. Every word must be in the name, plugin or description.",
            ([Description("Words to look for, e.g. 'volume' or 'obs scene'.")] string search, CancellationToken c = default) => client.CallAsync(HttpMethod.Get, $"actions?search={Part(search)}", null, c));
        yield return Look("describe_workflows", "Describe workflow nodes", "The kinds of workflow nodes with their settings and output ports.",
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Get, "workflow-nodes", null, c));
        yield return Look("see_control", "See a control", "A picture of what a key or touch zone shows on the device now.",
            ([Description(DeviceHelp)] string device, [Description(ControlHelp)] string control, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Get, $"devices/{Part(device)}/controls/{Part(control)}/picture", null, c));
        yield return Look("list_variables", "List variables", "DeckHost's variables with their values, for conditions and texts.",
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Get, "variables", null, c));

        yield return Do("show_layout", "Show a layout", "Switches a device to a profile, page or folder.", destructive: false,
            ([Description(DeviceHelp)] string device, [Description("The layout's id, or a profile's name.")] string layout, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"devices/{Part(device)}/show", new { layout }, c));
        yield return Do("press_control", "Press a control", "Presses, holds, turns or swipes a control of the layout the device shows. Its action runs for real.", destructive: true,
            ([Description(DeviceHelp)] string device, [Description(ControlHelp)] string control,
             [Description("press (default), hold, turn-left, turn-right, swipe-left or swipe-right.")] string? input = null,
             [Description("How many times or steps; 1 when left out, 50 at most.")] int? times = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"devices/{Part(device)}/controls/{Part(control)}/input", new { input, times }, c));
        yield return Do("set_variable", "Set a variable", "Sets a user variable; workflows that wait for it start.", destructive: false,
            ([Description("The variable's name.")] string name, [Description("Its new value.")] string value, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Put, $"variables/{Part(name)}", new { value }, c));

        yield return Do("set_control", "Set a control", "Puts an action or a workflow on a control, or changes its settings and look. What is left out stays as it is while the action stays the same.", destructive: true,
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control,
             [Description("The action's id from find_actions. Leave out to keep the action.")] string? action = null,
             [Description("The action's settings by key.")] Dictionary<string, JsonElement>? settings = null,
             [Description("A workflow instead of one action (describe_workflows).")] McpWorkflow? workflow = null,
             [Description("The control's own text; empty takes it off.")] string? text = null,
             [Description("#RRGGBB; empty for the default.")] string? textColor = null,
             [Description("#RRGGBB; empty for none.")] string? backgroundColor = null,
             [Description("Draw the action's colored tile behind its icon.")] bool? showTile = null,
             [Description("Put it over the different action the control has now.")] bool? replace = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Put, $"layouts/{Part(layout)}/controls/{Part(control)}", new { action, settings, workflow, text, textColor, backgroundColor, showTile, replace = replace ?? false }, c));
        yield return Do("clear_control", "Clear a control", "Takes off what a control does.", destructive: true,
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Delete, $"layouts/{Part(layout)}/controls/{Part(control)}", null, c));
        yield return Do("create_profile", "Create a profile", "Adds an empty profile to a device.", destructive: false,
            ([Description(DeviceHelp)] string device, [Description("The profile's name.")] string name, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, "layouts", new { device, name }, c));
        yield return Do("add_page", "Add a page", "Adds an empty page to a profile.", destructive: false,
            ([Description("The profile's id from list_layouts.")] string layout, [Description("The page's name; numbered when left out.")] string? name = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"layouts/{Part(layout)}/pages", new { name }, c));
    }

    private static McpServerTool Look(string name, string title, string description, Delegate call) => McpServerTool.Create(call, new McpServerToolCreateOptions
    {
        Name = name,
        Title = title,
        Description = description,
        ReadOnly = true,
        OpenWorld = false,
    });

    private static McpServerTool Do(string name, string title, string description, bool destructive, Delegate call) => McpServerTool.Create(call, new McpServerToolCreateOptions
    {
        Name = name,
        Title = title,
        Description = description,
        ReadOnly = false,
        Destructive = destructive,
        OpenWorld = false,
    });

    private static string Part(string text) => Uri.EscapeDataString(text);
}
