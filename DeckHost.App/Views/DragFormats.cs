using Avalonia.Input;
using DeckHost.Contracts.Interfaces;

namespace DeckHost.App.Views;

/// <summary>What can be dragged inside DeckHost (in-process only).</summary>
internal static class DragFormats
{
    /// <summary>An action from the action list (or the action of a dragged control).</summary>
    public static readonly DataFormat<IDeckAction> Action = DataFormat.CreateInProcessFormat<IDeckAction>("ActionPayload");

    /// <summary>The id of a control whose binding is being dragged.</summary>
    public static readonly DataFormat<string> Control = DataFormat.CreateInProcessFormat<string>("AssignedControlPayload");

    /// <summary>The ids of all controls being dragged together (several selected ones), including the one in <see cref="Control"/>.</summary>
    public static readonly DataFormat<string[]> Controls = DataFormat.CreateInProcessFormat<string[]>("AssignedControlsPayload");

    /// <summary>The page or folder (layout id) a dragged control's binding comes from.</summary>
    public static readonly DataFormat<string> Layout = DataFormat.CreateInProcessFormat<string>("SourceLayoutPayload");

    /// <summary>A Multi Action step being dragged to a new place (its position, from 0).</summary>
    public static readonly DataFormat<string> Step = DataFormat.CreateInProcessFormat<string>("MultiActionStepPayload");

    /// <summary>A kind of workflow node from the workflow editor's palette.</summary>
    public static readonly DataFormat<string> WorkflowNode = DataFormat.CreateInProcessFormat<string>("WorkflowNodePayload");
}
