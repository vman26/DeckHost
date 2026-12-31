using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.App.ViewModels;

/// <summary>
/// "What it does" as one list: what a press, pressing twice and holding run, each with its steps.
/// One action, a Multi Action, a Multi Action Switch and Key Logic are all shown as this list;
/// <see cref="KeyList"/> says what it is saved as.
/// </summary>
public partial class ControlCustomizationViewModel
{
    private readonly Dictionary<ProfileActionKind, ActionItemViewModel> _scaffolds = [];
    private IReadOnlyList<ActionItemViewModel> _listActions = [];
    private PhysicalControl? _control;
    private SettingsEditorViewModel? _turnTitles;
    private ProfileActionKind? _kindBefore;
    private bool _takesTurns;
    private bool _wasOneAction;
    private bool _updatingSteps;

    /// <summary>The control's action or steps are shown as the list. Not for a workflow, a folder and other actions that work alone.</summary>
    public bool IsList { get; private set; }

    /// <summary>An action that can't be combined with others (Folder, Back, App Volume that fills itself).</summary>
    public bool WorksAlone => (HasAction && !IsList && !IsWorkflow) || IsAlone;

    /// <summary>The list has one action whose settings leave no room for others; choosing other settings makes room again.</summary>
    private bool IsAlone => IsOneAction && Steps.Count == 1 && Steps[0].WorksAlone;

    private bool _wasAlone;

    /// <summary>A workflow, or an action that works alone.</summary>
    public bool IsNoList => HasAction && !IsList;

    /// <summary>All steps, row after row.</summary>
    public ObservableCollection<MultiActionStepEditorViewModel> Steps { get; } = [];

    /// <summary>The rows of the list; the ones that don't go for this control aren't shown.</summary>
    public IReadOnlyList<KeyRowViewModel> Rows { get; private set; } = [];

    /// <summary>The control has one plain action: its settings are shown at once.</summary>
    public bool IsOneAction => IsList && Kind == ProfileActionKind.Single;

    /// <summary>What a press on the "add" button of a row asks for: the actions, to pick one for that row.</summary>
    public event EventHandler<KeyRow>? ActionRequested;

    internal void AskForAction(KeyRow row) => ActionRequested?.Invoke(this, row);

    private bool HasTurns => (ControlInputs & (InputCapabilities.Rotate | InputCapabilities.Swipe)) != 0;

    private bool IsPressed => ControlInputs.HasFlag(InputCapabilities.Press);

    private void LoadList(ControlBindingViewModel? binding, PhysicalControl control, IEnumerable<ActionItemViewModel> availableActions)
    {
        _control = control;
        _kindBefore = binding?.Model.ActionKind;
        Rows = [.. Enum.GetValues<KeyRow>().Select(row => new KeyRowViewModel(this, row))];
        if (binding is null || binding.IsDisplayContentOnly || control.Inputs == InputCapabilities.None || KeyList.Of(binding.Model) is not { } list ||
            (_kindBefore == ProfileActionKind.Single && !binding.PrimaryAction.CanBeWorkflowStep))
        {
            return;
        }

        var actions = availableActions.ToList();
        foreach (var action in actions)
        {
            if (action.ScaffoldKind is { } kind)
            {
                _scaffolds[kind] = action;
            }
        }

        _listActions = [.. actions.Where(static action => action.CanBeWorkflowStep)];
        var loaded = new List<MultiActionStepEditorViewModel>();
        foreach (var (row, steps) in new[] { (KeyRow.Press, list.Press), (KeyRow.SecondPress, list.SecondPress), (KeyRow.PressTwice, list.PressTwice), (KeyRow.Hold, list.Hold) })
        {
            foreach (var step in steps)
            {
                var action = _kindBefore == ProfileActionKind.Single
                    ? binding.PrimaryAction
                    : actions.FirstOrDefault(item => item.Key == EditorActionIds.Key(step.Action.PluginId, step.Action.ActionId));
                if (action is null)
                {
                    // A workflow whose plugin is gone: its own editor marks what is missing.
                    return;
                }

                loaded.Add(CreateStep(action, step.Action.EffectiveSettings, row, step.DelayMs, step.AsLongPress));
            }
        }

        _takesTurns = list.TakesTurns;
        if (_scaffolds.TryGetValue(ProfileActionKind.MultiActionSwitch, out var turns))
        {
            _turnTitles = new SettingsEditorViewModel(turns.SettingDefinitions, _kindBefore == ProfileActionKind.MultiActionSwitch ? binding.Settings : DeckHost.Contracts.Models.ActionSettings.Empty, ControlInputs);
            _turnTitles.Changed += (_, _) => RaiseChanged();
        }

        IsList = true;
        loaded.ForEach(Steps.Add);
        if (_kindBefore == ProfileActionKind.Single)
        {
            AddSecondThing(Steps[0]);
        }

        PairSteps();
        LinkPrograms(saved: true);
        foreach (var step in Steps)
        {
            step.Settings?.ApplyLimits();
        }

        _wasOneAction = IsOneAction;
        _wasAlone = IsAlone;
        if (Steps.Count == 1 || IsOneAction)
        {
            Steps[0].IsExpanded = true;
        }

        ShowSteps();
    }

