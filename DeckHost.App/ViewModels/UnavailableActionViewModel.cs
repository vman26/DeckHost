using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Profiles;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.App.ViewModels;

/// <summary>Why a control's action can't run here.</summary>
public enum UnavailableReason
{
    /// <summary>No plugin with the action's plugin id is installed.</summary>
    NotInstalled,

    /// <summary>The plugin is installed but turned off.</summary>
    TurnedOff,

    /// <summary>The plugin is installed and on, but has no such action (another version).</summary>
    ActionMissing,
}

/// <summary>The pure parts: which action is unavailable, its plugin's name and why.</summary>
public static class UnavailableAction
{
    /// <summary>
    /// The action that keeps a binding from being complete: its own, else the first step's that isn't there
    /// (its own when all are there). A workflow marks its missing nodes in its own editor.
    /// </summary>
    public static ActionReference Find(ControlBinding binding, Func<ActionReference, bool> isLoaded) =>
        !isLoaded(binding.Action) || binding.ActionKind == ProfileActionKind.Workflow
            ? binding.Action
            : binding.Steps.OrderBy(static step => step.Order).Select(static step => step.Action).FirstOrDefault(action => !isLoaded(action)) ?? binding.Action;

    /// <summary>The binding without its steps that run <paramref name="action"/>; the other steps keep their order.</summary>
    public static ControlBinding WithoutSteps(ControlBinding binding, ActionReference action) => binding with
    {
        Steps = [.. binding.Steps
            .Where(step => EditorActionIds.Key(step.Action.PluginId, step.Action.ActionId) != EditorActionIds.Key(action.PluginId, action.ActionId))
            .OrderBy(static step => step.Order)
            .Select(static (step, index) => step with { Order = index })],
    };

    /// <summary>The plugin's name as the binding remembers it, else its id.</summary>
    public static string PluginName(ActionReference action) =>
        string.IsNullOrWhiteSpace(action.PluginName) ? action.PluginId : T(action.PluginName);

    /// <summary>The action's name as the binding remembers it, else its id.</summary>
    public static string ActionName(ActionReference action) =>
        string.IsNullOrWhiteSpace(action.ActionName) ? action.ActionId : T(action.ActionName);

    /// <summary>What the canvas says on the control: "Needs the Discord plugin".</summary>
    public static string Describe(ActionReference action) => T($"Needs the {PluginName(action)} plugin");

    /// <summary>Whether the action's plugin is missing, turned off, or there without this action.</summary>
    public static UnavailableReason ReasonFor(ActionReference action, IEnumerable<PluginEntry> installed)
    {
        var entry = installed.FirstOrDefault(candidate => string.Equals(candidate.Id, action.PluginId, StringComparison.OrdinalIgnoreCase));
        return entry switch
        {
            null => UnavailableReason.NotInstalled,
            { IsEnabled: false } => UnavailableReason.TurnedOff,
            _ => UnavailableReason.ActionMissing,
        };
    }

    /// <summary>The missing plugin as the store lookup takes it.</summary>
    public static MissingPlugin AsMissingPlugin(ActionReference action) =>
        new(action.PluginId, PluginName(action), [action.ActionId]);
}

/// <summary>
/// The card above the editor for a control whose action's plugin isn't there: install it from the store (every key
/// with its actions works again by itself), turn it on, or remove the action. Dropping another action replaces it.
/// </summary>
public sealed partial class UnavailableActionViewModel : ViewModelBase
{
    private readonly PluginCatalog? _catalog;
    private string _status = string.Empty;

