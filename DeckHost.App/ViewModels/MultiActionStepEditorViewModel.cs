using System;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.SystemPlugins;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>One step in the list "What it does": its action, its settings, when it runs and how long it waits first.</summary>
public partial class MultiActionStepEditorViewModel : ViewModelBase
{
    private readonly ControlCustomizationViewModel _owner;
    private ActionSettings _stored;
    private bool _asLongPress;
    private int _delayMilliseconds;
    private bool _isExpanded;
    private bool _isSettingsPageOpen;
    private bool _isDropBefore;

    public MultiActionStepEditorViewModel(ControlCustomizationViewModel owner, ActionItemViewModel action, ActionSettings settings)
    {
        _owner = owner;
        _stored = settings;
        Action = action;
        Settings = EditorFor(settings);
    }

    private SettingsEditorViewModel? EditorFor(ActionSettings settings)
    {
        if (!Action.HasSettings)
        {
            return null;
        }

        var editor = new SettingsEditorViewModel(Action.SettingDefinitions, settings, _owner.ControlInputs);
        if (Action.Action is DeckActionBase own)
        {
            // Applied once the list knows whether this is its only action.
            editor.LimitOptions((key, value, now) => own.OffersOption(key, value, now, isStep: !_owner.IsOneAction, _owner.ControlId));
        }

        editor.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ClosesLinkedProgram));
            OnPropertyChanged(nameof(LinkedProgramHint));
            Changed?.Invoke(this, EventArgs.Empty);
        };
        return editor;
    }

    /// <summary>
    /// The step whose settings this one uses: a Timer's reset belongs to the Timer that starts, so its
    /// minutes are set in one place. Null for a step with settings of its own.
    /// </summary>
    internal MultiActionStepEditorViewModel? Follows { get; private set; }

    /// <summary>Uses the settings of <paramref name="step"/> from now on; null: keeps the ones it has as its own.</summary>
    internal void Follow(MultiActionStepEditorViewModel? step)
    {
        if (Follows == step)
        {
            return;
        }

        _stored = ToSettings();
        Follows = step;
        Settings = step is null ? EditorFor(_stored) : null;
        OnPropertyChanged(string.Empty);
    }

    public event EventHandler? Changed;

    /// <summary>The step's settings; an action without fields keeps what was stored (a Stream Deck plugin's step name).</summary>
    public ActionSettings ToSettings()
    {
        var settings = Follows?.ToSettings() ?? Settings?.ToSettings() ?? _stored;
        return ClosesLinkedProgram ? settings.With(LaunchAppAction.PathKey, _linkedProgram) : settings;
    }

    // ---------------------------------------------------------------- Launch App: closing what the control starts

    private string _linkedProgram = string.Empty;

    private SettingFieldViewModel? Program => Action.Id != LaunchAppAction.ActionId ? null : Settings?.Fields.FirstOrDefault(static candidate => candidate.Definition.Key == LaunchAppAction.PathKey);

    private bool Closes => Program is not null && Settings!.ToSettings().Get(LaunchAppAction.DoesKey) == LaunchAppAction.Closes;

    /// <summary>The program this step starts (empty until one is chosen); null for a step that starts none.</summary>
    internal string? StartsProgram => Program is { } program && !Closes ? program.Value.Trim() : null;

    /// <summary>It closes the program another step starts: its own field is empty then, and it is saved with that program.</summary>
    public bool ClosesLinkedProgram => _linkedProgram.Length > 0 && Closes && string.IsNullOrWhiteSpace(Program!.Value);

    public string LinkedProgramHint => ClosesLinkedProgram
        ? T($"Closes {LaunchAppAction.ProgramName(_linkedProgram)}, which this control starts. Choose a program to close another one.")
        : string.Empty;

    /// <summary>Tells the step which program the control starts (null: it has no such step any more, and this one keeps the program it had as its own).</summary>
    internal void LinkProgram(string? started)
    {
        if (!Closes || started == _linkedProgram)
        {
            return;
        }

        if (started is null && ClosesLinkedProgram)
        {
            Program!.Value = _linkedProgram;
        }

        _linkedProgram = started ?? string.Empty;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Shows a saved program that is the one the control starts as linked to it.</summary>
    internal void LinkSavedProgram(string? started)
    {
        if (started is { Length: > 0 } && Closes && Program!.Value.Trim() == started)
        {
            Program.Value = string.Empty;
        }
    }

    /// <summary>With these settings it can't share the control with other steps.</summary>
    internal bool WorksAlone => Action.WorksAloneWith(ToSettings());

    /// <summary>When it runs. Changed through <see cref="ControlCustomizationViewModel.MoveToRow"/>.</summary>
    public KeyRow Row { get; internal set; }

    /// <summary>The action gets a long press: what it does by itself when the key is held (a Counter goes back to zero).</summary>
    public bool AsLongPress
    {
        get => _asLongPress;
        internal init => _asLongPress = value;
    }

    /// <summary>The action does two things, and this step is one of them, whatever starts it.</summary>
    public bool HasTwoThings => Action.TwoThings is not null;

    public string FirstThing => Action.TwoThings?.OnPress ?? string.Empty;

    public string SecondThing => Action.TwoThings?.OnHold ?? string.Empty;

    public bool DoesFirst
    {
        get => !_asLongPress;
        set => SetAsLongPress(!value);
    }

    public bool DoesSecond
    {
        get => _asLongPress;
        set => SetAsLongPress(value);
    }

    private void SetAsLongPress(bool value)
    {
        if (_asLongPress != value)
        {
            _asLongPress = value;
            _owner.OnThingChanged();
        }
    }

    /// <summary>How long to wait before this step, in milliseconds.</summary>
    public int DelayMilliseconds
    {
        get => _delayMilliseconds;
        set
        {
            if (SetProperty(ref _delayMilliseconds, Math.Clamp(value, 0, StepGroups.MaxDelayMs)))
            {
                OnPropertyChanged(nameof(Delay));
                OnPropertyChanged(nameof(HasDelay));
                RefreshDelay();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>The wait for the number box (seconds, as a decimal because NumericUpDown wants one).</summary>
    public decimal? Delay
    {
        get => _delayMilliseconds / 1000m;
        set
        {
            // An empty box is one being typed in, not a wait of nothing.
            if (value is { } seconds)
            {
                DelayMilliseconds = (int)Math.Round(seconds * 1000m);
            }
        }
    }

    public bool HasDelay => _delayMilliseconds > 0;

    // Keeps the box open while a 0 is on its way to 0.5.
    private bool _editsDelay;

    /// <summary>The wait stands above the step: it has one, or one is being typed.</summary>
    public bool ShowsDelay => HasDelay || _editsDelay;

    /// <summary>One can be set: with only one action there is nothing to wait for.</summary>
    public bool CanSetDelay => !ShowsDelay && !_owner.IsOneAction;

    /// <summary>The place between this step and the one before it offers to set one.</summary>
    public bool OffersDelayBetween => CanSetDelay && Position > 1;

    [RelayCommand]
    private void SetDelay()
    {
        const int FirstDelay = 1000;
        _editsDelay = true;
        DelayMilliseconds = FirstDelay;
    }

    [RelayCommand]
    private void RemoveDelay()
    {
        _editsDelay = false;
        DelayMilliseconds = 0;
        RefreshDelay();
    }

    /// <summary>The box was left: a wait of 0 is none.</summary>
    internal void EndDelay()
    {
        _editsDelay = false;
        RefreshDelay();
    }

    private void RefreshDelay()
    {
        OnPropertyChanged(nameof(ShowsDelay));
        OnPropertyChanged(nameof(CanSetDelay));
        OnPropertyChanged(nameof(OffersDelayBetween));
    }

    public ActionItemViewModel Action { get; }

    public SettingsEditorViewModel? Settings { get; private set; }

    public bool HasSettings => Settings is not null;

    public string Name => Action.TwoThings is { } things ? T($"{Action.Name}: {(AsLongPress ? things.OnHold : things.OnPress)}")
        : AsLongPress ? T($"{Action.Name} (as when held)")
        : Action.StepNameWith(ToSettings());

    public string Title => $"{Position}. {Name}";

    public string PluginName => Action.PluginName;

    /// <summary>Its place in its row, from 1.</summary>
    public int Position => _owner.RowOf(Row).Steps.IndexOf(this) + 1;

    public bool CanMoveUp => Position > 1;

    public bool CanMoveDown => Position < _owner.RowOf(Row).Steps.Count;

    public bool CanMoveToPress => Row != KeyRow.Press && _owner.ShowsRow(KeyRow.Press);

    public bool CanMoveToSecondPress => Row != KeyRow.SecondPress && _owner.ShowsRow(KeyRow.SecondPress);

    public bool CanMoveToPressTwice => Row != KeyRow.PressTwice && _owner.ShowsRow(KeyRow.PressTwice);

    public bool CanMoveToHold => Row != KeyRow.Hold && _owner.ShowsRow(KeyRow.Hold);

    /// <summary>Its settings are shown under it.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>Whether the step's action has its own settings page (Stream Deck property inspector).</summary>
    public bool HasSettingsPage => Action.Action.HasSettingsPage;

    /// <summary>The page of a control's one action is always shown; a step's opens with a button.</summary>
    public bool OffersSettingsPage => HasSettingsPage && !_owner.IsOneAction;

    /// <summary>The step's settings page is shown below the steps.</summary>
    public bool IsSettingsPageOpen
    {
        get => _isSettingsPageOpen;
        set
        {
            if (SetProperty(ref _isSettingsPageOpen, value))
            {
                OnPropertyChanged(nameof(SettingsPageLabel));
            }
        }
    }

    public string SettingsPageLabel => IsSettingsPageOpen ? T("Close plugin settings") : T("Plugin settings…");

    [RelayCommand]
    private void ToggleSettingsPage() => _owner.ToggleStepSettingsPage(this);

    /// <summary>A dragged action or step would land just above this step.</summary>
    public bool IsDropBefore
    {
        get => _isDropBefore;
        set => SetProperty(ref _isDropBefore, value);
    }

    /// <summary>The setting that says which input runs the action; null when the action has none.</summary>
    private SettingFieldViewModel? Trigger =>
        Action.Action is DeckActionBase && Settings is { } settings
            ? settings.Fields.FirstOrDefault(static candidate => candidate.Definition.Key == DeckActionBase.TriggerKey)
            : null;

    /// <summary>
    /// In a list the row says when a step runs, so the action's own "Run when" is only shown where it
    /// still says something: on the one action of a control, and for turns and swipes.
    /// </summary>
    /// <returns>True when the action was set to run on a hold, which is a row of its own.</returns>
    internal bool FitTrigger(bool isOneAction, bool hasTurns)
    {
        if (Trigger is not { } trigger)
        {
            return false;
        }

        var onlyPress = Row is KeyRow.PressTwice or KeyRow.Hold;
        var wantsHold = !isOneAction && Row == KeyRow.Press && trigger.Value == "longpress";
        if (wantsHold || (onlyPress && trigger.Value != "press"))
        {
            trigger.Value = "press";
        }

        trigger.IsLeftOut = !isOneAction && (onlyPress || wantsHold || (!hasTurns && trigger.Value == "press"));
        return wantsHold;
    }

    public void RefreshPosition() => OnPropertyChanged(string.Empty);

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void Remove() => _owner.RemoveStep(this);

    [RelayCommand]
    private void MoveUp() => _owner.MoveToRow(this, Row, Position - 2);

    [RelayCommand]
    private void MoveDown() => _owner.MoveToRow(this, Row, Position + 1);

    [RelayCommand]
    private void MoveToPress() => _owner.MoveToRow(this, KeyRow.Press);

    [RelayCommand]
    private void MoveToSecondPress() => _owner.MoveToRow(this, KeyRow.SecondPress);

    [RelayCommand]
    private void MoveToPressTwice() => _owner.MoveToRow(this, KeyRow.PressTwice);

    [RelayCommand]
    private void MoveToHold() => _owner.MoveToRow(this, KeyRow.Hold);
}
