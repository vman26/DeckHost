using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DeckHost.App.Mcp;
using DeckHost.App.SystemPlugins;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.Assistant;

/// <summary>What the user is asked before the assistant goes on.</summary>
/// <param name="Text">The question.</param>
/// <param name="Details">What exactly would run; empty when the question says it all.</param>
internal sealed record AssistantQuestion(string Text, string Details = "");

/// <summary>
/// Decides which tool calls need the user's yes. Changes to controls don't: they show at once and can be taken back.
/// Asked first are the things that can't (pressing a control, setting a variable) and putting on something that runs a
/// program, opens a file or address, types, or starts by itself, since text the model read could have asked for it.
/// </summary>
internal sealed class AssistantGate(IDeckApi api, Func<string, string, string> controlName, Func<string, string> layoutName)
{
    private static readonly HashSet<string> ActsOutside = new(
        new[] { "system.command", "system.launch", "system.open", "system.http", "system.hotkey", "system.type-text" }.Select(static id => $"{SystemPluginSet.SystemControlsPluginId}:{id}"),
        StringComparer.OrdinalIgnoreCase);

    public async Task<AssistantQuestion?> QuestionForAsync(string tool, IReadOnlyDictionary<string, JsonElement> input)
    {
        switch (tool)
        {
            case "press_control":
                return new AssistantQuestion($"Use {Text(input, "control")} on the device for real? ({Text(input, "input") ?? ApiInputs.Press}{(Text(input, "times") is { } times and not "1" ? $", {times} times" : string.Empty)})");
            case "set_variable":
                return new AssistantQuestion($"Set the variable {Text(input, "name")}? Workflows that wait for it start.", Text(input, "value") ?? string.Empty);
            case "delete_variable":
                return new AssistantQuestion($"Delete the variable {Text(input, "name")}?", Text(input, "force") == "true" ? "Also when something still uses it." : string.Empty);
            case "delete_layout":
                return new AssistantQuestion($"Delete {layoutName(Text(input, "layout") ?? string.Empty)} with everything on it?", "DeckHost makes a backup first.");
            case "restore_backup":
                return new AssistantQuestion($"Replace all your profiles with the backup {Text(input, "name")}?", "This is for every device. DeckHost backs up what you have now first.");
            case "undo":
                return new AssistantQuestion(Text(input, "redo") == "true" ? "Redo what was undone last?" : "Undo the last change to a control?", "It can be a change of your own.");
            case "edit_workflow":
                return await QuestionForWorkflowAsync(input);
            case "set_control":
                return await QuestionForControlAsync(input);
            default:
                return null;
        }
    }

    private async Task<AssistantQuestion?> QuestionForControlAsync(IReadOnlyDictionary<string, JsonElement> input)
    {
        var layout = Text(input, "layout") ?? string.Empty;
        var control = Text(input, "control") ?? string.Empty;
        var details = new List<string>();
        var action = Text(input, "action");
        if (action is null && HasValue(input, "settings"))
        {
            // Only settings: they go to the action the control has.
            action = await ActionOnAsync(layout, control);
        }

        if (action is not null && ActsOutside.Contains(action.Trim()))
        {
            details.Add(Describe(action, input.GetValueOrDefault("settings")));
        }

        if (HasValue(input, "workflow") && input["workflow"] is { ValueKind: JsonValueKind.Object } workflow &&
            Property(workflow, "nodes") is { ValueKind: JsonValueKind.Array } nodes)
        {
            AddNodes(details, nodes, before: null);
        }

        return details.Count == 0 ? null : new AssistantQuestion($"Put this on {controlName(layout, control)}?", string.Join(Environment.NewLine, details));
    }