    private KeyList BuildList()
    {
        IReadOnlyList<KeyListStep> In(KeyRow row) =>
            [.. Steps.Where(step => step.Row == row).Select(static step => new KeyListStep(step.Action.ToActionReference(step.ToSettings()), step.DelayMilliseconds, step.AsLongPress))];
        return new KeyList { Press = In(KeyRow.Press), SecondPress = In(KeyRow.SecondPress), PressTwice = In(KeyRow.PressTwice), Hold = In(KeyRow.Hold), TakesTurns = _takesTurns };
    }

    private ProfileActionKind KindOf(KeyList list)
    {
        if (_kindBefore is null or ProfileActionKind.Single or ProfileActionKind.Workflow && Steps.FirstOrDefault(static step => step.Row == KeyRow.Press) is { } first && HoldsBySelf(first.Action))
        {
            // By itself the action also does its second thing when held: only the list with both is the plain action.
            return list is { TakesTurns: false, Press: [{ DelayMs: 0, AsLongPress: false } press], PressTwice: [], Hold: [{ DelayMs: 0, AsLongPress: true } hold] } && press.Action.Equals(hold.Action)
                ? ProfileActionKind.Single
                : ProfileActionKind.Workflow;
        }

        return list.KindFrom(_kindBefore, Steps.Any(static step => !step.Action.CanBeMultiActionStep));
    }

    private ProfileActionKind Kind => KindOf(BuildList());

    private ControlBinding BuildListBinding(ControlBinding original, ControlAppearance appearance)
    {
        var list = BuildList();
        var kind = KindOf(list);
        var changed = original with { ActionKind = kind, Appearance = appearance, Steps = [], Workflow = null };
        ActionReference Own(ActionSettings? settings = null) => kind == original.ActionKind && settings is null
            ? original.Action
            : _scaffolds[kind].ToActionReference(settings);

        return kind switch
        {
            ProfileActionKind.Single => changed with { Action = list.Press[0].Action },
            ProfileActionKind.Workflow when KeyList.Of(original) == list && original.ActionKind == kind => original with { Appearance = appearance },
            ProfileActionKind.Workflow => changed with { Action = Own(), Workflow = list.ToWorkflow(ControlInputs) with { Name = original.Workflow?.Name } },
            _ => changed with { Action = Own(kind == ProfileActionKind.MultiActionSwitch ? _turnTitles?.ToSettings() : null), Steps = list.ToSteps(kind) },
        };
    }

    // ---------------------------------------------------------------- the rows

    internal KeyRowViewModel RowOf(KeyRow row) => Rows[(int)row];

