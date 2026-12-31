using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;

namespace DeckHost.App.ViewModels;

/// <summary>When a step runs: the rows of the list in Setup.</summary>
public enum KeyRow
{
    /// <summary>A press (with turns the first one), and on a knob or swipe also a turn or swipe.</summary>
    Press,

    /// <summary>The second press, when two sets take turns.</summary>
    SecondPress,

    PressTwice,

    Hold,
}

/// <summary>One row of the list "What it does": its steps, or a button to add the first one.</summary>
public sealed partial class KeyRowViewModel(ControlCustomizationViewModel owner, KeyRow id) : ViewModelBase
{
    private int? _dropIndex;

    public KeyRow Id { get; } = id;

    public string Title => owner.TitleOf(Id);

    public ObservableCollection<MultiActionStepEditorViewModel> Steps { get; } = [];

    public bool IsEmpty => Steps.Count == 0;

    public bool IsVisible => owner.ShowsRow(Id);

    /// <summary>The choice between the same every time and taking turns stands under Press.</summary>
    public bool ShowsTurns => Id == KeyRow.Press && owner.CanTakeTurns;

    /// <summary>What the key says while this set is the next one, when two sets take turns.</summary>
    public SettingFieldViewModel? TitleField => owner.TurnTitleOf(Id);

    public bool HasTitleField => TitleField is not null;

    /// <summary>An action that works alone leaves no room for more.</summary>
    public bool CanAdd => IsEmpty || owner.CanGrow;

    public string AddText => IsEmpty ? T("Add an action") : T("Add a step");

    public string AddToolTip => T($"Shows the actions: press one to put it under {Title}");

    [RelayCommand]
    private void Add() => owner.AskForAction(Id);

    /// <summary>Where a dragged step would land (null: not here).</summary>
    public int? DropIndex
    {
        get => _dropIndex;
        set
        {
            _dropIndex = value;
            for (var index = 0; index < Steps.Count; index++)
            {
                Steps[index].IsDropBefore = value == index;
            }

            OnPropertyChanged(nameof(IsDropAtEnd));
        }
    }

    public bool IsDropAtEnd => _dropIndex is { } index && index >= Steps.Count;

    /// <summary>Shows these steps, keeping the ones that stay (a rebuilt card would lose the focus).</summary>
    internal void Show(IReadOnlyList<MultiActionStepEditorViewModel> steps)
    {
        for (var index = Steps.Count - 1; index >= 0; index--)
        {
            if (!System.Linq.Enumerable.Contains(steps, Steps[index]))
            {
                Steps.RemoveAt(index);
            }
        }

        for (var index = 0; index < steps.Count; index++)
        {
            var at = Steps.IndexOf(steps[index]);
            if (at < 0)
            {
                Steps.Insert(index, steps[index]);
            }
            else if (at != index)
            {
                Steps.Move(at, index);
            }
        }

        // Everything else follows from the whole list.
        OnPropertyChanged(string.Empty);
    }
}
