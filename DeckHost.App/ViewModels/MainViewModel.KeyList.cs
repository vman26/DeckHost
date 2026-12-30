using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;
using DeckHost.Core.Workflows;

namespace DeckHost.App.ViewModels;

/// <summary>Where an action can go on a control that may already do something.</summary>
public enum KeyPlace
{
    /// <summary>In place of what a press does.</summary>
    Press,

    /// <summary>After what a press does.</summary>
    Then,

    PressTwice,

    Hold,

    /// <summary>A dragged key trades places with the control, as when it is dropped on the control itself.</summary>
    Switch,
}

/// <summary>A control that is being dragged, with the layout it is on: holding the drag can show another one.</summary>
public sealed record DraggedKey(ProfileItemViewModel Layout, string ControlId, ControlBindingViewModel Binding);

/// <summary>A place to drop an action on in Setup, while one is dragged.</summary>
public sealed class DropPlaceViewModel(KeyPlace place, string title, ActionItemViewModel? now, string text, string hint) : ViewModelBase
{
    private bool _isOver;

    public KeyPlace Place { get; } = place;

    public string Title { get; } = title;

    /// <summary>The action that is there now; null for an empty place.</summary>
    public ActionItemViewModel? Now { get; } = now;

    public bool HasNow => Now is not null;

    public string Text { get; } = text;

    public string Hint { get; } = hint;

    /// <summary>The dragged action is over it.</summary>
    public bool IsOver
    {
        get => _isOver;
        set => SetProperty(ref _isOver, value);
    }
}

/// <summary>Putting an action at a place on a control: for a press, as the next step, for pressing twice or for holding.</summary>
public partial class MainViewModel
{
    private KeyRow? _pickRow;
    private ActionItemViewModel? _draggedAction;
    private DraggedKey? _draggedKey;
    private bool _isDragging;
    private IReadOnlyList<DropPlaceViewModel> _dropPlaces = [];

    /// <summary>"Add an action" was pressed in Setup: the next action from the list goes to this row.</summary>
    public KeyRow? PickRow
    {
        get => _pickRow;
        private set
        {
            if (SetProperty(ref _pickRow, value))
            {
                OnPropertyChanged(nameof(IsPicking));
                OnPropertyChanged(nameof(PickText));
                ReadyMade.Refresh();
            }
        }
    }

    public bool IsPicking => _pickRow is not null;

    /// <summary>Above the actions while one is picked for a row: which row.</summary>
    public string PickText => _pickRow is { } row && Editor is { } editor ? T($"Pick an action for {editor.TitleOf(row)} on {editor.DisplayName}") : string.Empty;

    /// <summary>Asks the window to show the actions, to pick one for <see cref="PickRow"/>.</summary>
    public event EventHandler? PickRequested;

    /// <summary>The list was left without picking.</summary>
    public void StopPicking() => PickRow = null;

