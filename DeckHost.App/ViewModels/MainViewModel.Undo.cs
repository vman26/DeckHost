using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Undo and redo for what controls do: every binding change (drops, moves, removes, the editor
/// on the right, workflows) is recorded with the binding before and after. Quick edits of the
/// same control (typing in a field) merge into one step; a move's two changes are one step.
/// Deleting a profile, page or folder is a step too; settings pages keep their own history.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Steps kept.</summary>
    public const int UndoLimit = 100;

    /// <summary>Edits of one control closer together than this are one step.</summary>
    public static readonly TimeSpan UndoMergeWindow = TimeSpan.FromSeconds(1.5);

    private readonly List<UndoStep> _undo = [];
    private readonly List<UndoStep> _redo = [];
    private List<BindingChange>? _group;
    private List<ParentChange>? _parentGroup;
    private List<ProfileItemViewModel>? _removedGroup;
    private List<ProfileItemViewModel>? _orderGroup;
    private bool _restoring;

    /// <summary>The clock for merging quick edits (tests replace it).</summary>
    internal Func<DateTimeOffset> UndoClock { get; set; } = static () => DateTimeOffset.UtcNow;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public string UndoTip => _undo.Count > 0 ? T($"Undo {_undo[^1].Description} (Ctrl+Z). Right-click for the list.") : T("Nothing to undo");

    public string RedoTip => _redo.Count > 0 ? T($"Redo {_redo[^1].Description} (Ctrl+Y). Right-click for the list.") : T("Nothing to redo");

    /// <summary>Records the change ApplyBinding is about to make (before it makes it).</summary>
    private static readonly System.Text.Json.JsonSerializerOptions BindingComparison = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>
    /// Whether two bindings say the same thing. Record equality isn't enough: the step, setting and
    /// workflow lists are compared by reference, so an unchanged binding rebuilt by the editor would
    /// count as a change.
    /// </summary>
    internal static bool SameBinding(ControlBinding? left, ControlBinding? right) =>
        ReferenceEquals(left, right) ||
        (left is not null && right is not null &&
         System.Text.Json.JsonSerializer.Serialize(Normalized(left), BindingComparison) == System.Text.Json.JsonSerializer.Serialize(Normalized(right), BindingComparison));

    /// <summary>No settings and empty settings mean the same (a binding read from the file has none, the editor builds empty ones).</summary>
    private static ControlBinding Normalized(ControlBinding binding) => binding with
    {
        Action = Normalized(binding.Action),
        Steps = [.. binding.Steps.Select(static step => step with { Action = Normalized(step.Action) })],
    };

    private static ActionReference Normalized(ActionReference action) =>
        action.Settings is { } settings && !settings.Any() ? action with { Settings = null } : action;

    private void RecordBindingChange(ProfileItemViewModel layout, string controlId, ControlBinding? after)
    {
        if (_restoring)
        {
            return;
        }

        var before = layout.GetModel(controlId);
        if (SameBinding(before, after))
        {
            return;
        }

        var change = new BindingChange(layout.Id, controlId, before, after);
        if (_group is not null)
        {
            _group.Add(change);
            return;
        }

        var now = UndoClock();
        if (_undo.Count > 0 && _undo[^1] is { Changes: [var last], Parents.Count: 0, Removed.Count: 0 } previous &&
            last.LayoutId == change.LayoutId && string.Equals(last.ControlId, change.ControlId, StringComparison.OrdinalIgnoreCase) &&
            SameAction(last.After, after) && now - previous.Time < UndoMergeWindow && _redo.Count == 0)
        {
            // Typing in a field: one step from the first value to the last.
            _undo[^1] = previous with { Changes = [last with { After = after }], Time = now, DoneAt = now };
            return;
        }

        Push(new UndoStep([change], Describe(change), now));
    }

    /// <summary>Another action (or none) is a step of its own, however soon it follows.</summary>
    private static bool SameAction(ControlBinding? before, ControlBinding? after) =>
        before is not null && after is not null && before.ActionKind == after.ActionKind &&
        before.Action.PluginId == after.Action.PluginId && before.Action.ActionId == after.Action.ActionId &&
        before.StepActions.Select(static step => (step.PluginId, step.ActionId)).SequenceEqual(after.StepActions.Select(static step => (step.PluginId, step.ActionId)));

    /// <summary>
    /// Several binding changes as one step (a move, a swap, a starter layout). Quick steps with the same
    /// <paramref name="mergeKey"/> become one (dragging a slider that styles several controls).
    /// </summary>
    private void Grouped(string description, Action changes, string? mergeKey = null)
    {
        if (_group is not null || _restoring)
        {
            changes();
            return;
        }

        _group = [];
        _parentGroup = [];
        _removedGroup = [];
        _orderGroup = null;
        try
        {
            changes();
        }
        finally
        {
            var group = _group;
            var parents = _parentGroup;
            var removed = _removedGroup;
            _group = null;
            _parentGroup = null;
            _removedGroup = null;
            if (group.Count > 0 || parents.Count > 0 || removed.Count > 0)
            {
                var step = new UndoStep(group, description, UndoClock()) { Parents = parents, Removed = removed, Order = _orderGroup ?? [], MergeKey = mergeKey };
                if (mergeKey is not null && _redo.Count == 0 && _undo.Count > 0 && _undo[^1] is { Removed.Count: 0 } previous &&
                    previous.MergeKey == mergeKey && step.Time - previous.Time < UndoMergeWindow)
                {
                    _undo[^1] = previous with { Changes = Merge(previous.Changes, group), Time = step.Time, DoneAt = step.Time };
                }
                else
                {
                    Push(step);
                }
            }
        }
    }

    /// <summary>Two steps' changes as one: a control in both goes from its first value to its last.</summary>
    private static List<BindingChange> Merge(IReadOnlyList<BindingChange> earlier, IReadOnlyList<BindingChange> later)
    {
        var merged = earlier.ToList();
        foreach (var change in later)
        {
            var index = merged.FindIndex(known => known.LayoutId == change.LayoutId && string.Equals(known.ControlId, change.ControlId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                merged.Add(change);
            }
            else
            {
                merged[index] = merged[index] with { After = change.After };
            }
        }

        return merged;
    }

    /// <summary>The last step also took folders away (their Folder keys are gone): undo brings them back with the keys.</summary>
    private void RecordRemovedLayouts(IReadOnlyList<ProfileItemViewModel> removed)
    {
        if (_removedGroup is not null)
        {
            _removedGroup.AddRange(removed);
        }
        else if (!_restoring && _undo.Count > 0 && removed.Count > 0)
        {
            _undo[^1] = _undo[^1] with { Removed = [.. _undo[^1].Removed, .. removed] };
        }
    }

    /// <summary>Puts removed folders back (undo), or takes them away again (redo).</summary>
    private void RestoreRemovedLayouts(UndoStep step, bool undo)
    {
        if (step.RemovedProfile is { } profile)
        {
            if (!undo)
            {
                if (SelectedProfile?.RootProfile == profile)
                {
                    SelectedProfile = Profiles.First(other => other != profile);
                }

                Profiles.Remove(profile);
            }
            else if (!Profiles.Contains(profile))
            {
                Profiles.Insert(Math.Clamp(step.ProfileIndex, 0, Profiles.Count), profile);
                foreach (var layout in profile.AllLayouts.ToList())
                {
                    foreach (var binding in layout.TakeAllBindings().ToList())
                    {
                        PutOn(layout, binding.ControlId, binding);
                    }
                }
            }
        }

        foreach (var folder in step.Removed)
        {
            var layouts = folder.RootProfile.Layouts;
            if (!undo)
            {
                layouts.Remove(folder);
            }
            else if (!layouts.Contains(folder))
            {
                layouts.Add(folder);

                // Plugins may have come or gone since.
                foreach (var binding in folder.TakeAllBindings().ToList())
                {
                    PutOn(folder, binding.ControlId, binding);
                }
            }
        }

        // Pages go back to the place they had: their order is their number.
        if (undo && step.Order.Count > 0 && step.Removed.Count > 0)
        {
            var layouts = step.Removed[0].RootProfile.Layouts;
            var place = 0;
            foreach (var layout in step.Order)
            {
                var index = layouts.IndexOf(layout);
                if (index >= 0)
                {
                    layouts.Move(index, place++);
                }
            }
        }
    }

    private void Push(UndoStep step)
    {
        _undo.Add(step with { DoneAt = step.Time });
        if (_undo.Count > UndoLimit)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
        DismissUndoOffer();
        RaiseUndoChanged();
    }

    /// <summary>What can be undone, the newest first, to go back several steps at once.</summary>
    public UndoListViewModel UndoSteps() => new(this, isRedo: false, [.. _undo.AsEnumerable().Reverse().Select(Item)]);

    /// <summary>What can be redone, in the order it comes back.</summary>
    public UndoListViewModel RedoSteps() => new(this, isRedo: true, [.. _redo.AsEnumerable().Reverse().Select(Item)]);

    private UndoListItemViewModel Item(UndoStep step, int index)
    {
        var description = step.Description;
        return new UndoListItemViewModel(index + 1, string.Concat(description[..1].ToUpper(System.Globalization.CultureInfo.CurrentCulture), description.AsSpan(1)), UndoClock() - step.DoneAt);
    }

    /// <summary>Undoes the last <paramref name="count"/> steps.</summary>
    public void Undo(int count) => Repeat(count, _undo, _redo, undo: true);

    /// <summary>Redoes the last <paramref name="count"/> undone steps.</summary>
    public void Redo(int count) => Repeat(count, _redo, _undo, undo: false);

    private void Repeat(int count, List<UndoStep> from, List<UndoStep> to, bool undo)
    {
        var steps = Math.Min(count, from.Count);
        Batched(() =>
        {
            for (var step = 0; step < steps; step++)
            {
                Restore(from, to, undo);
            }
        });
        if (steps > 1)
        {
            StatusMessage = undo ? T($"Undid {steps} steps.") : T($"Redid {steps} steps.");
        }
    }

    [RelayCommand]
    public void Undo() => Restore(_undo, _redo, undo: true);

    [RelayCommand]
    public void Redo() => Restore(_redo, _undo, undo: false);

    private void Restore(List<UndoStep> from, List<UndoStep> to, bool undo)
    {
        if (from.Count == 0)
        {
            return;
        }

        var step = from[^1];
        from.RemoveAt(from.Count - 1);
        _restoring = true;
        try
        {
            Batched(() =>
            {
                RestoreRemovedLayouts(step, undo);
                var changes = undo ? step.Changes.AsEnumerable().Reverse() : step.Changes;
                foreach (var change in changes)
                {
                    ApplyTo(change.LayoutId, change.ControlId, undo ? change.Before : change.After);
                }

                foreach (var parent in step.Parents)
                {
                    if (AllLayouts.FirstOrDefault(layout => layout.Id == parent.LayoutId) is { } folder)
                    {
                        folder.ParentId = undo ? parent.Before : parent.After;
                    }
                }

                if (SelectedProfile is { } shown && step.Removed.Contains(shown) && !undo)
                {
                    // The folder that is open goes away again: show the page it was on.
                    SelectedProfile = shown.RootProfile;
                }

                if (step.Parents.Count > 0 || step.Removed.Count > 0 || step.RemovedProfile is not null)
                {
                    RefreshPages();
                    SyncProfilesToHost();
                }
            });
        }
        finally
        {
            _restoring = false;
        }

        DismissUndoOffer();
        to.Add(step with { Time = DateTimeOffset.MinValue });
        StatusMessage = undo ? T($"Undid {step.Description}.") : T($"Redid {step.Description}.");
        RaiseUndoChanged();
    }

    /// <summary>Puts a binding back on its layout, also when another layout is shown.</summary>
    private void ApplyTo(string layoutId, string controlId, ControlBinding? model)
    {
        if (ReferenceEquals(SelectedProfile, null) || SelectedProfile.Id != layoutId)
        {
            if (AllLayouts.FirstOrDefault(candidate => candidate.Id == layoutId) is not { } layout)
            {
                return;
            }

            PutOn(layout, controlId, model);
            SyncProfilesToHost();
            return;
        }

        ApplyBinding(controlId, model);
    }

    /// <summary>Changes a binding of a layout the editor doesn't show (no history, no host sync).</summary>
    private void PutOn(ProfileItemViewModel layout, string controlId, ControlBinding? model)
    {
        if (model is null)
        {
            layout.RemoveBinding(controlId);
        }
        else if (Resolve(model) is { } resolved)
        {
            layout.SetBinding(resolved);
            SyncFolderName(model);
        }
        else
        {
            layout.AddUnresolvedBinding(model);
        }
    }

    /// <summary>Hangs a folder from another layout (a Folder key moved there), as part of the current step.</summary>
    private void Reparent(ProfileItemViewModel folder, string newParentId)
    {
        if (folder.ParentId == newParentId)
        {
            return;
        }

        if (!_restoring)
        {
            _parentGroup?.Add(new ParentChange(folder.Id, folder.ParentId, newParentId));
        }

        folder.ParentId = newParentId;
    }

    /// <summary>Forgets the history (profiles replaced, another device shown).</summary>
    private void ClearUndo()
    {
        DismissUndoOffer();
        _undo.Clear();
        _redo.Clear();
        _group = null;
        _parentGroup = null;
        _removedGroup = null;
        RaiseUndoChanged();
    }

    private void RaiseUndoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTip));
        OnPropertyChanged(nameof(RedoTip));
    }

    private string Describe(BindingChange change)
    {
        var control = _controlsById.TryGetValue(change.ControlId, out var item) ? item.DisplayName : change.ControlId;
        return (change.Before, change.After) switch
        {
            (null, { } after) => T($"putting {T(after.Action.ActionName)} on {control}"),
            ({ } before, null) => T($"removing {T(before.Action.ActionName)} from {control}"),
            _ => T($"the change to {control}"),
        };
    }

    private sealed record BindingChange(string LayoutId, string ControlId, ControlBinding? Before, ControlBinding? After);

    private sealed record ParentChange(string LayoutId, string? Before, string? After);

    private sealed record UndoStep(IReadOnlyList<BindingChange> Changes, string Description, DateTimeOffset Time)
    {
        /// <summary>When it was done, for the list (<see cref="Time"/> only decides what merges).</summary>
        public DateTimeOffset DoneAt { get; init; }

        /// <summary>Folders hung from another layout in this step (a Folder key moved to another page).</summary>
        public IReadOnlyList<ParentChange> Parents { get; init; } = [];

        /// <summary>Folders that went with their Folder keys in this step.</summary>
        public IReadOnlyList<ProfileItemViewModel> Removed { get; init; } = [];

        /// <summary>The profile's pages and folders before the step, to put removed ones back in their place.</summary>
        public IReadOnlyList<ProfileItemViewModel> Order { get; init; } = [];

        /// <summary>A profile deleted in this step, with its pages and folders, and where it stood.</summary>
        public ProfileItemViewModel? RemovedProfile { get; init; }

        public int ProfileIndex { get; init; }

        /// <summary>Quick steps with the same key are one (see <see cref="Grouped"/>).</summary>
        public string? MergeKey { get; init; }
    }
}
