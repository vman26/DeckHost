using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Mcp;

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

/// <summary>The rest of a control's look as an assistant writes it. What is left out stays; an empty text is the default.</summary>
internal sealed record McpLook(
    [property: Description("An icon from find_icons, in place of the action's own.")] string? Icon = null,
    [property: Description("A picture on the user's computer: its full path.")] string? Image = null,
    [property: Description("auto, fill, fit or stretch.")] string? ImageFit = null,
    [property: Description("6 to 200; 0 for the default.")] double? TextSize = null,
    [property: Description("A font on the user's computer.")] string? Font = null,
    bool? Bold = null,
    bool? Italic = null,
    [property: Description("left, center or right.")] string? TextAlign = null,
    [property: Description("top, middle or bottom.")] string? TextPosition = null,
    [property: Description("Long text goes on on the next line.")] bool? Wrap = null,
    [property: Description("The tile's first color, #RRGGBB. Needs showTile.")] string? TileFrom = null,
    [property: Description("The color the tile runs to.")] string? TileTo = null,
    [property: Description("How round the tile is, 0 to 50.")] double? TileCorners = null);

/// <summary>A change to a node, or a new one.</summary>
internal sealed record McpNodeChange(
    [property: Description("An id the workflow has, to change that node; a new id to add one.")] string Id,
    [property: Description("For a new node: trigger, action, wait, if, … (describe_workflows).")] string? Kind = null,
    [property: Description("Only the settings to change; the others stay.")] Dictionary<string, JsonElement>? Settings = null,
    [property: Description("For an action node: the action's id from find_actions.")] string? Action = null,
    [property: Description("For an action node: the action's settings to change.")] Dictionary<string, JsonElement>? ActionSettings = null,
    string? Title = null);

/// <summary>Calls DeckHost's local API: over HTTP from an AI app's process, or directly for the assistant inside DeckHost.</summary>
internal interface IDeckApi
{
    /// <summary>The answer as a tool result: JSON as text, a picture as an image, a refusal as an error the assistant can read.</summary>
    Task<CallToolResult> CallAsync(HttpMethod method, string path, object? body = null, CancellationToken cancellation = default);
}

/// <summary>A tool and what it may do. Its function returns a <see cref="CallToolResult"/>.</summary>
/// <param name="ReadOnly">It only looks.</param>
/// <param name="Destructive">It can replace or remove something, or make things happen for real.</param>
internal sealed record DeckTool(AIFunction Function, string Title, bool ReadOnly, bool Destructive)
{
    public string Name => Function.Name;
}

/// <summary>The tools an AI assistant gets. Each one is one call to the local API.</summary>
internal sealed class DeckTools(IDeckApi client)
{
    public const string Instructions =
        """
        DeckHost runs physical control surfaces (Stream Deck, MiraBox N4 Pro, a Web Deck in a browser). A device shows one layout at a time: a profile, one of its pages, or a folder. Each control (key.0, encoder.0, touch.0, …) of a layout has one assignment: an action with settings, or a workflow of nodes and links.

        To set up a control: list_devices for the control ids and what each can do, list_layouts and get_layout for what is there, find_actions for an action and its settings, then set_control. Read describe_workflows before building a workflow, also for expressions (several actions, waits, conditions, or something that starts by itself on a time, a variable, an app, a hotkey, a webhook or a device).
        To change a workflow that is there, use edit_workflow with only what changes. test_control says what a control would do without doing it; get_run_log says what workflows did, with the reason when something failed. read_control gives a control's current values, such as a Counter's number.
        Variables are global, or belong to one profile or one control (scope). Before delete_variable, find_variable_uses shows what needs it.
        Look before you change: set_control refuses to put something over another assignment unless replace is true; ask the user first when they didn't ask for that. Their undo (Ctrl+Z in DeckHost) takes changes to the device they are editing back, and so does undo. delete_layout and restore_backup make a backup first.
        press_control does what the key does for real (it can start programs or switch a stream), so only press what the user asked for. Secret settings read as "(hidden)"; send that back to keep them.
        """;

