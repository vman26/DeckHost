using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Enums;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The top of Setup: which control this is and where, what it shows right now, and how a knob and
/// its screen share that screen. They stay two controls with an action each.
/// </summary>
public sealed partial class ControlPlaceViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly ControlItemViewModel? _linked;
    private bool _wantsOwn;

    public ControlPlaceViewModel(MainViewModel main, ControlItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(item);
        _main = main;
        Item = item;
        _linked = main.LinkedControl(item);
        var layout = main.SelectedProfile;
        var page = layout is null ? string.Empty : layout.IsFolder ? layout.Name : layout.PageTitle;
        Where = HasSomething ? T($"{item.DisplayName} on {page}") : T($"On {page}");
        _wantsOwn = IsScreenOfKnob && main.ShowsOwnContent(item);
    }

    /// <summary>The control on the canvas: its live picture, and the light of a knob.</summary>
    public ControlItemViewModel Item { get; }

    private bool HasSomething => Item.HasAssignment || Item.IsUnavailable;

    /// <summary>What it does in a word, or its name while it does nothing.</summary>
    public string Title => Item.AssignedBinding is { IsDisplayContentOnly: false } binding ? binding.DisplayName : Item.DisplayName;

    /// <summary>Which control, on which page or in which folder.</summary>
    public string Where { get; }

    // ---------------------------------------------------------------- a knob and its screen

    public bool HasLinked => _linked is not null;

    private ControlItemViewModel? Knob => Item.IsKnob ? Item : _linked;

    private ControlItemViewModel? Screen => Item.IsKnob ? _linked : Item;

    public string KnobName => Knob?.DisplayName ?? string.Empty;

    public string ScreenName => Screen?.DisplayName ?? string.Empty;

    /// <summary>Which of the two is set up now; choosing the other one selects it on the canvas.</summary>
    public bool IsKnobPicked
    {
        get => Item.IsKnob;
        set => Pick(value ? Knob : null);
    }

    public bool IsScreenPicked
    {
        get => !Item.IsKnob;
        set => Pick(value ? Screen : null);
    }

    private void Pick(ControlItemViewModel? control)
    {
        if (control is not null && control != Item)
        {
            _main.SelectedControl = control;
        }
    }

    /// <summary>A screen that a knob can show itself on.</summary>
    public bool IsScreenOfKnob => HasLinked && !Item.IsKnob;

    /// <summary>The knob fills this screen.</summary>
    public bool ShowsKnob
    {
        get => IsScreenOfKnob && !_wantsOwn;
        set
        {
            if (!value || !_wantsOwn || _linked is null)
            {
                return;
            }

            _wantsOwn = false;
            if (_main.ShowsOwnContent(Item))
            {
                // The editor is made again with the change.
                _main.ShowKnobOn(Item, _linked);
            }
            else
            {
                _main.ShowOnScreen(_linked, true);
                RaiseShows();
            }
        }
    }

    /// <summary>This screen has an action of its own, or is about to get one.</summary>
    public bool ShowsOwn
    {
        get => !ShowsKnob;
        set
        {
            if (value && !_wantsOwn)
            {
                _wantsOwn = true;
                RaiseShows();
            }
        }
    }

    private void RaiseShows()
    {
        OnPropertyChanged(nameof(ShowsKnob));
        OnPropertyChanged(nameof(ShowsOwn));
        OnPropertyChanged(nameof(CanShowStrip));
        OnPropertyChanged(nameof(AsksForAction));
        OnPropertyChanged(nameof(CanTry));
        OnPropertyChanged(nameof(KnobText));
    }

    /// <summary>For a control without an action: the ones most people put on one like it.</summary>
    public IReadOnlyList<ActionItemViewModel> Suggestions => _suggestions ??= SearchViewModel.Suggest(_main.ListedActions, Item.Control);

    private IReadOnlyList<ActionItemViewModel>? _suggestions;

    public bool HasSuggestions => Suggestions.Count > 0;

    private bool KnobHasAction => _linked?.HasAssignment == true;

    /// <summary>While the knob fills the screen: what that means here.</summary>
    public string KnobText => !KnobHasAction
        ? T($"{KnobName} does nothing yet. Give it an action and this screen shows it.")
        : _linked!.AssignedBinding!.Model.Appearance.ShowOnLinkedDisplay
            ? T($"Shows what {KnobName} does: {_linked.AssignedBinding.DisplayName}. A tap works like pressing the knob.")
            : T($"{KnobName} doesn't show itself here. Turn that on under How it looks of the knob.");

    /// <summary>The screen has its own action and the knob one too: the knob can keep a strip along the edge.</summary>
    public bool CanShowStrip => IsScreenOfKnob && ShowsOwn && KnobHasAction && _main.ShowsOwnContent(Item);

    public string StripLabel => T($"Keep {KnobName} in a strip along the edge");

    public bool KeepsStrip
    {
        get => _linked?.AssignedBinding?.Model.Appearance.ShowOnLinkedDisplay == true;
        set
        {
            if (_linked is not null && value != KeepsStrip)
            {
                _main.ShowOnScreen(_linked, value);
                OnPropertyChanged();
            }
        }
    }

    // ---------------------------------------------------------------- a swipe

    /// <summary>The bar for swiping over the whole touch strip.</summary>
    public bool IsSwipe => Item.IsSwipe;

    /// <summary>A swipe without an action turns the page, so it is never empty.</summary>
    public bool ShowsSwipeHint => IsSwipe && !HasSomething;

    /// <summary>Whether an empty control asks what it should do: not a swipe (it turns pages) or a screen that shows its knob.</summary>
    public bool AsksForAction => !ShowsSwipeHint && !ShowsKnob;

    // ---------------------------------------------------------------- what the buttons do

    /// <summary>Whether pressing it does something: its own action, the knob's on a screen that shows the knob, or turning the page.</summary>
    public bool CanTry => Item.HasAssignment || ShowsSwipeHint || (ShowsKnob && KnobHasAction);

    [RelayCommand]
    private void Try() => _main.TryControl(Item);

    [RelayCommand]
    private void ChangeBackground()
    {
        // Where the background comes from: this page's own, or its profile.
        if (_main.SelectedProfile is { IsRoot: false, OverridesBackground: true })
        {
            _main.ShowPage();
        }
        else
        {
            _main.ShowProfile();
        }
    }
}
