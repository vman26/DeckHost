using System;
using System.Collections.Generic;

namespace DeckHost.App.ViewModels;

/// <summary>The steps behind the Undo or Redo button: pointing at one marks everything up to it, a click undoes (or redoes) that.</summary>
public sealed class UndoListViewModel(MainViewModel main, bool isRedo, IReadOnlyList<UndoListItemViewModel> steps) : ViewModelBase
{
    private int _marked;

    public IReadOnlyList<UndoListItemViewModel> Steps { get; } = steps;

    public string Title => isRedo ? T("Redo up to…") : T("Undo back to…");

    /// <summary>How many steps a click takes, or how to choose them.</summary>
    public string Summary => _marked == 0 ? T("Point at a step")
        : isRedo ? Plural(_marked, $"Redo {_marked} step", $"Redo {_marked} steps")
        : Plural(_marked, $"Undo {_marked} step", $"Undo {_marked} steps");

    /// <summary>Marks the steps up to this one; null marks none.</summary>
    public void Mark(UndoListItemViewModel? upTo)
    {
        _marked = upTo?.Count ?? 0;
        foreach (var step in Steps)
        {
            step.IsMarked = step.Count <= _marked;
        }

        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>Undoes or redoes everything up to this step, itself included.</summary>
    public void Take(UndoListItemViewModel upTo)
    {
        ArgumentNullException.ThrowIfNull(upTo);
        if (isRedo)
        {
            main.Redo(upTo.Count);
        }
        else
        {
            main.Undo(upTo.Count);
        }
    }
}

/// <summary>One step of the <see cref="UndoListViewModel"/>.</summary>
/// <param name="count">How many steps it takes to undo this one: itself and the ones after it.</param>
public sealed class UndoListItemViewModel(int count, string text, TimeSpan age) : ViewModelBase
{
    private bool _isMarked;

    public int Count { get; } = count;

    public string Text { get; } = text;

    /// <summary>How long ago it was done.</summary>
    public string When => age < TimeSpan.FromMinutes(1) ? T("now")
        : age < TimeSpan.FromHours(1) ? T($"{(int)age.TotalMinutes} min")
        : T($"{(int)age.TotalHours} h");

    public bool IsMarked
    {
        get => _isMarked;
        set => SetProperty(ref _isMarked, value);
    }
}
