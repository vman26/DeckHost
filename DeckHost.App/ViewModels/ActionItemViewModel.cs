using DeckHost.App.SystemPlugins;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace DeckHost.App.ViewModels;

internal static class EditorActionIds
{
    public const string MultiAction = "builtin.multi-action";
    public const string DisplayContent = "builtin.display-content";
    public const string BuiltInPluginId = SystemPluginSet.BuiltInPluginId;

    public static string Key(string pluginId, string actionId) => $"{pluginId}:{actionId}";
}

public class ActionItemViewModel : ViewModelBase
{
    private ActionItemViewModel(string pluginId, string pluginName, IDeckAction action)
    {
        PluginId = pluginId;
        PluginName = T(pluginName);
        _savedPluginName = pluginName;
        Action = action;
        Id = action.Id;
        Name = T(action.Name);
        Description = T(action.Description);
        SettingDefinitions = action.Settings;
        InputsLabel = CapabilityFormatter.Format(action.RequiredInputs, T("Any input"));
        OutputsLabel = CapabilityFormatter.Format(action.RequiredOutputs, T("No display needed"));
    }

    /// <summary>The names as the plugin gives them: profiles keep those, whatever language DeckHost is shown in.</summary>
    private readonly string _savedPluginName;

    public string PluginId { get; }

    public string PluginName { get; }

    public string Id { get; }

    public string Key => EditorActionIds.Key(PluginId, Id);

    public string Name { get; }

    public string? Description { get; }

    public IDeckAction Action { get; }

    public IReadOnlyList<ActionSettingDefinition> SettingDefinitions { get; }

    public bool HasSettings => SettingDefinitions.Count > 0;

    public string InputsLabel { get; }

    public string OutputsLabel { get; }

    public bool ShowInPalette => Action.ShowInPalette && Action is not SystemPlugins.DeckActionBase { WorksHere: false };

    /// <summary>The kind of binding this action makes (Multi Action, Multi Action Switch, Key Logic), or null for a plain action.</summary>
    public ProfileActionKind? ScaffoldKind => PluginId != EditorActionIds.BuiltInPluginId ? null : Id switch
    {
        EditorActionIds.MultiAction => ProfileActionKind.MultiAction,
        "builtin.multi-action-switch" => ProfileActionKind.MultiActionSwitch,
        "builtin.key-logic" => ProfileActionKind.KeyLogic,
        SystemPlugins.WorkflowAction.ActionId => ProfileActionKind.Workflow,
        _ => null,
    };

    public bool IsMultiActionScaffold => ScaffoldKind is not null;

    public bool IsDisplayContentAction => PluginId == EditorActionIds.BuiltInPluginId && Id == EditorActionIds.DisplayContent;

    public bool RequiresOutputCapableControl => IsDisplayContentAction;

    public bool RequiresInteractiveInput => IsMultiActionScaffold;

    public bool CanBeMultiActionStep => Action.CanBeMultiActionStep && !IsMultiActionScaffold && !IsDisplayContentAction;

    /// <summary>Whether the action can be a workflow node: every step action, and DeckHost's readouts (Counter, Clock, Timer…).</summary>
    public bool CanBeWorkflowStep => (Action is SystemPlugins.DeckActionBase own ? own.CanBeWorkflowStep : Action.CanBeMultiActionStep) &&
                                     !IsMultiActionScaffold && !IsDisplayContentAction;

    /// <summary>How the action reacts on a control, as workflow triggers (see <see cref="SystemPlugins.DeckActionBase.WorkflowEntries"/>); a plugin's action runs on a press.</summary>
    public IReadOnlyList<Core.Workflows.WorkflowEntry> WorkflowEntries(ActionSettings settings, InputCapabilities controlInputs) =>
        Action is SystemPlugins.DeckActionBase own ? own.WorkflowEntries(settings, controlInputs) : [new(WorkflowTriggers.Down)];

    /// <summary>Whether a key can have the colored tile behind the action; a plugin's action draws its own key.</summary>
    public bool HasTile => Action is SystemPlugins.DeckActionBase { HasTile: true };

    public string Summary => Description ?? $"{InputsLabel} / {OutputsLabel}";

    private bool _isCompatible = true;
    private string? _incompatibleReason;