    internal string TitleOf(KeyRow row) => row switch
    {
        KeyRow.Press when _takesTurns => T("1st press"),
        KeyRow.Press when !IsPressed => ControlInputs.HasFlag(InputCapabilities.Swipe) ? T("Swipe") : T("Turn"),
        KeyRow.Press when HasTurns => T("Turn or press"),
        KeyRow.Press => T("Press"),
        KeyRow.SecondPress => T("2nd press"),
        KeyRow.PressTwice => T("Press twice"),
        _ => T("Hold"),
    };

    internal bool ShowsRow(KeyRow row) => row switch
    {
        KeyRow.Press => true,
        KeyRow.SecondPress => _takesTurns,
        _ => Has(row) || (CanGrow && IsPressed && !(HasTurns && _takesTurns) && (row != KeyRow.Hold || ControlInputs.HasFlag(InputCapabilities.LongPress))),
    };

    private bool Has(KeyRow row) => Steps.Any(step => step.Row == row);

    /// <summary>Whether more can be added: there is something to save it as.</summary>
    public bool CanGrow => IsList && !IsAlone && _scaffolds.ContainsKey(ProfileActionKind.Workflow);

    /// <summary>Two sets that take turns: offered once there are two steps. On a knob not together with holding, where every click would be a turn.</summary>
    internal bool CanTakeTurns => _takesTurns || (CanGrow && IsPressed && _scaffolds.ContainsKey(ProfileActionKind.MultiActionSwitch) &&
        Steps.Count(static step => step.Row == KeyRow.Press) > 1 && !(HasTurns && RunsOnRelease));

    /// <summary>Each press runs the other of two sets. Turning it on puts every step after the first in the second set.</summary>
    public bool TakesTurns
    {
        get => _takesTurns;
        set
        {
            if (_takesTurns == value)
            {
                return;
            }

            _takesTurns = value;
            foreach (var step in Steps.Where(step => step.Row == (value ? KeyRow.Press : KeyRow.SecondPress)).Skip(value ? 1 : 0).ToList())
            {
                step.Row = value ? KeyRow.SecondPress : KeyRow.Press;
            }

            OnStepsChanged();
        }
    }

    public bool SameEveryTime
    {
        get => !_takesTurns;
        set => TakesTurns = !value;
    }

    internal SettingFieldViewModel? TurnTitleOf(KeyRow row) =>
        _takesTurns && row <= KeyRow.SecondPress && Kind == ProfileActionKind.MultiActionSwitch ? _turnTitles?.Fields.ElementAtOrDefault((int)row) : null;

    private bool RunsOnRelease => Has(KeyRow.PressTwice) || Has(KeyRow.Hold);

    /// <summary>A press waits for the key to come up when there is something for pressing twice or holding.</summary>
    public bool ShowsReleaseHint => IsList && !IsOneAction && RunsOnRelease && IsPressed && (Has(KeyRow.Press) || Has(KeyRow.SecondPress));

    /// <summary>What a press is, in the list that says it: "what a press runs waits until you let go".</summary>
    public string ReleaseHint => Has(KeyRow.PressTwice)
        ? T("Press runs a moment after you let go, to see whether you press twice.")
        : T("Press runs when you let go, to see whether you hold it.");

    // ---------------------------------------------------------------- changing it

    /// <summary>Whether <paramref name="action"/> can be a step here.</summary>
    public bool CanInsertStep(IDeckAction action) => CanGrow && StepAction(action) is not null;

    private ActionItemViewModel? StepAction(IDeckAction action) =>
        _control is { } control ? _listActions.FirstOrDefault(item => ReferenceEquals(item.Action, action) && item.FitsControl(control)) : null;