    private void OnEditorActionRequested(object? sender, KeyRow row)
    {
        PickRow = row;
        PickRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Puts the picked action in <see cref="PickRow"/>.</summary>
    /// <returns>False when nothing was being picked.</returns>
    public bool Pick(IDeckAction action)
    {
        if (_pickRow is not { } row || Editor is not { IsList: true } editor)
        {
            PickRow = null;
            return false;
        }

        if (!editor.InsertStep(action, row))
        {
            // Still picking: another action may fit.
            Warn(T($"{action.Name} can't be combined with other actions."));
            return true;
        }

        PickRow = null;
        return true;
    }

    // ---------------------------------------------------------------- while an action is dragged

    /// <summary>The action from the list that is being dragged: Setup shows where it can be dropped.</summary>
    public ActionItemViewModel? DraggedAction
    {
        get => _draggedAction;
        set
        {
            if (SetProperty(ref _draggedAction, value))
            {
                UpdateDropPlaces();
            }
        }
    }

    /// <summary>The one control of the deck that is being dragged: held over another one, Setup shows what can become of it there.</summary>
    public DraggedKey? DraggedKey
    {
        get => _draggedKey;
        set
        {
            if (SetProperty(ref _draggedKey, value))
            {
                UpdateDropPlaces();
            }
        }
    }

    /// <summary>An action or a control is being dragged: what is drawn over the device lets it through.</summary>
    public bool IsDragging
    {
        get => _isDragging;
        set => SetProperty(ref _isDragging, value);
    }

    public IReadOnlyList<DropPlaceViewModel> DropPlaces
    {
        get => _dropPlaces;
        private set
        {
            if (SetProperty(ref _dropPlaces, value))
            {
                OnPropertyChanged(nameof(HasDropPlaces));
                OnPropertyChanged(nameof(DropPlacesText));
                OnPropertyChanged(nameof(DropPlacesHint));
            }
        }
    }

    public bool HasDropPlaces => _dropPlaces.Count > 0;

    public string DropPlacesText => (_draggedAction?.Name ?? _draggedKey?.Binding.Called) is { } name ? T($"Drop {name} on one of these") : string.Empty;

    /// <summary>What else dropping can do, below the places.</summary>
    public string DropPlacesHint => _draggedKey is not { } key ? T("Or drop it on the deck: on this control to replace what it does, on another one to put it there.")
        : _dropPlaces.Count > 1 ? T($"{key.Binding.Called} leaves its own key. Hold Ctrl to keep it there too.")
        : T("These two can't be combined on one control. Hold Ctrl to keep it on its own key too.");

    private void UpdateDropPlaces() =>
        DropPlaces = _draggedKey is { } key ? PlacesFor(key) : _draggedAction is { } action && Editor is { } editor && SelectedControl is { } control && action.FitsControl(control.Control)
            ? PlacesFor(action, editor, control)
            : [];

    private static List<DropPlaceViewModel> PlacesFor(ActionItemViewModel action, ControlCustomizationViewModel editor, ControlItemViewModel control)
    {
        var places = new List<DropPlaceViewModel>();
        DropPlaceViewModel Place(KeyPlace place, KeyRow row)
        {
            var steps = editor.RowOf(row).Steps;
            var now = steps.Count > 0 ? steps[0].Action : null;
            return new DropPlaceViewModel(place, editor.TitleOf(row), now,
                now is null ? T("Empty") : steps.Count == 1 ? steps[0].Name : Plural(steps.Count, $"{steps.Count} step", $"{steps.Count} steps"),
                now is null ? T($"{action.Name} goes here") : T($"{action.Name} replaces it"));
        }

        if (editor.IsList && editor.CanInsertStep(action.Action))
        {
            places.Add(Place(KeyPlace.Press, KeyRow.Press));
            if (editor.RowOf(KeyRow.Press).Steps is { Count: > 0 } steps)
            {
                places.Add(new DropPlaceViewModel(KeyPlace.Then, T("Then"), null, T("Add as the next step"), T($"Runs after {steps[^1].Name}")));
            }
        }
        else
        {
            var now = control.AssignedBinding is { IsDisplayContentOnly: false } binding ? binding.PrimaryAction : null;
            places.Add(new DropPlaceViewModel(KeyPlace.Press, editor.TitleOf(KeyRow.Press), now, now?.Name ?? T("Empty"),
                now is null ? T($"{action.Name} goes here") : T($"{action.Name} replaces it")));
            if (editor.IsWorkflow && action.CanBeWorkflowStep)
            {
                places.Add(new DropPlaceViewModel(KeyPlace.Then, T("Then"), null, T("Add to the workflow"), T("Runs as its last step")));
            }

            if (now is not null || !action.CanBeWorkflowStep)
            {
                return places;
            }
        }

        if (editor.IsList ? editor.ShowsRow(KeyRow.PressTwice) : control.Control.Inputs.HasFlag(InputCapabilities.Press))
        {
            places.Add(Place(KeyPlace.PressTwice, KeyRow.PressTwice));
        }

        if (editor.IsList ? editor.ShowsRow(KeyRow.Hold) : control.Control.Inputs.HasFlag(InputCapabilities.LongPress))
        {
            places.Add(Place(KeyPlace.Hold, KeyRow.Hold));
        }

        return places;
    }

    /// <summary>Where a dragged key can go on the selected control, when that is another one that does something.</summary>
    private IReadOnlyList<DropPlaceViewModel> PlacesFor(DraggedKey key)
    {
        if (Editor is not { } editor || SelectedControl is not { AssignedBinding: { } target } control ||
            (key.Layout == SelectedProfile && SameId(key.ControlId, control.Id)))
        {
            return [];
        }

        var name = key.Binding.Called;
        var places = new List<DropPlaceViewModel>
        {
            new(KeyPlace.Switch, T("Switch places"), target.IsDisplayContentOnly ? null : target.PrimaryAction, T($"With {target.Called}"), T("The same as letting go on the control")),
        };
        if (!CanBeStep(key, editor))
        {
            return places;
        }

        foreach (var (place, row) in new[] { (KeyPlace.Press, KeyRow.Press), (KeyPlace.PressTwice, KeyRow.PressTwice), (KeyPlace.Hold, KeyRow.Hold) })
        {
            if (editor.ShowsRow(row))
            {
                var last = editor.RowOf(row).Steps.LastOrDefault();
                places.Add(new DropPlaceViewModel(place, editor.TitleOf(row), last?.Action,
                    last is null ? T("Empty") : T($"After {last.Action.NameWith(last.ToSettings())}"),
                    last is null ? T($"{name} goes here") : T("Add as the next step")));
            }
        }

        return places;
    }

    /// <summary>Whether a dragged key is one action that can be a step on the control in Setup.</summary>
    private static bool CanBeStep(DraggedKey key, ControlCustomizationViewModel editor) =>
        key.Binding is { Model.ActionKind: ProfileActionKind.Single, IsDisplayContentOnly: false, WorksAlone: false } binding && editor.CanInsertStep(binding.PrimaryAction.Action);

    /// <summary>
    /// Puts a dragged key at a place on the selected control: as a step with its settings, after which its own key is
    /// empty (with <paramref name="copy"/> it stays there too), or in trade for what the control does.
    /// </summary>
    public void PlaceOnKey(KeyPlace place, DraggedKey key, bool copy)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (SelectedControl is not { } control || SelectedProfile is not { } layout || SelectedDevice is not { } device || Editor is not { } editor)
        {
            return;
        }

        if (place == KeyPlace.Switch)
        {
            if (key.Layout == layout)
            {
                MoveBinding(key.ControlId, control.Id, copy);
            }
            else
            {
                MoveFromLayout(key.Layout, key.ControlId, control.Id, copy);
            }

            return;
        }

        if (!CanBeStep(key, editor))
        {
            return;
        }

        var action = key.Binding.PrimaryAction;
        var settings = key.Binding.Settings;
        var own = settings;
        if (action.Action.HasSettingsPage)
        {
            // The plugin keeps its settings itself: the step gets a name of its own there, with a copy of them. The ones
            // of the key stay, so they are still there after an undo.
            own = settings.With(StepInstance.Key, StepInstance.NewName());
            _pluginState?.TransferControlSettings(
                new ControlSlot(device.Id, key.Layout.Id, StepInstance.Slot(key.ControlId, settings)),
                new ControlSlot(device.Id, layout.Id, StepInstance.Slot(control.Id, own)),
                copy: true);
        }

        var row = place switch
        {
            KeyPlace.PressTwice => KeyRow.PressTwice,
            KeyPlace.Hold => KeyRow.Hold,
            _ => KeyRow.Press,
        };
        var title = editor.TitleOf(row);
        var name = key.Binding.Called;
        Grouped(T($"putting {name} on {control.DisplayName}"), () => Batched(() =>
        {
            if (editor.InsertStep(action.Action, row, settings: own) && !copy)
            {
                SetOn(key.Layout, key.ControlId, null);
                SyncProfilesToHost();
            }
        }));
        OfferUndo(T($"{name} is on {title} now"));
    }

