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
    private readonly ActionSettings _stored;
    private int _delayMilliseconds;
    private bool _isExpanded;
    private bool _isSettingsPageOpen;
    private bool _isDropBefore;

    public MultiActionStepEditorViewModel(ControlCustomizationViewModel owner, ActionItemViewModel action, ActionSettings settings)
    {
        _owner = owner;
        _stored = settings;
        Action = action;
        if (action.HasSettings)
        {
            Settings = new SettingsEditorViewModel(action.SettingDefinitions, settings, owner.ControlInputs);
            if (action.Action is DeckActionBase own)
            {
                // Applied once the list knows whether this is its only action.
                Settings.LimitOptions((key, value, now) => own.OffersOption(key, value, now, isStep: !owner.IsOneAction, owner.ControlId));
            }

            Settings.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? Changed;

    /// <summary>The step's settings; an action without fields keeps what was stored (a Stream Deck plugin's step name).</summary>
    public ActionSettings ToSettings() => Settings?.ToSettings() ?? _stored;

    /// <summary>With these settings it can't share the control with other steps.</summary>
    internal bool WorksAlone => Action.WorksAloneWith(ToSettings());

    /// <summary>When it runs. Changed through <see cref="ControlCustomizationViewModel.MoveToRow"/>.</summary>
    public KeyRow Row { get; internal set; }

    /// <summary>The action gets a long press: what it does by itself when the key is held (a Counter resets).</summary>
    public bool AsLongPress { get; internal set; }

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

    public SettingsEditorViewModel? Settings { get; }

    public bool HasSettings => Settings is not null;

    public string Name => AsLongPress ? T($"{Action.Name} (as when held)") : Action.Name;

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
