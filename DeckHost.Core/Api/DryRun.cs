using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Models;
using DeckHost.Core.State;
using DeckHost.Core.Workflows;

namespace DeckHost.Core.Api;

/// <summary>
/// Says what a control would do for an input, without doing it: its workflow (or Multi Action) runs in an engine of its
/// own, on a copy of the variables, and an action is only written down. Waits are skipped.
/// </summary>
internal static class DryRun
{
    /// <summary>The most steps that are listed; a Repeat can make thousands.</summary>
    internal const int MaxSteps = 300;

    private const string VariablePrefix = "vars.";

    /// <param name="variables">What the store holds now, for the copy.</param>
    public static ApiTestResult Run(
        DeviceProfile layout,
        ControlBinding binding,
        string input,
        IEnumerable<KeyValuePair<string, object?>> variables,
        Func<string, Workflow?> sharedWorkflow)
    {
        var (type, value, triggers) = InputOf(input);
        var asked = new DeviceInputEvent(layout.DeviceId, binding.ControlId, type, value);
        var actions = new List<ApiTestAction>();
        if (binding.ActionKind == ProfileActionKind.Single)
        {
            if (WorkflowTriggers.IsEvent(input))
            {
                return new ApiTestResult(input, [], null, null, "Nothing: only a workflow starts by itself.");
            }

            Note(binding.Action, asked);
            return new ApiTestResult(input, actions, null, null, "The action gets this input for real. Its settings and description say which inputs it reacts to.");
        }

        using var copy = new VariableStore();
        foreach (var (key, stored) in variables)
        {
            copy.Publish(key, stored);
        }

        var workflow = WorkflowConverter.FromBinding(binding);
        if (binding.ActionKind == ProfileActionKind.MultiActionSwitch && workflow.Nodes.FirstOrDefault(static node => node.Kind == WorkflowNodeKinds.Toggle) is { } toggle)
        {
            // The switch keeps its next set under another name than a Toggle node.
            copy.Publish(
                WorkflowEngine.ToggleKey(layout.DeviceId, binding.ControlId, toggle.Id),
                copy.TryGetValue<string>(VariableKeys.For(layout.DeviceId, binding.ControlId, VariableKeys.SwitchState), out var next) && next == StepGroups.Second);
        }

        var before = Values(copy);
        var steps = new List<ApiTestStep>();
        var left = 0;
        var engine = new WorkflowEngine(copy, (action, happened, _, _) =>
        {
            if (happened.EventType != InputCapabilities.Release)
            {
                Note(action, happened);
            }

            return true;
        })
        {
            SharedWorkflows = sharedWorkflow,
        };
        engine.Traced += trace =>
        {
            if (steps.Count < MaxSteps)
            {
                steps.Add(new ApiTestStep(trace.NodeId, NameOf(trace.Kind), trace.Detail, trace.WorkflowId));
            }
            else
            {
                left++;
            }
        };

        // A real press fires several triggers (down, up, tap); a double press takes the place of the tap.
        var listens = WorkflowEngine.TriggersOf(workflow);
        var started = false;
        foreach (var trigger in triggers.Where(listens.Contains))
        {
            started |= engine.Fire(layout, binding with { ActionKind = ProfileActionKind.Workflow, Workflow = workflow }, trigger, asked, NullActionHost.Instance);
        }

        var after = Values(copy);
        var changed = after.Where(pair => before.GetValueOrDefault(pair.Key, string.Empty) != pair.Value).Select(pair =>
        {
            var described = ApiVariables.Describe(VariableCatalog.Describe(pair.Key, pair.Value));
            return new ApiTestVariable(described.Name, described.Scope, before.GetValueOrDefault(pair.Key, string.Empty), pair.Value);
        }).ToList();
        var note = workflow.IsOff
            ? "Nothing starts: this workflow is turned off on the Automations page."
            : !started
            ? $"Nothing starts: it waits for {string.Join(", ", listens.Order(StringComparer.Ordinal))}."
            : "Nothing ran for real. Waits were skipped, every action counted as run, and values that actions would store are not known."
              + (left > 0 ? $" {left} more steps were left out." : string.Empty);
        return new ApiTestResult(input, [.. actions.Take(MaxSteps)], steps, changed, note);

        void Note(ActionReference action, DeviceInputEvent happened) => actions.Add(new ApiTestAction($"{action.PluginId}:{action.ActionId}", action.ActionName, NameOf(happened)));
    }

    /// <summary>What an input is for the action, and the triggers a workflow gets from it.</summary>
    private static (InputCapabilities Type, int Value, string[] Triggers) InputOf(string input) => input switch
    {
        ApiInputs.Press => (InputCapabilities.Press, 1, [WorkflowTriggers.Down, WorkflowTriggers.Up, WorkflowTriggers.Tap]),
        ApiInputs.Hold => (InputCapabilities.LongPress, 1, [WorkflowTriggers.Down, WorkflowTriggers.Hold, WorkflowTriggers.Up]),
        ApiInputs.TurnLeft => (InputCapabilities.Rotate, -1, [WorkflowTriggers.RotateLeft]),
        ApiInputs.TurnRight => (InputCapabilities.Rotate, 1, [WorkflowTriggers.RotateRight]),
        ApiInputs.SwipeLeft => (InputCapabilities.Swipe, -1, [WorkflowTriggers.SwipeLeft]),
        ApiInputs.SwipeRight => (InputCapabilities.Swipe, 1, [WorkflowTriggers.SwipeRight]),
        WorkflowTriggers.DoublePress => (InputCapabilities.Press, 1, [WorkflowTriggers.Down, WorkflowTriggers.Up, WorkflowTriggers.DoublePress]),
        _ when WorkflowTriggers.IsEvent(input) => (InputCapabilities.Press, 1, [input]),
        _ => throw new ApiException(400, $"'{input}' isn't an input. Inputs: {string.Join(", ", ApiInputs.All)}, {WorkflowTriggers.DoublePress}; or what starts a workflow by itself: " +
                                         $"{string.Join(", ", WorkflowTriggers.ProfileShown, WorkflowTriggers.VariableChanged, WorkflowTriggers.AppInFront, WorkflowTriggers.Timer, WorkflowTriggers.Hotkey, WorkflowTriggers.Webhook, WorkflowTriggers.DeviceConnected, WorkflowTriggers.DeviceDisconnected)}."),
    };

    private static string NameOf(DeviceInputEvent input) => (input.EventType, input.Value) switch
    {
        (InputCapabilities.LongPress, _) => ApiInputs.Hold,
        (InputCapabilities.Rotate, < 0) => ApiInputs.TurnLeft,
        (InputCapabilities.Rotate, _) => ApiInputs.TurnRight,
        (InputCapabilities.Swipe, < 0) => ApiInputs.SwipeLeft,
        (InputCapabilities.Swipe, _) => ApiInputs.SwipeRight,
        _ => ApiInputs.Press,
    };

    public static string NameOf(WorkflowTraceKind kind) => kind.ToString().ToLowerInvariant();

    private static Dictionary<string, string> Values(VariableStore store) =>
        store.Snapshot(VariablePrefix).ToDictionary(static pair => pair.Key, static pair => pair.Value?.ToString() ?? string.Empty, StringComparer.Ordinal);
}