    /// <summary>Puts an action at a place on the selected control. What was there is replaced, with an undo.</summary>
    public void PlaceOnKey(KeyPlace place, IDeckAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (SelectedControl is not { } control || SelectedProfile is null || Editor is not { } editor || !TryGetActionItem(action, out var item))
        {
            return;
        }

        var row = place switch
        {
            KeyPlace.PressTwice => KeyRow.PressTwice,
            KeyPlace.Hold => KeyRow.Hold,
            _ => KeyRow.Press,
        };
        if (editor.IsList && editor.CanInsertStep(action))
        {
            var replaces = place != KeyPlace.Then && editor.RowOf(row).Steps.Count > 0;
            if (editor.InsertStep(action, row, replace: place != KeyPlace.Then) && replaces)
            {
                OfferUndo(T($"{item.Name} is on {editor.TitleOf(row)} now"));
            }

            return;
        }

        if (place is KeyPlace.PressTwice or KeyPlace.Hold && item.CanBeWorkflowStep &&
            _actionsByKey.TryGetValue(EditorActionIds.Key(EditorActionIds.BuiltInPluginId, SystemPlugins.WorkflowAction.ActionId), out var workflow))
        {
            // The first thing on an empty control: nothing for a press yet.
            KeyListStep[] steps = [new(item.ToActionReference(item.DefaultSettings))];
            var list = place == KeyPlace.Hold ? new KeyList { Hold = steps } : new KeyList { PressTwice = steps };
            ApplyBinding(control.Id, new ControlBinding(control.Id, ProfileActionKind.Workflow, workflow.ToActionReference(),
                SelectedProfile.GetBinding(control.Id)?.Model.Appearance ?? new ControlAppearance(), []) { Workflow = list.ToWorkflow(control.Control.Inputs) });
            return;
        }

        if (place == KeyPlace.Then && editor.IsWorkflow)
        {
            PlaceAction(control.Control, action);
            return;
        }

        PlaceAction(control.Control, action, replace: true);
    }
}