    /// <summary>False while a control is selected that this action doesn't fit (it is shown dimmed, or hidden by the filter; see also <see cref="IsMadeForSelection"/>).</summary>
    public bool IsCompatible
    {
        get => _isCompatible;
        private set
        {
            if (SetProperty(ref _isCompatible, value))
            {
                OnPropertyChanged(nameof(ListOpacity));
                OnPropertyChanged(nameof(ListToolTip));
            }
        }
    }

    /// <summary>The action list dims an action that doesn't fit the selected control.</summary>
    public double ListOpacity => _isCompatible ? 1 : 0.4;

    /// <summary>The summary, and why the action doesn't fit the selected control when it doesn't (or what it can't do there).</summary>
    public string ListToolTip =>
        !_isCompatible && _incompatibleReason is not null ? $"{Summary}\n{_incompatibleReason}"
        : _placementAdvice is not null ? $"{Summary}\n⚠ {_placementAdvice}"
        : Summary;

    private string? _placementAdvice;

    /// <summary>What the action can't do on the selected control although it fits (a dial action on a key); null when nothing.</summary>
    public string? PlacementAdvice
    {
        get => _placementAdvice;
        private set
        {
            if (SetProperty(ref _placementAdvice, value))
            {
                OnPropertyChanged(nameof(HasPlacementAdvice));
            }
        }
    }

    /// <summary>The action list marks an action with ⚠ when it works only partly on the selected control.</summary>
    public bool HasPlacementAdvice => _placementAdvice is not null;

