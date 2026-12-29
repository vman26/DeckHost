using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DeckHost.Core.Api;

/// <summary>A device in the local API.</summary>
/// <param name="Shown">The id of the layout it shows.</param>
public sealed record ApiDevice(string Id, string Name, bool Connected, string? Shown, IReadOnlyList<ApiControl> Controls);

/// <summary>A key, knob or touch zone of a device. The position is in layout units, for telling where it is.</summary>
/// <param name="Inputs">What it can be asked to do (<see cref="ApiInputs"/>).</param>
/// <param name="HasPicture">Whether it has a display of its own.</param>
public sealed record ApiControl(string Id, string Name, string Type, IReadOnlyList<string> Inputs, bool HasPicture, double X, double Y, double Width, double Height);

/// <summary>A profile, page or folder.</summary>
/// <param name="Kind"><c>profile</c>, <c>page</c> or <c>folder</c>.</param>
/// <param name="Parent">For a page or folder: the layout it belongs to.</param>
/// <param name="Shown">Whether its device shows it now.</param>
/// <param name="Controls">What its controls do; null in the list of layouts.</param>
public sealed record ApiLayout(string Id, string Name, string Device, string Kind, string? Parent, bool Shown, IReadOnlyList<ApiAssignment>? Controls = null);

/// <summary>What a control does.</summary>
/// <param name="Kind"><c>action</c>, <c>multi-action</c>, <c>multi-action-switch</c>, <c>key-logic</c> or <c>workflow</c>.</param>
/// <param name="Action">The action's id (<c>plugin:action</c>).</param>
/// <param name="Settings">The action's settings; secret ones as <see cref="ApiText.Hidden"/>.</param>
public sealed record ApiAssignment(string Control, string Kind, string Action, string ActionName)
{
    public IReadOnlyDictionary<string, string>? Settings { get; init; }

    public string? Text { get; init; }

    public string? TextColor { get; init; }

    public string? BackgroundColor { get; init; }

    public bool? ShowTile { get; init; }

    /// <summary>The rest of its look; null when nothing of it was changed.</summary>
    public ApiLook? Look { get; init; }

    /// <summary>
    /// What a Stream Deck plugin keeps for this key (set on the plugin's own page in DeckHost's editor). Values that look
    /// secret are <see cref="ApiText.Hidden"/>.
    /// </summary>
    public JsonObject? PluginSettings { get; init; }

    /// <summary>The actions of a Multi Action, Multi Action Switch or Key Logic, in order.</summary>
    public IReadOnlyList<ApiStep>? Steps { get; init; }

    public ApiWorkflow? Workflow { get; init; }
}

public sealed record ApiStep(string Action, string ActionName, string? Group, int DelayMs, IReadOnlyDictionary<string, string>? Settings)
{
    /// <inheritdoc cref="ApiAssignment.PluginSettings"/>
    public JsonObject? PluginSettings { get; init; }
}

/// <summary>A control's icon, picture, text layout and tile. In a change, what is left out stays and an empty text is the default.</summary>
public sealed record ApiLook
{
    /// <summary>Takes the place of the action's icon: an icon from <c>GET /icons</c>.</summary>
    public string? Icon { get; init; }

    /// <summary>A picture file on this computer (its full path).</summary>
    public string? Image { get; init; }

    /// <summary><see cref="Contracts.Models.ImageFits"/>: auto, fill, fit or stretch.</summary>
    public string? ImageFit { get; init; }

    /// <summary>The size of the text; 0 for the default.</summary>
    public double? TextSize { get; init; }

    public string? Font { get; init; }

    public bool? Bold { get; init; }

    public bool? Italic { get; init; }

    /// <summary>left, center or right.</summary>
    public string? TextAlign { get; init; }

    /// <summary>top, middle or bottom.</summary>
    public string? TextPosition { get; init; }

    /// <summary>Whether long text goes on on the next line.</summary>
    public bool? Wrap { get; init; }

    /// <summary>The tile's first color, #RRGGBB (seen while the tile is shown).</summary>
    public string? TileFrom { get; init; }

    /// <summary>The color it runs to.</summary>
    public string? TileTo { get; init; }

    /// <summary>How round its corners are, 0 to 50 percent.</summary>
    public double? TileCorners { get; init; }
}

/// <summary>A workflow in the local API: nodes and the links between them. Positions are left to DeckHost.</summary>
public sealed record ApiWorkflow(IReadOnlyList<ApiWorkflowNode>? Nodes, IReadOnlyList<ApiWorkflowLink>? Links)
{
    /// <summary>What a trigger does while its previous run is going (<see cref="Contracts.Models.WorkflowConcurrency"/>).</summary>
    public string? WhileRunning { get; init; }

    public string? Name { get; init; }
}