    /// <summary>Adds an action to a row, at <paramref name="index"/> or at the end; with <paramref name="replace"/> in place of what the row had, with <paramref name="settings"/> of its own when it had some already.</summary>
    public bool InsertStep(IDeckAction action, KeyRow row, int? index = null, bool replace = false, ActionSettings? settings = null)
    {
        if (!CanGrow || StepAction(action) is not { } item)
        {
            return false;
        }

        if (replace)
        {
            TakeOut([.. Steps.Where(step => step.Row == row)]);
        }

        // The first action keeps a plugin's settings under the control's own name, the next ones under their own.
        var isFirst = Steps.Count == 0;
        if (settings is null && row == KeyRow.Hold && item.Id == SystemPlugins.LaunchAppAction.ActionId && Steps.Any(static other => other.StartsProgram is not null))
        {
            // Holding a key that starts an app: most likely to close it.
            settings = item.DefaultSettings.With(SystemPlugins.LaunchAppAction.DoesKey, SystemPlugins.LaunchAppAction.Closes);
        }

        var step = CreateStep(item, settings ?? (isFirst && row == KeyRow.Press && _kindBefore == ProfileActionKind.Single ? item.NewControlSettings : isFirst ? item.DefaultSettings : item.NewStepSettings()), row, 0,
            asLongPress: row == KeyRow.Hold && item.TwoThings is not null && Steps.Any(other => other.Action == item && !other.AsLongPress));
        foreach (var other in Steps)
        {
            other.IsExpanded = false;
        }

        step.IsExpanded = true;
        Steps.Insert(FlatIndex(row, index), step);
        if (step.AsLongPress && StartOf(step) is { } start)
        {
            step.Follow(start);
        }

        AddSecondThing(step);
        OnStepsChanged();
        return true;
    }

    /// <summary>Moves a step to a row, before the step now at <paramref name="index"/> there (to its end when null).</summary>
    public void MoveToRow(MultiActionStepEditorViewModel step, KeyRow row, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        var from = Steps.IndexOf(step);
        if (from < 0)
        {
            return;
        }

        var to = FlatIndex(row, index);
        to = to > from ? to - 1 : to;
        if (to == from && row == step.Row)
        {
            return;
        }

        step.Row = row;
        Steps.Move(from, Math.Clamp(to, 0, Steps.Count - 1));
        OnStepsChanged();
    }

    /// <summary>The place in <see cref="Steps"/> of a place in a row.</summary>
    private int FlatIndex(KeyRow row, int? index)
    {
        var before = Steps.Count(step => step.Row < row);
        var inRow = Steps.Count(step => step.Row == row);
        return before + Math.Clamp(index ?? inRow, 0, inRow);
    }