    public const string SeeControl = "see_control";

    private const string DeviceHelp = "The device's id from list_devices.";
    private const string LayoutHelp = "The layout's id from list_layouts.";
    private const string ControlHelp = "The control's id, e.g. key.0.";

    private const string VariableHelp = "The variable's name.";
    private const string ScopeHelp = "Whose variable: global (default), profile or control.";
    private const string ScopeLayoutHelp = "For scope profile: the layout's id.";
    private const string ScopeDeviceHelp = "For scope control: the device's id.";
    private const string ScopeControlHelp = "For scope control: the control's id.";

    public IEnumerable<DeckTool> All()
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
        yield return Look(SeeControl, "See a control", "A picture of what a key or touch zone shows on the device now.",
            ([Description(DeviceHelp)] string device, [Description(ControlHelp)] string control, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Get, $"devices/{Part(device)}/controls/{Part(control)}/picture", null, c));
        yield return Look("list_variables", "List variables", "DeckHost's variables with their values and scope: system (DeckHost's own), global, profile (one layout's workflows) or control (one control's workflow).",
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Get, "variables", null, c));
        yield return Look("find_variable_uses", "Find what uses a variable", "Every workflow node, action and background that reads or sets a variable. A plugin that uses one without saying so can't be seen.",
            ([Description(VariableHelp)] string name, [Description(ScopeHelp)] string? scope = null, [Description(ScopeLayoutHelp)] string? layout = null,
             [Description(ScopeDeviceHelp)] string? device = null, [Description(ScopeControlHelp)] string? control = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Get, $"variables/{Part(name)}/uses{Query(("scope", scope), ("layout", layout), ("device", device), ("control", control))}", null, c));
        yield return Look("read_control", "Read a control's values", "What a control keeps now, such as a Counter's number (counter), its last error (lastError) and its workflow's own variables.",
            ([Description(DeviceHelp)] string device, [Description(ControlHelp)] string control, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Get, $"devices/{Part(device)}/controls/{Part(control)}/values", null, c));
        yield return Look("test_control", "Test a control without running it", "What a control would do for an input: the actions that would run, a workflow's steps and the variables it would change. Nothing happens for real, so this is safe for any key.",
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control,
             [Description("press (default), hold, double, turn-left, turn-right, swipe-left, swipe-right, or what starts a workflow by itself: profile, variable-changed, app-in-front, timer, hotkey, webhook, device-connected, device-disconnected.")] string? input = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"layouts/{Part(layout)}/controls/{Part(control)}/test", new { input }, c));
        yield return Look("get_run_log", "Read the workflow run log", "The last steps of workflow runs, oldest first: what started, which nodes ran, and why something failed.",
            ([Description("Only this device.")] string? device = null, [Description("Only this control.")] string? control = null,
             [Description("How many of the last steps; 100 when left out, 1000 are kept.")] int? limit = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Get, $"workflow-runs{Query(("device", device), ("control", control), ("limit", limit?.ToString(CultureInfo.InvariantCulture)))}", null, c));
        yield return Look("list_shared_workflows", "List shared workflows", "The workflows that call nodes run (by id), what is in them and what uses them. They are made in DeckHost's workflow editor.",
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Get, "shared-workflows", null, c));
        yield return Look("find_icons", "Find icons", "Icons for a control: installed ones, and open-source ones from Iconify (online), which DeckHost downloads when one is used.",
            ([Description("English words, e.g. 'microphone off'.")] string search, CancellationToken c = default) => client.CallAsync(HttpMethod.Get, $"icons?search={Part(search)}", null, c));
        yield return Look("list_backups", "List backups", "Backups of all profiles, newest first.",
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Get, "backups", null, c));

        yield return Do("show_layout", "Show a layout", "Switches a device to a profile, page or folder.", destructive: false,
            ([Description(DeviceHelp)] string device, [Description("The layout's id, or a profile's name.")] string layout, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"devices/{Part(device)}/show", new { layout }, c));
        yield return Do("press_control", "Press a control", "Presses, holds, turns or swipes a control of the layout the device shows. Its action runs for real.", destructive: true,
            ([Description(DeviceHelp)] string device, [Description(ControlHelp)] string control,
             [Description("press (default), hold, turn-left, turn-right, swipe-left or swipe-right.")] string? input = null,
             [Description("How many times or steps; 1 when left out, 50 at most.")] int? times = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"devices/{Part(device)}/controls/{Part(control)}/input", new { input, times }, c));
        yield return Do("set_variable", "Set a variable", "Sets a user variable; workflows that wait for it start.", destructive: false,
            ([Description(VariableHelp)] string name, [Description("Its new value.")] string value, [Description(ScopeHelp)] string? scope = null, [Description(ScopeLayoutHelp)] string? layout = null,
             [Description(ScopeDeviceHelp)] string? device = null, [Description(ScopeControlHelp)] string? control = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Put, $"variables/{Part(name)}{Query(("scope", scope), ("layout", layout), ("device", device), ("control", control))}", new { value }, c));
        yield return Do("delete_variable", "Delete a variable", "Removes a user variable. Refused while something uses it, unless force is true.", destructive: true,
            ([Description(VariableHelp)] string name, [Description(ScopeHelp)] string? scope = null, [Description(ScopeLayoutHelp)] string? layout = null,
             [Description(ScopeDeviceHelp)] string? device = null, [Description(ScopeControlHelp)] string? control = null,
             [Description("Remove it although it is used; what sets it makes it again.")] bool? force = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Delete, $"variables/{Part(name)}{Query(("scope", scope), ("layout", layout), ("device", device), ("control", control), ("force", force == true ? "true" : null))}", null, c));

        yield return Do("set_control", "Set a control", "Puts an action or a workflow on a control, or changes its settings and look. What is left out stays as it is while the action stays the same.", destructive: true,
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control,
             [Description("The action's id from find_actions. Leave out to keep the action.")] string? action = null,
             [Description("The action's settings by key.")] Dictionary<string, JsonElement>? settings = null,
             [Description("A workflow instead of one action (describe_workflows).")] McpWorkflow? workflow = null,
             [Description("The control's own text; empty takes it off.")] string? text = null,
             [Description("#RRGGBB; empty for the default.")] string? textColor = null,
             [Description("#RRGGBB; empty for none.")] string? backgroundColor = null,
             [Description("Draw the action's colored tile behind its icon.")] bool? showTile = null,
             [Description("Its icon, picture, text layout and tile colors.")] McpLook? look = null,
             [Description("Put it over the different action the control has now.")] bool? replace = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Put, $"layouts/{Part(layout)}/controls/{Part(control)}", new { action, settings, workflow, text, textColor, backgroundColor, showTile, look, replace = replace ?? false }, c));
        yield return Do("edit_workflow", "Edit a workflow", "Changes parts of the workflow on a control and leaves the rest as it is: change or add nodes, remove nodes with their links, add or remove links.", destructive: true,
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control,
             [Description("Nodes to change (by id, only what changes) or to add.")] IReadOnlyList<McpNodeChange>? nodes = null,
             [Description("Ids of nodes to take out.")] IReadOnlyList<string>? removeNodes = null,
             [Description("Links to add.")] IReadOnlyList<McpLink>? links = null,
             [Description("Links to take out.")] IReadOnlyList<McpLink>? removeLinks = null,
             [Description("restart, ignore, parallel or stop.")] string? whileRunning = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Patch, $"layouts/{Part(layout)}/controls/{Part(control)}/workflow", new { nodes, removeNodes, links, removeLinks, whileRunning }, c));
        yield return Do("move_control", "Move, copy or swap controls", "Moves what a control does, with its look, to another control, also on another page, profile or device. When the target does something, the two swap places.", destructive: true,
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control,
             [Description("The control it goes to; the same one when left out (with toLayout).")] string? toControl = null,
             [Description("The layout it goes to; the same one when left out.")] string? toLayout = null,
             [Description("Copy it and keep the original.")] bool? copy = null,
             [Description("Let a copy go over what the target does.")] bool? replace = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"layouts/{Part(layout)}/controls/{Part(control)}/move", new { control = toControl, layout = toLayout, copy = copy ?? false, replace = replace ?? false }, c));
        yield return Do("clear_control", "Clear a control", "Takes off what a control does.", destructive: true,
            ([Description(LayoutHelp)] string layout, [Description(ControlHelp)] string control, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Delete, $"layouts/{Part(layout)}/controls/{Part(control)}", null, c));
        yield return Do("create_profile", "Create a profile", "Adds an empty profile to a device.", destructive: false,
            ([Description(DeviceHelp)] string device, [Description("The profile's name.")] string name, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, "layouts", new { device, name }, c));
        yield return Do("add_page", "Add a page", "Adds an empty page to a profile.", destructive: false,
            ([Description("The profile's id from list_layouts.")] string layout, [Description("The page's name; numbered when left out.")] string? name = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"layouts/{Part(layout)}/pages", new { name }, c));
        yield return Do("change_layout", "Rename or reorder a layout", "Gives a profile, page or folder another name, or a profile or page another place.", destructive: false,
            ([Description(LayoutHelp)] string layout, [Description("The new name.")] string? name = null,
             [Description("From 1: the place among the device's profiles, or the page number (page 1 is the profile itself).")] int? position = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Patch, $"layouts/{Part(layout)}", new { name, position }, c));
        yield return Do("copy_layout", "Copy a layout", "Copies a profile with its pages and folders, or a page with its folders.", destructive: false,
            ([Description(LayoutHelp)] string layout, [Description("The copy's name.")] string? name = null, CancellationToken c = default) =>
                client.CallAsync(HttpMethod.Post, $"layouts/{Part(layout)}/copy", new { name }, c));
        yield return Do("delete_layout", "Delete a layout", "Deletes a profile, page or folder with everything on it, after making a backup. Only when the user asked for it.", destructive: true,
            ([Description(LayoutHelp)] string layout, CancellationToken c = default) => client.CallAsync(HttpMethod.Delete, $"layouts/{Part(layout)}", null, c));
        yield return Do("undo", "Undo or redo", "Takes the last change to a control back (or does it again), on the device open in DeckHost's editor. It can also be a change the user made, so tell them what was undone.", destructive: true,
            ([Description("Do again what was undone last.")] bool? redo = null, CancellationToken c = default) => client.CallAsync(HttpMethod.Post, "undo", new { redo = redo ?? false }, c));
        yield return Do("back_up", "Back up all profiles", "Makes a backup of all profiles now.", destructive: false,
            (CancellationToken c = default) => client.CallAsync(HttpMethod.Post, "backups", null, c));
        yield return Do("restore_backup", "Restore a backup", "Replaces all profiles of all devices with a backup; the state before it is backed up first. Only when the user asked for it.", destructive: true,
            ([Description("The backup's name from list_backups.")] string name, CancellationToken c = default) => client.CallAsync(HttpMethod.Post, $"backups/{Part(name)}/restore", null, c));
    }

    /// <summary>The parameters that are given, as a query.</summary>
    private static string Query(params (string Name, string? Value)[] parameters)
    {
        var given = parameters.Where(static parameter => !string.IsNullOrEmpty(parameter.Value)).Select(static parameter => $"{parameter.Name}={Part(parameter.Value!)}").ToList();
        return given.Count == 0 ? string.Empty : "?" + string.Join('&', given);
    }

    private static DeckTool Look(string name, string title, string description, Delegate call) => new(Function(name, description, call), title, ReadOnly: true, Destructive: false);

    private static DeckTool Do(string name, string title, string description, bool destructive, Delegate call) => new(Function(name, description, call), title, ReadOnly: false, destructive);

    private static AIFunction Function(string name, string description, Delegate call) => AIFunctionFactory.Create(call, new AIFunctionFactoryOptions
    {
        Name = name,
        Description = description,
        SerializerOptions = McpJsonUtilities.DefaultOptions,
        MarshalResult = static (result, _, _) => ValueTask.FromResult(result),
    });

    private static string Part(string text) => Uri.EscapeDataString(text);
}