/// <param name="Kind">One of <see cref="Contracts.Models.WorkflowNodeKinds"/>.</param>
/// <param name="Settings">The node's own settings.</param>
/// <param name="Action">For an action node: the action's id (<c>plugin:action</c>).</param>
/// <param name="ActionSettings">For an action node: the action's settings.</param>
public sealed record ApiWorkflowNode(
    string? Id,
    string? Kind,
    [property: JsonConverter(typeof(ApiSettingsConverter))] IReadOnlyDictionary<string, string>? Settings = null,
    string? Action = null,
    [property: JsonConverter(typeof(ApiSettingsConverter))] IReadOnlyDictionary<string, string>? ActionSettings = null,
    string? Title = null);

/// <param name="Port">The output of <paramref name="From"/>; <c>next</c> when left out.</param>
public sealed record ApiWorkflowLink(string? From, string? To, string? Port = null);

/// <summary>An action that can go on a control.</summary>
/// <param name="Id"><c>plugin:action</c>.</param>
/// <param name="Inputs">The inputs a control needs for it.</param>
/// <param name="NeedsDisplay">Whether the control needs a display.</param>
/// <param name="SetUpInDeckHost">Its settings are on a page of its own in DeckHost's editor (Stream Deck plugins), so they can't be set here.</param>
public sealed record ApiAction(
    string Id,
    string Name,
    string Plugin,
    string? Description,
    IReadOnlyList<string> Inputs,
    bool NeedsDisplay,
    bool SetUpInDeckHost,
    IReadOnlyList<ApiSetting> Settings);

/// <summary>A setting of an action or a workflow node.</summary>
/// <param name="OnlyWhen">The setting counts only while another one has one of these values.</param>
/// <param name="PerInput">It can differ per input: <c>key@press</c>, <c>key@rotate-left</c> and so on.</param>
public sealed record ApiSetting(
    string Key,
    string Label,
    string Kind,
    string? Default,
    string? Description,
    IReadOnlyList<ApiOption>? Options,
    double? Minimum,
    double? Maximum,
    ApiCondition? OnlyWhen,
    bool? PerInput);

public sealed record ApiOption(string Value, string Label);

public sealed record ApiCondition(string Key, IReadOnlyList<string> Values);

/// <summary>
/// A change to a control. With an action or a workflow the control gets that; what is left out keeps its value when
/// the action stays the same.
/// </summary>
public sealed record ApiControlChange
{
    /// <summary>The action to put on the control (<c>plugin:action</c>).</summary>
    public string? Action { get; init; }

    [JsonConverter(typeof(ApiSettingsConverter))]
    public IReadOnlyDictionary<string, string>? Settings { get; init; }

    /// <summary>The control's own text; empty takes it off.</summary>
    public string? Text { get; init; }

    /// <summary>#RRGGBB; empty for the default.</summary>
    public string? TextColor { get; init; }

    /// <summary>#RRGGBB; empty for none.</summary>
    public string? BackgroundColor { get; init; }

    /// <summary>Whether the action's colored tile is drawn behind its icon.</summary>
    public bool? ShowTile { get; init; }

    public ApiLook? Look { get; init; }

    public ApiWorkflow? Workflow { get; init; }

    /// <summary>Allows putting another action over the one the control has.</summary>
    public bool Replace { get; init; }
}

/// <summary>The result of a change: what the control does now, and what it did before when that was replaced or removed.</summary>
public sealed record ApiChangeResult(ApiAssignment? Control, ApiAssignment? Before)
{
    /// <summary>Something the caller should know (links that were left out).</summary>
    public string? Note { get; init; }
}

public sealed record ApiNewProfile(string? Device, string? Name);

public sealed record ApiNewPage(string? Name);

public sealed record ApiShow(string? Layout);

public sealed record ApiInput(string? Input, int? Times);

/// <param name="Scope"><c>system</c>, <c>global</c>, <c>profile</c> (one layout's workflows) or <c>control</c> (one control's workflow).</param>
/// <param name="Layout">For a profile variable: the layout it belongs to.</param>
/// <param name="Device">For a control variable: the control's device.</param>
public sealed record ApiVariable(string Name, string Value, string Type, bool CanChange, string Scope, string? Layout = null, string? Device = null, string? Control = null);

/// <summary>A place that reads or sets a variable.</summary>
/// <param name="Layout">The layout it is on; null in a shared workflow.</param>
/// <param name="SharedWorkflow">The shared workflow it is in; null on a control.</param>
/// <param name="Node">For a workflow: the node.</param>
/// <param name="Sets">Whether it changes the variable.</param>
public sealed record ApiVariableUse(string Where, bool Sets)
{
    public string? Device { get; init; }

    public string? Layout { get; init; }

    public string? LayoutName { get; init; }

    public string? Control { get; init; }

    public string? SharedWorkflow { get; init; }

    public string? Node { get; init; }
}

/// <summary>A new name or place for a layout; what is left out stays.</summary>
/// <param name="Position">From 1: the place among the device's profiles, or the page number.</param>
public sealed record ApiLayoutChange(string? Name, int? Position);

public sealed record ApiCopyLayout(string? Name);

