using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.App.ViewModels;

/// <summary>A workflow on a control, for the Automations page.</summary>
internal sealed record PlacedWorkflow(ProfileItemViewModel Layout, DeviceDefinition Device, PhysicalControl Control, ControlBinding Binding)
{
    public Workflow Workflow => Binding.Workflow ?? WorkflowConverter.Starter();
}

// What the Automations page lists and does: every workflow of every device, wherever it is.
public sealed partial class MainViewModel
{
    internal Core.Interfaces.IDeviceHostService Host => _deviceHostService;

    /// <summary>Anything on any layout changed (after the host got it).</summary>
    internal event Action? LayoutsChanged;

    /// <summary>The workflows on the controls of all listed devices, the edited one first. A key's plain list of steps isn't one.</summary>
    internal IReadOnlyList<PlacedWorkflow> PlacedWorkflows() =>
    [
        .. from layout in EveryLayout
           let device = DeviceOf(layout)
           where device is not null
           from binding in layout.ToModel().Bindings
           where binding is { ActionKind: ProfileActionKind.Workflow, Workflow.IsKeyList: not true }
           let control = device.FindControl(binding.ControlId)
           where control is not null
           select new PlacedWorkflow(layout, device, control, binding),
    ];

    /// <summary>Per plugin id, how many controls (of every device, page and folder) use one of its actions.</summary>
    internal IReadOnlyDictionary<string, int> PluginUses() =>
        EveryLayout
            .SelectMany(static layout => layout.ToModel().Bindings)
            .SelectMany(static binding => binding.StepActions.Append(binding.Action).Select(static action => action.PluginId).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static uses => uses.Key, static uses => uses.Count(), StringComparer.OrdinalIgnoreCase);

    /// <summary>An action a workflow uses, when its plugin is there.</summary>
    internal ActionItemViewModel? FindAction(ActionReference? action) =>
        action is not null && _actionsByKey.TryGetValue(EditorActionIds.Key(action.PluginId, action.ActionId), out var item) ? item : null;

    internal void OpenWorkflow(PlacedWorkflow placed)
    {
        if (CreateWorkflowEditor(placed.Layout, placed.Control.Id) is { } editor)
        {
            WorkflowEditorRequested?.Invoke(editor);
        }
    }

    /// <summary>Opens a shared workflow; its editor offers the inputs of a key.</summary>
    internal void OpenSharedWorkflow(string id)
    {
        if (SelectedDevice is { } device &&
            (device.Controls.FirstOrDefault(static control => control.Inputs.HasFlag(InputCapabilities.Press)) ?? device.Controls.FirstOrDefault()) is { } from &&
            CreateSharedWorkflowEditor(id, device.Id, from) is { } editor)
        {
            WorkflowEditorRequested?.Invoke(editor);
        }
    }

    /// <summary>Turns a workflow on or off: nothing starts it while it is off.</summary>
    internal void TurnWorkflow(PlacedWorkflow placed, bool on) =>
        // A step of its own, also right after another edit of the same workflow.
        Grouped(on ? T("turning the workflow on") : T("turning the workflow off"), () => ApplyWorkflow(placed.Layout.Id, placed.Control.Id, placed.Workflow with { IsOff = !on }));

    /// <summary>Takes a workflow off its control. Undo brings it back while its device is the one being edited.</summary>
    internal void RemoveWorkflow(PlacedWorkflow placed)
    {
        ChangeOn(placed.Layout, placed.Control.Id, null);
        if (SelectedDevice is { } device && SameId(device.Id, placed.Device.Id))
        {
            OfferUndo(T($"The workflow on {Numbered(placed.Control.DisplayName)} is removed"));
        }
    }

    /// <summary>Shows the control in the editor, on its own device.</summary>
    internal void ShowPlace(PlacedWorkflow placed)
    {
        if (SelectedDevice is not { } device || !SameId(device.Id, placed.Device.Id))
        {
            SwitchDevice(placed.Device);
        }

        SelectedProfile = AllLayouts.FirstOrDefault(layout => layout.Id == placed.Layout.Id) ?? SelectedProfile;
        SelectControl(placed.Control);
    }

    /// <summary>Makes a workflow on the selected control when it is empty, else on the first empty key shown, and opens it.</summary>
    /// <returns>Why there is no place for it; null when it is made.</returns>
    internal string? NewWorkflow()
    {
        if (SelectedProfile is not { } layout ||
            !_actionsByKey.TryGetValue(EditorActionIds.Key(EditorActionIds.BuiltInPluginId, SystemPlugins.WorkflowAction.ActionId), out var action))
        {
            return T("There is no profile to put it in.");
        }

        bool IsFree(ControlItemViewModel item) => action.FitsControl(item.Control) && layout.GetModel(item.Id) is null;
        var place = SelectedControl is { } selected && IsFree(selected)
            ? selected
            : ControlItems.FirstOrDefault(item => item.Control.Inputs.HasFlag(InputCapabilities.Press) && IsFree(item));
        if (place is null)
        {
            return T($"Every key of {layout.PageTitle} is in use. Add a page first, or clear a key.");
        }

        ApplyBinding(place.Id, new ControlBinding(place.Id, ProfileActionKind.Workflow, action.ToActionReference(), new ControlAppearance(), []) { Workflow = WorkflowConverter.Starter() });
        StatusMessage = T($"Made a workflow on {Numbered(place.DisplayName)}.");
        OpenWorkflowEditor(place.Id);
        return null;
    }

    /// <summary>Makes an empty shared workflow, which other workflows call, and opens it.</summary>
    internal string? NewSharedWorkflow()
    {
        var (id, problem) = SaveSharedWorkflow(WorkflowEditorViewModel.EmptyShared(WorkflowEditorViewModel.NextSharedName(_sharedWorkflows)));
        if (id is null)
        {
            return problem;
        }

        OpenSharedWorkflow(id);
        return null;
    }
}