    internal void RemoveStep(MultiActionStepEditorViewModel step)
    {
        if (!Steps.Contains(step))
        {
            return;
        }

        var goes = Steps.Where(other => other == step || (other.Follows == step && StartOf(other) == step && Steps.Count(one => one.Action == step.Action && !one.AsLongPress) == 1)).ToList();
        if (goes.Count == Steps.Count && _kindBefore is ProfileActionKind.Single or ProfileActionKind.Workflow)
        {
            // Nothing is left: the same as Remove, with its undo.
            RemoveRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        TakeOut([step]);
        OnStepsChanged();
    }

    private MultiActionStepEditorViewModel CreateStep(ActionItemViewModel action, ActionSettings settings, KeyRow row, int delayMs, bool asLongPress)
    {
        var step = new MultiActionStepEditorViewModel(this, action, settings) { Row = row, DelayMilliseconds = delayMs, AsLongPress = asLongPress };
        step.Changed += (_, _) =>
        {
            if (_updatingSteps)
            {
                return;
            }

            LinkPrograms();
            if (IsAlone != _wasAlone)
            {
                // There is room for other steps now, or no longer.
                _wasAlone = IsAlone;
                ShowSteps();
                OnPropertyChanged(string.Empty);
            }

            RaiseChanged();
        };
        return step;
    }

    private void OnStepsChanged()
    {
        _updatingSteps = true;
        try
        {
            PairSteps();
            LinkPrograms();
            SortSteps();
            if (_settingsPageStep is { } shown && !Steps.Contains(shown) || _wasOneAction != IsOneAction)
            {
                ShowStepSettingsPage(null, null);
            }

            ShowSteps();
        }
        finally
        {
            _updatingSteps = false;
        }

        if (!_wasOneAction && IsOneAction && HasSettingsPage)
        {
            StepSettingsPageRequested?.Invoke(this, Steps[0]);
        }

        _wasOneAction = IsOneAction;
        _wasAlone = IsAlone;
        OnPropertyChanged(string.Empty);
        RaiseChanged();
    }

    /// <summary>
    /// Whether a plain action does its second thing when the key is held: then the list shows that under
    /// Hold, and leaving it out has to be saved as a list.
    /// </summary>
    private bool HoldsBySelf(ActionItemViewModel action) => action.TwoThings is not null && IsPressed && ControlInputs.HasFlag(InputCapabilities.LongPress);

    private MultiActionStepEditorViewModel? StartOf(MultiActionStepEditorViewModel step) =>
        Steps.FirstOrDefault(other => other != step && !other.AsLongPress && other.Action == step.Action);

    /// <summary>Puts the second thing of an action (a Timer's reset) under Hold when nothing is there.</summary>
    private void AddSecondThing(MultiActionStepEditorViewModel first)
    {
        if (HoldsBySelf(first.Action) && first is { Row: KeyRow.Press, AsLongPress: false } && !Has(KeyRow.Hold))
        {
            var second = CreateStep(first.Action, first.ToSettings(), KeyRow.Hold, 0, asLongPress: true);
            second.Follow(first);
            Steps.Add(second);
        }
    }

    /// <summary>A reset uses the settings of the step that starts, as long as there is one.</summary>
    private void PairSteps()
    {
        foreach (var step in Steps.Where(static step => step.HasTwoThings))
        {
            var start = step.AsLongPress ? StartOf(step) : null;
            step.Follow(step.Follows is { AsLongPress: false } follows && step.AsLongPress && Steps.Contains(follows) ? follows
                : start is not null && start.ToSettings().Equals(step.ToSettings()) ? start : null);
        }
    }

    /// <summary>A Launch App step that closes uses the program that another step starts, until it gets one of its own.</summary>
    private void LinkPrograms(bool saved = false)
    {
        var updating = _updatingSteps;
        _updatingSteps = true;
        try
        {
            var started = Steps.Select(static step => step.StartsProgram).OfType<string>().OrderByDescending(static program => program.Length > 0).FirstOrDefault();
            foreach (var step in Steps)
            {
                if (saved)
                {
                    step.LinkSavedProgram(started);
                }

                step.LinkProgram(started);
            }
        }
        finally
        {
            _updatingSteps = updating;
        }
    }

    /// <summary>Takes steps out, with the resets that have nothing left to reset.</summary>
    private void TakeOut(IReadOnlyCollection<MultiActionStepEditorViewModel> steps)
    {
        foreach (var step in steps)
        {
            Steps.Remove(step);
        }

        foreach (var second in Steps.Where(step => step.Follows is { } start && steps.Contains(start) && StartOf(step) is null).ToList())
        {
            Steps.Remove(second);
        }
    }

    /// <summary>Another of the two things was chosen for a step.</summary>
    internal void OnThingChanged() => OnStepsChanged();

    private void SortSteps()
    {
        var sorted = Steps.OrderBy(static step => step.Row).ToList();
        for (var index = 0; index < sorted.Count; index++)
        {
            var at = Steps.IndexOf(sorted[index]);
            if (at != index)
            {
                Steps.Move(at, index);
            }
        }
    }

    /// <summary>Puts the steps in their rows.</summary>
    private void ShowSteps()
    {
        foreach (var step in Steps)
        {
            if (step.FitTrigger(IsOneAction, HasTurns) && ShowsRow(KeyRow.Hold))
            {
                step.Row = KeyRow.Hold;
            }
        }

        SortSteps();
        foreach (var row in Rows)
        {
            row.Show([.. Steps.Where(step => step.Row == row.Id)]);
        }

        foreach (var step in Steps)
        {
            step.Settings?.ApplyLimits();
            step.RefreshPosition();
        }
    }
}