/// <summary>Where a control's assignment goes.</summary>
/// <param name="Layout">Another layout; null for the same one.</param>
/// <param name="Copy">Keeps it where it was, too.</param>
/// <param name="Replace">Lets a copy go over what the target has. A move swaps the two instead.</param>
public sealed record ApiMove(string? Control, string? Layout = null, bool Copy = false, bool Replace = false);

/// <summary>What the two controls do after a move.</summary>
public sealed record ApiMoveResult(ApiAssignment? Source, ApiAssignment? Target, bool Swapped);

/// <summary>Changes to parts of a workflow; everything else stays as it is.</summary>
public sealed record ApiWorkflowEdit
{
    /// <summary>
    /// Nodes to add, or to change when the workflow has one with that id: then only the settings given change.
    /// </summary>
    public IReadOnlyList<ApiWorkflowNode>? Nodes { get; init; }

    /// <summary>Ids of nodes to take out, with their links.</summary>
    public IReadOnlyList<string>? RemoveNodes { get; init; }

    public IReadOnlyList<ApiWorkflowLink>? Links { get; init; }

    public IReadOnlyList<ApiWorkflowLink>? RemoveLinks { get; init; }

    public string? WhileRunning { get; init; }
}

/// <summary>A workflow that Call nodes run, with who calls it.</summary>
public sealed record ApiSharedWorkflow(string Id, string Name, ApiWorkflow Workflow, IReadOnlyList<string> UsedBy);

/// <param name="Redo">Does again what was undone last.</param>
public sealed record ApiUndo(bool Redo = false);

/// <param name="More">Whether there is another step.</param>
public sealed record ApiUndoResult(string Done, bool More);

/// <param name="Name">What <c>POST /backups/{name}/restore</c> takes.</param>
public sealed record ApiBackup(string Name, DateTimeOffset At);

/// <summary>An icon for <see cref="ApiLook.Icon"/>.</summary>
/// <param name="Icon">What to give as the icon.</param>
/// <param name="License">The license of the icon's set, for an online one.</param>
public sealed record ApiIcon(string Icon, string Name, string Set, string? License = null);

/// <summary>One line of what workflows did.</summary>
/// <param name="Kind">started, node, finished, stopped, failed, …</param>
public sealed record ApiRunStep(DateTimeOffset At, int Run, string Device, string Layout, string Control, string? Node, string Kind, string Detail, string? SharedWorkflow = null);

/// <summary>What would happen, without it happening.</summary>
/// <param name="Actions">The actions that would run, in order.</param>
/// <param name="Steps">Every step of the workflow; null for a plain action.</param>
/// <param name="Variables">The variables the workflow would change.</param>
public sealed record ApiTestResult(string Input, IReadOnlyList<ApiTestAction> Actions, IReadOnlyList<ApiTestStep>? Steps, IReadOnlyList<ApiTestVariable>? Variables, string Note);

/// <param name="As">press, hold, turn-left, … as the action would get it.</param>
public sealed record ApiTestAction(string Action, string ActionName, string As);

public sealed record ApiTestStep(string? Node, string Kind, string Detail, string? SharedWorkflow = null);

public sealed record ApiTestVariable(string Name, string Scope, string Before, string After);

/// <param name="Input">One of <see cref="ApiInputs"/>, or a trigger such as <c>double</c>, <c>timer</c> or <c>webhook</c>.</param>
public sealed record ApiTest(string? Input);

public sealed record ApiVariableValue([property: JsonConverter(typeof(ApiTextConverter))] string? Value);

/// <summary>What a control can be asked to do, as text.</summary>
public static class ApiInputs
{
    public const string Press = "press";
    public const string Hold = "hold";
    public const string TurnLeft = "turn-left";
    public const string TurnRight = "turn-right";
    public const string SwipeLeft = "swipe-left";
    public const string SwipeRight = "swipe-right";

    public static IReadOnlyList<string> All { get; } = [Press, Hold, TurnLeft, TurnRight, SwipeLeft, SwipeRight];
}

public static class ApiText
{
    /// <summary>Stands for a secret setting's value; sent back, it keeps the value.</summary>
    public const string Hidden = "(hidden)";
}

/// <summary>A request the API can't fulfil: the HTTP status and what to tell the caller.</summary>
public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Settings are text in DeckHost; numbers and true/false are taken too.</summary>
public sealed class ApiSettingsConverter : JsonConverter<IReadOnlyDictionary<string, string>>
{
    public override IReadOnlyDictionary<string, string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Settings are an object with a value per setting.");
        }

        return document.RootElement.EnumerateObject().ToDictionary(static property => property.Name, static property => ApiTextConverter.TextOf(property.Value), StringComparer.Ordinal);
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyDictionary<string, string> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (key, text) in value)
        {
            writer.WriteString(key, text);
        }

        writer.WriteEndObject();
    }
}

/// <summary>A value that DeckHost keeps as text, given as text, a number or true/false.</summary>
public sealed class ApiTextConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return TextOf(document.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public static string TextOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Null => string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };
}