    /// <summary>
    /// A node that is there already keeps what isn't given, so its action and trigger count too: new settings for a
    /// Run Command node change what runs.
    /// </summary>
    private async Task<AssistantQuestion?> QuestionForWorkflowAsync(IReadOnlyDictionary<string, JsonElement> input)
    {
        var layout = Text(input, "layout") ?? string.Empty;
        var control = Text(input, "control") ?? string.Empty;
        var details = new List<string>();
        if (HasValue(input, "nodes") && input["nodes"] is { ValueKind: JsonValueKind.Array } nodes)
        {
            AddNodes(details, nodes, (await OnAsync(layout, control))?.Workflow);
        }

        return details.Count == 0 ? null : new AssistantQuestion($"Change the workflow on {controlName(layout, control)}?", string.Join(Environment.NewLine, details));
    }

    /// <summary>What nodes would do outside DeckHost or start by themselves.</summary>
    private static void AddNodes(List<string> details, JsonElement nodes, ApiWorkflow? before)
    {
        foreach (var node in nodes.EnumerateArray().Where(static node => node.ValueKind == JsonValueKind.Object))
        {
            var id = Property(node, "id") is { ValueKind: JsonValueKind.String } given ? given.GetString()!.Trim() : null;
            var old = before?.Nodes?.FirstOrDefault(known => known.Id == id);
            var action = Property(node, "action") is { ValueKind: JsonValueKind.String } reference ? reference.GetString()!.Trim() : null;
            if (action is null && Property(node, "actionSettings") is { ValueKind: JsonValueKind.Object })
            {
                action = old?.Action;
            }

            if (action is not null && ActsOutside.Contains(action))
            {
                details.Add(Describe(action, Property(node, "actionSettings")));
            }

            if (Property(node, "settings") is { ValueKind: JsonValueKind.Object } settings &&
                ((Property(node, "kind") is { ValueKind: JsonValueKind.String } kind ? kind.GetString()!.Trim() : null) ?? old?.Kind) == WorkflowNodeKinds.Trigger)
            {
                var on = Property(settings, WorkflowKeys.On) is { ValueKind: JsonValueKind.String } chosen ? chosen.GetString()! : old?.Settings?.GetValueOrDefault(WorkflowKeys.On);
                if (on is not null && WorkflowTriggers.IsEvent(on))
                {
                    details.Add($"Starts by itself: {WorkflowTriggers.Describe(on)}");
                }
            }
        }
    }

    private async Task<string?> ActionOnAsync(string layout, string control) => (await OnAsync(layout, control))?.Action;

    private async Task<ApiAssignment?> OnAsync(string layout, string control)
    {
        var answer = await api.CallAsync(System.Net.Http.HttpMethod.Get, $"layouts/{Uri.EscapeDataString(layout)}");
        if (answer.IsError == true || answer.Content.FirstOrDefault() is not TextContentBlock { Text: var text })
        {
            return null;
        }

        return JsonSerializer.Deserialize<ApiLayout>(text, JsonSerializerOptions.Web)?.Controls?
            .FirstOrDefault(assignment => string.Equals(assignment.Control, control, StringComparison.OrdinalIgnoreCase));
    }

    private static string Describe(string action, JsonElement? settings)
    {
        var name = action[(action.LastIndexOf('.') + 1)..];
        var values = settings is { ValueKind: JsonValueKind.Object } given
            ? given.EnumerateObject().Select(static setting => $"{setting.Name}: {ApiTextConverter.TextOf(setting.Value)}")
            : [];
        return $"{name switch
        {
            "command" => "Runs a program",
            "launch" => "Starts an app",
            "open" => "Opens a file or address",
            "http" => "Sends a web request",
            "hotkey" => "Presses a key combination",
            _ => "Types text",
        }} ({string.Join(", ", values)})";
    }

    private static bool HasValue(IReadOnlyDictionary<string, JsonElement> input, string name) =>
        input.TryGetValue(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    private static string? Text(IReadOnlyDictionary<string, JsonElement> input, string name) => HasValue(input, name) ? ApiTextConverter.TextOf(input[name]) : null;

    /// <summary>A property by name, in any casing: that is how the tools read it.</summary>
    private static JsonElement? Property(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }
}