    /// <summary>What <see cref="Action"/> gives up on <paramref name="control"/>, when it says (<see cref="DeckHost.Core.Plugins.IPlacementAdvice"/>).</summary>
    public string? AdviceFor(PhysicalControl? control)
    {
        if (control is null || Action is not DeckHost.Core.Plugins.IPlacementAdvice advice)
        {
            return null;
        }

        try
        {
            return advice.AdviceFor(control);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the action list keeps the action when it shows only what fits the selected control: it
    /// fits, and its plugin made it for this kind of control (a dial action is hidden for a key).
    /// </summary>
    public bool IsMadeForSelection { get; private set; } = true;

    /// <summary>Works out whether the action fits <paramref name="control"/> (null: nothing selected, everything fits).</summary>
    public void UpdateFit(PhysicalControl? control)
    {
        _incompatibleReason = control is null || FitsControl(control) ? null : WhyNotOn(control);
        IsCompatible = _incompatibleReason is null;
        PlacementAdvice = IsCompatible ? AdviceFor(control) : null;
        IsMadeForSelection = IsCompatible &&
            (control is null || Action is not DeckHost.Core.Plugins.IPlacementAdvice advice || advice.IsMadeFor(control));
        OnPropertyChanged(nameof(ListToolTip));
    }

    private string WhyNotOn(PhysicalControl control)
    {
        if (RequiresOutputCapableControl && control.Outputs == OutputCapabilities.None && !control.HasLinkedDisplay)
        {
            return T("Needs a control with a display.");
        }

        var missingInputs = Action.RequiredInputs & ~control.Inputs;
        if (RequiresInteractiveInput && control.Inputs == InputCapabilities.None)
        {
            return T("Needs a control that can be pressed or turned.");
        }

        if (missingInputs != InputCapabilities.None)
        {
            return T($"This control can't send: {CapabilityFormatter.Format(missingInputs, string.Empty)}.");
        }

        return T("Needs a control with a display of its own.");
    }

    private ListIcon? _icon;

    /// <summary>The icon in the action list and on the drag ghost (made when first shown).</summary>
    public ListIcon Icon => _icon ??= ListIcon.From(
        SafeListIcon(Action),
        Action is DeckActionBase deckHostAction ? deckHostAction.ListIconColor : ListIcon.Neutral,
        Contracts.Icons.Apps);

    private static string? SafeListIcon(IDeckAction action)
    {
        try
        {
            return action.ListIcon;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    public ActionSettings DefaultSettings => new(SettingDefinitions
        .Where(static definition => !string.IsNullOrEmpty(definition.DefaultValue))
        .Select(static definition => new KeyValuePair<string, string>(definition.Key, definition.DefaultValue)));

    /// <summary>The settings of the action when it is put on a control by itself.</summary>
    public ActionSettings NewControlSettings => Action is SystemPlugins.DeckActionBase own ? own.NewControlSettings(DefaultSettings) : DefaultSettings;

    /// <summary>Whether these settings make it work alone on a control (App Volume that fills itself).</summary>
    public bool WorksAloneWith(ActionSettings settings) => Action is SystemPlugins.DeckActionBase own && own.WorksAloneWith(settings);

    /// <summary>What it does on a press and when held, for an action that does two things (<see cref="SystemPlugins.DeckActionBase.TwoThings"/>).</summary>
    public (string OnPress, string OnHold)? TwoThings => (Action as SystemPlugins.DeckActionBase)?.TwoThings;

    /// <summary>What a step with these settings is called.</summary>
    public string StepNameWith(ActionSettings settings) => Action is SystemPlugins.DeckActionBase own ? own.StepNameWith(settings) : Name;

    /// <summary>What these settings make of it ("Copy" for a Hotkey), else its name.</summary>
    public string NameWith(ActionSettings settings) => Action is SystemPlugins.DeckActionBase own ? own.NameWith(settings) : Name;

    /// <summary>
    /// The settings of a new step with this action: an action with its own settings page gets a step name, so the same
    /// action twice in a Multi Action has settings of its own each time (<see cref="Core.Plugins.StepInstance"/>).
    /// </summary>
    public ActionSettings NewStepSettings() =>
        Action.HasSettingsPage ? DefaultSettings.With(Core.Plugins.StepInstance.Key, Core.Plugins.StepInstance.NewName()) : DefaultSettings;

    public ActionReference ToActionReference(ActionSettings? settings = null) => new(
        PluginId,
        _savedPluginName,
        Id,
        Action.Name,
        Action.RequiredInputs,
        Action.RequiredOutputs,
        settings is null || settings.Count == 0 ? null : settings);

    /// <summary>Whether the action fits on the control (its inputs and outputs are available there).</summary>
    public bool FitsControl(PhysicalControl control)
    {
        if (RequiresOutputCapableControl && control.Outputs == OutputCapabilities.None && !control.HasLinkedDisplay)
        {
            return false;
        }

        if (RequiresInteractiveInput && control.Inputs == InputCapabilities.None)
        {
            return false;
        }

        // A control without a display of its own (a knob) shows its action on the display it's linked
        // to (the touch zone above it), so actions that show text or a reading (Counter, Key ID, Clock,
        // System Info) fit there too. Stream Deck key actions (a key image) still need a display of their own.
        var outputs = control.HasLinkedDisplay ? control.Outputs | LinkedDisplayOutputs : control.Outputs;
        return (control.Inputs & Action.RequiredInputs) == Action.RequiredInputs &&
               (outputs & Action.RequiredOutputs) == Action.RequiredOutputs;
    }

    /// <summary>What a linked display offers the control that borrows it: text and readouts, drawn by the host.</summary>
    private const OutputCapabilities LinkedDisplayOutputs = OutputCapabilities.Text;

    public static ActionItemViewModel Create(string pluginId, string pluginName, IDeckAction action) => new(pluginId, pluginName, action);
}

internal static class CapabilityFormatter
{
    public static string Format(InputCapabilities capabilities, string emptyText) =>
        capabilities == InputCapabilities.None
            ? emptyText
            : string.Join(", ", Enum.GetValues<InputCapabilities>()
                .Where(flag => flag is not InputCapabilities.None and not InputCapabilities.All && capabilities.HasFlag(flag))
                .Select(static flag => T(flag.ToString())));

    public static string Format(OutputCapabilities capabilities, string emptyText) =>
        capabilities == OutputCapabilities.None
            ? emptyText
            : string.Join(", ", Enum.GetValues<OutputCapabilities>()
                .Where(flag => flag is not OutputCapabilities.None and not OutputCapabilities.All && capabilities.HasFlag(flag))
                .Select(static flag => T(flag.ToString())));
}

/// <summary>A Multi Action step as shown in the inspector.</summary>
public sealed class StepItemViewModel(ActionItemViewModel action, ActionSettings settings)
{
    public ActionItemViewModel Action { get; } = action;

    public ActionSettings Settings { get; } = settings;

    public string Name => Action.Name;

    public string PluginName => Action.PluginName;
}

internal sealed class EmptyStepCollection : ObservableCollection<StepItemViewModel>
{
    public static EmptyStepCollection Instance { get; } = new();
}