    /// <param name="binding">The control's unresolved binding.</param>
    /// <param name="catalog">The installed plugins; null in tests (nothing can be installed or turned on).</param>
    /// <param name="store">The store lookup; one for <paramref name="catalog"/> when null.</param>
    /// <param name="action">The action that isn't there; the binding's own when null, else one of its steps.</param>
    public UnavailableActionViewModel(ControlBinding binding, PluginCatalog? catalog, MissingPluginsViewModel? store = null, ActionReference? action = null)
    {
        Binding = binding;
        Action = action ?? binding.Action;
        IsStep = !Equals(Action, binding.Action);
        _catalog = catalog;
        Reason = UnavailableAction.ReasonFor(Action, catalog?.Entries ?? []);
        Store = store ?? new MissingPluginsViewModel(catalog);
    }

    /// <summary>Raised for Remove: the main view model clears the control, or takes the step out (<see cref="IsStep"/>).</summary>
    public event EventHandler? RemoveRequested;

    public ControlBinding Binding { get; }

    /// <summary>The action that isn't there: the control's, or a step's.</summary>
    public ActionReference Action { get; }

    /// <summary>Only a step is missing: the Multi Action's other steps still run.</summary>
    public bool IsStep { get; }

    public string RemoveLabel => IsStep ? "Remove step" : "Remove";

    public string RemoveToolTip => IsStep ? "Take this step out and keep the others" : "Remove this action from the control";

    public string ControlId => Binding.ControlId;

    public string PluginId => Action.PluginId;

    public string PluginName => UnavailableAction.PluginName(Action);

    public string ActionName => UnavailableAction.ActionName(Action);

    public UnavailableReason Reason { get; }

    public bool IsNotInstalled => Reason == UnavailableReason.NotInstalled;

    public bool IsTurnedOff => Reason == UnavailableReason.TurnedOff;

    public string Title => Reason switch
    {
        UnavailableReason.NotInstalled => IsStep ? T($"The step “{ActionName}” needs the {PluginName} plugin") : T($"“{ActionName}” needs the {PluginName} plugin"),
        UnavailableReason.TurnedOff => T($"{PluginName} is turned off"),
        _ => T($"{PluginName} has no “{ActionName}” action"),
    };

    public string Message => Reason switch
    {
        UnavailableReason.NotInstalled when IsStep => T($"The plugin isn't installed, so “{ActionName}” is skipped; the other steps still run. Install the plugin and the step works by itself. Or remove the step to edit the others now."),
        UnavailableReason.TurnedOff when IsStep => T($"The step “{ActionName}” is skipped; the other steps still run. Turn the plugin on, or remove the step to edit the others now."),
        _ when IsStep => T("The installed version doesn't have this action (it may come from another version), so the step is skipped. Remove the step to edit the others."),
        UnavailableReason.NotInstalled => T("The plugin isn't installed, so this control does nothing yet. Install it and every control with its actions works again by itself. Or drop another action on the control to replace this one, or remove it."),
        UnavailableReason.TurnedOff => T("Turn the plugin on and its actions work again. Or drop another action on the control to replace this one, or remove it."),
        _ => T("The installed version doesn't have this action (it may come from another version). Drop another action on the control to replace it, or remove it."),
    };

    /// <summary>The store lookup and Install for the plugin (only when it isn't installed).</summary>
    public MissingPluginsViewModel Store { get; }

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => Status.Length > 0;

    /// <summary>Looks the plugin up in the store (when it isn't installed).</summary>
    public Task LookUpAsync() => IsNotInstalled ? Store.ShowAsync([UnavailableAction.AsMissingPlugin(Action)]) : Task.CompletedTask;

    [RelayCommand]
    private void Remove() => RemoveRequested?.Invoke(this, EventArgs.Empty);

    private bool CanTurnOn() => IsTurnedOff && _catalog is not null;

    [RelayCommand(CanExecute = nameof(CanTurnOn))]
    private async Task TurnOnAsync()
    {
        if (_catalog is not { } catalog)
        {
            return;
        }

        Status = T($"Turning {PluginName} on…");
        try
        {
            await Task.Run(() => catalog.SetEnabled(PluginId, enabled: true));
            Status = T($"{PluginName} is on.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            Status = T($"Couldn't turn it on: {ex.Message}");
        }
    }
}
