using DeckHost.Contracts.Models;

namespace DeckHost.Core.Workflows;

/// <summary>
/// What a workflow control looks like: the workflow's own tile, or what one of its action nodes
/// draws when that node is marked <see cref="WorkflowKeys.ShowOnControl"/> (a Counter's count, a clock).
/// </summary>
public static class WorkflowDisplay
{
    /// <summary>The action node the control shows, or null for the workflow's own tile.</summary>
    public static WorkflowNode? ShownNode(Workflow? workflow) =>
        workflow?.Nodes.FirstOrDefault(static node =>
            node is { Kind: WorkflowNodeKinds.Action, Action: not null } && node.EffectiveSettings.GetBool(WorkflowKeys.ShowOnControl));

    /// <summary>
    /// The binding to draw: for a workflow that shows one of its actions, the binding with that
    /// node's action (and its settings) in place of the workflow action; its appearance stays.
    /// Only for drawing: inputs still go to the workflow.
    /// </summary>
    public static ControlBinding ForDrawing(ControlBinding binding) =>
        binding is { ActionKind: ProfileActionKind.Workflow } && ShownNode(binding.Workflow) is { Action: { } shown }
            ? binding with { Action = shown }
            : binding;
}
