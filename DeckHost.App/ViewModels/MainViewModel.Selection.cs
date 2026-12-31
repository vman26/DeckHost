using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Several controls at once: selecting them (Ctrl+click, Shift+click, a rectangle, Ctrl+A) and
/// moving, copying, pasting, deleting and styling them together, each as one undo step.
/// <see cref="SelectedControl"/> stays the one clicked last: the action list follows it.
/// </summary>
public partial class MainViewModel
{
    private MultiSelectionViewModel? _multiEditor;
    private int _batchDepth;
    private bool _syncPending;
    private bool _editorPending;

    /// <summary>The selected controls, in the device's reading order.</summary>
    public IReadOnlyList<ControlItemViewModel> SelectedControls => [.. ControlItems.Where(static item => item.IsSelected)];

    public bool HasMultiSelection => ControlItems.Count(static item => item.IsSelected) > 1;

    /// <summary>The editor on the right while several controls are selected (<see cref="Editor"/> is null then).</summary>
    public MultiSelectionViewModel? MultiEditor
    {
        get => _multiEditor;
        private set
        {
            if (SetProperty(ref _multiEditor, value))
            {
                OnPropertyChanged(nameof(HasEditor));
                OnPropertyChanged(nameof(ShowsProfile));
                OnPropertyChanged(nameof(ShowsPage));
            }
        }
    }

    // ---------------------------------------------------------------- selecting

    /// <summary>Whether a control is one of several selected ones, so what is done to it is done to all of them.</summary>
    public bool IsInMultiSelection(ControlItemViewModel control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.IsSelected && HasMultiSelection;
    }

    /// <summary>Adds a control to the selection, or takes it out (Ctrl+click). The last one stays selected.</summary>
    public void ToggleSelection(ControlItemViewModel control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var selected = SelectedControls.ToList();
        if (!selected.Remove(control))
        {
            selected.Add(control);
            SetSelection(selected, control);
        }
        else if (selected.Count > 0)
        {
            SetSelection(selected, SelectedControl == control ? selected[^1] : SelectedControl);
        }
    }

    /// <summary>Selects everything in the box between the control clicked last and this one (Shift+click).</summary>
    public void ExtendSelectionTo(ControlItemViewModel control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (SelectedControl is not { } anchor || !ControlItems.Contains(anchor))
        {
            SelectedControl = control;
            return;
        }

        var ids = LayoutTransfer.Between(ControlItems.Select(static item => item.Control), anchor.Control, control.Control).Select(static item => item.Id).ToHashSet();
        SetSelection([.. ControlItems.Where(item => item == anchor || item == control || ids.Contains(item.Id))], anchor);
    }

    /// <summary>Selects these controls (a rectangle dragged around them); <paramref name="add"/> keeps what was selected.</summary>
    public void SelectControls(IReadOnlyCollection<ControlItemViewModel> controls, bool add = false)
    {
        ArgumentNullException.ThrowIfNull(controls);
        var selected = ControlItems.Where(item => controls.Contains(item) || (add && item.IsSelected)).ToList();
        if (selected.Count > 0)
        {
            SetSelection(selected, SelectedControl is { } primary && selected.Contains(primary) ? primary : selected[0]);
        }
    }

    public void SelectAllControls() => SelectControls(ControlItems);

    /// <summary>Back to one selected control, the one clicked last (Esc, a click beside the controls). False when there weren't several.</summary>
    public bool ClearMultiSelection()
    {
        if (!HasMultiSelection)
        {
            return false;
        }

        SelectedControl = _selectedControl;
        return true;
    }

    /// <summary>Selects exactly these controls; <paramref name="primary"/> is the one the action list and a paste go by.</summary>
    private void SetSelection(IReadOnlyCollection<ControlItemViewModel> items, ControlItemViewModel? primary)
    {
        var changed = false;
        foreach (var item in ControlItems)
        {
            var selected = items.Contains(item);
            changed |= item.IsSelected != selected;
            item.IsSelected = selected;
        }

        var moved = !ReferenceEquals(_selectedControl, primary);
        if (!changed && !moved)
        {
            return;
        }

        if (moved)
        {
            _selectedControl = primary;
            OnPropertyChanged(nameof(SelectedControl));
            RefreshActionGroups();
            SyncSelectedAppearanceEditors();
        }

        OnPropertyChanged(nameof(HasMultiSelection));
        MarkLinkedControl();
        RebuildEditor();
        OnPropertyChanged(nameof(SelectedControlName));
        OnPropertyChanged(nameof(SelectedControlType));
        OnPropertyChanged(nameof(SelectedControlInputs));
        OnPropertyChanged(nameof(SelectedControlOutputs));
        RaiseSelectedAssignmentChanged();
    }

    private void SelectIds(IEnumerable<string> controlIds, string primaryId)
    {
        var ids = controlIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = ControlItems.Where(item => ids.Contains(item.Id)).ToList();
        if (items.Count > 0)
        {
            SetSelection(items, items.FirstOrDefault(item => string.Equals(item.Id, primaryId, StringComparison.OrdinalIgnoreCase)) ?? items[0]);
        }
    }

    // ---------------------------------------------------------------- the clipboard and Delete

    /// <summary>The selected controls that do something.</summary>
    private List<string> SelectedInUse() =>
        SelectedProfile is { } layout ? [.. SelectedControls.Where(item => layout.GetModel(item.Id) is not null).Select(static item => item.Id)] : [];

    /// <summary>How many of the selected controls do something (what Cut, Copy and Delete take).</summary>
    public int SelectedInUseCount => SelectedInUse().Count;

    /// <summary>Copies what the selected controls do (Ctrl+C).</summary>
    public void CopySelection()
    {
        if (!HasMultiSelection && SelectedControl is { } only)
        {
            CopyControl(only.Id);
        }
        else if (Clip(SelectedInUse(), cut: false))
        {
            StatusMessage = T($"Copied {ClipboardName}. Select where the first one goes (on any page or in a folder) and paste with Ctrl+V.");
        }
    }

    /// <summary>Marks the selected controls to move them elsewhere (Ctrl+X); the paste moves them.</summary>
    public void CutSelection()
    {
        if (!HasMultiSelection && SelectedControl is { } only)
        {
            CutControl(only.Id);
        }
        else if (Clip(SelectedInUse(), cut: true))
        {
            StatusMessage = T($"Cut {ClipboardName}. Select where the first one goes (on any page or in a folder) and paste with Ctrl+V; Esc cancels.");
        }
    }

    /// <summary>
    /// Pastes on the selection (Ctrl+V): several copied controls keep their shape from its first control on,
    /// one copied control goes on every selected control it fits.
    /// </summary>
    public void PasteToSelection()
    {
        if (_clipboard is not [var clip, ..] || SelectedControl is not { } primary)
        {
            return;
        }

        if (!HasMultiSelection)
        {
            PasteToControl(primary.Id);
        }
        else if (_clipboard.Count > 1)
        {
            PasteToControl((SelectedControls.FirstOrDefault(item => item.Type == clip.Control.Type) ?? primary).Id);
        }
        else
        {
            PasteOnAll(clip);
        }
    }

    /// <summary>One clip on every selected control it fits, as one undo step.</summary>
    private void PasteOnAll(BindingClip clip)
    {
        var selected = SelectedControls;
        var isSource = SelectedProfile is { } layout && clip.Source.DeviceId == SelectedDevice?.Id && clip.Source.ProfileId == layout.Id &&
            IsCutSourceOn(layout, clip);
        var targets = selected.Where(item => !(isSource && item.Id == clip.Source.ControlId)).ToList();
        var fitting = targets.Where(item => Resolve(clip.Binding)?.PrimaryAction.FitsControl(item.Control) == true).ToList();
        if (fitting.Count == 0)
        {
            Warn(T($"{clip.Name} doesn't fit on any of the selected controls."));
            return;
        }

        if (clip.Cut && targets.Count < selected.Count)
        {
            // Its own control is one of the targets: it stays there, and the others get copies.
            SetClipboard([clip with { Cut = false }]);
        }

        Batched(() => Grouped(T($"pasting {clip.Name} on {Count(fitting.Count)}"), () =>
        {
            foreach (var target in fitting)
            {
                PasteToControl(target.Id);
            }
        }));
        SelectControls(selected);
        StatusMessage = fitting.Count < targets.Count
            ? T($"Pasted {clip.Name} on {Count(fitting.Count)}; it doesn't fit on the other {targets.Count - fitting.Count}.")
            : T($"Pasted {clip.Name} on {Count(fitting.Count)}.");
    }

    /// <summary>Removes what the selected controls do (Delete).</summary>
    public void DeleteSelection()
    {
        if (SelectedProfile is { } layout)
        {
            RemoveFromLayout(layout, SelectedInUse());
        }
    }

    /// <summary>Removes the bindings of several controls of a layout as one step (also a drag dropped where there is no control).</summary>
    public void RemoveFromLayout(ProfileItemViewModel layout, IReadOnlyCollection<string> controlIds)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(controlIds);

        var models = controlIds.Select(layout.GetModel).OfType<ControlBinding>().ToList();
        if (models.Count < 2)
        {
            foreach (var model in models)
            {
                RemoveFromLayout(layout, model.ControlId);
            }

            return;
        }

        Batched(() =>
        {
            Grouped(T($"removing the actions from {Count(models.Count)}"), () =>
            {
                foreach (var model in models)
                {
                    SetOn(layout, model.ControlId, null);
                }
            });
            foreach (var model in models)
            {
                RemoveFolderIfUnused(FolderIdOf(model));
            }

            SyncProfilesToHost();
        });
        StatusMessage = layout == SelectedProfile
            ? T($"Removed the actions from {Count(models.Count)}.")
            : T($"Removed the actions from {Count(models.Count)} of {LayoutName(layout)}.");
        OfferUndo(T($"{models.Count} controls cleared"));
    }

    /// <summary>Several clips on a layout: the first one of the target's kind goes on <paramref name="target"/>, the others keep their places around it.</summary>
    private void PasteSeveral(IReadOnlyList<BindingClip> clips, ProfileItemViewModel layout, DeviceDefinition device, ControlItemViewModel target)
    {
        if (clips.FirstOrDefault(clip => clip.Control.Type == target.Type) is not { } first)
        {
            Warn(T($"{NameOf(clips)} don't fit on {target.DisplayName}. Select the same kind of control as you copied."));
            return;
        }

        // The shape only says something on the device it was copied from; elsewhere they go in reading order.
        var controls = ControlItems.Select(static item => item.Control).ToList();
        var sameDevice = first.Source.DeviceId == device.Id;
        var places = LayoutTransfer.PlanPlaces(controls, [.. clips.Select(static clip => clip.Control)], sameDevice ? first.Control : null, target.Control, flow: true);
        if (places is null)
        {
            Warn(T($"There's no room for {NameOf(clips)} from {target.DisplayName} on. Select an earlier one."));
            return;
        }

        var pastes = clips.Where(clip => places.ContainsKey(clip.Source.ControlId))
            .Select(clip => (Clip: clip, Target: places[clip.Source.ControlId], CutFrom: clip.Cut && FindLayout(clip.Source.ProfileId) is { } from && IsCutSourceOn(from, clip) ? from : null))
            .Where(paste => !(sameDevice && paste.Clip.Source.ProfileId == layout.Id && paste.Target == paste.Clip.Source.ControlId && IsCutSourceOn(layout, paste.Clip)))
            .ToList();
        if (pastes.Count == 0)
        {
            CancelCut();
            StatusMessage = T($"{NameOf(clips)} are already there. Select another control, page or folder to paste them.");
            return;
        }

        foreach (var (clip, place, _) in pastes)
        {
            if (!Fits(clip.Binding, place))
            {
                Warn(T($"{clip.Name} doesn't fit on {NameOfControl(place)}, so nothing was pasted."));
                return;
            }
        }

        // A cut Folder key takes its folder along, unless another key opens it too or it goes to another profile.
        var movedFolders = pastes
            .Where(paste => paste.Clip.Cut && FolderIdOf(paste.Clip.Binding) is { } id && FindFolder(id) is { } folder &&
                FolderUses(id) <= (paste.CutFrom is null ? 0 : 1) && folder.RootProfile == layout.RootProfile)
            .Select(paste => FolderIdOf(paste.Clip.Binding)!)
            .ToHashSet();
        if (movedFolders.Any(id => Nests(id, layout)))
        {
            Warn(T("A folder can't go inside itself."));
            return;
        }

        var replacedFolders = pastes.Select(paste => FolderIdOf(layout.GetModel(paste.Target))).ToList();
        var isCut = pastes.Any(static paste => paste.Clip.Cut);
        Batched(() =>
        {
            Grouped(isCut ? T($"moving {NameOf(clips)}") : T($"pasting {NameOf(clips)}"), () =>
            {
                TransferSettings([.. pastes.Select(paste => (paste.Clip.Source, new ControlSlot(device.Id, layout.Id, paste.Target), !paste.Clip.Cut))]);
                foreach (var (clip, _, cutFrom) in pastes)
                {
                    if (cutFrom is not null)
                    {
                        SetOn(cutFrom, clip.Source.ControlId, null);
                    }
                }

                foreach (var (clip, place, _) in pastes)
                {
                    var model = clip.Binding with { ControlId = place };
                    if (FolderIdOf(model) is { } folderId)
                    {
                        if (movedFolders.Contains(folderId))
                        {
                            Reparent(FindFolder(folderId)!, layout.Id);
                        }
                        else
                        {
                            model = CopyFolder(model, folderId, clip.Folder, layout);
                        }
                    }

                    ApplyBinding(place, model);
                }
            });

            if (isCut)
            {
                // Pasting again makes copies of what is here now.
                SetClipboard([.. clips.Select(clip => clip with
                {
                    Cut = false,
                    Source = places.TryGetValue(clip.Source.ControlId, out var place) ? new ControlSlot(device.Id, layout.Id, place) : clip.Source,
                })]);
            }

            foreach (var folderId in replacedFolders.Concat(isCut ? pastes.Select(static paste => FolderIdOf(paste.Clip.Binding)) : []))
            {
                RemoveFolderIfUnused(folderId);
            }
        });

        SelectIds(places.Values, target.Id);
        StatusMessage = T($"Pasted {NameOf(clips)} from {target.DisplayName} on.");
    }

    // ---------------------------------------------------------------- moving

    /// <summary>
    /// Moves (or copies) several controls' bindings so that <paramref name="grabbedId"/> lands on
    /// <paramref name="targetId"/> of the shown layout and the others keep their places around it. What
    /// was there moves to the places that come free. Nothing changes when they don't all fit.
    /// </summary>
    public void MoveSeveral(ProfileItemViewModel source, IReadOnlyCollection<string> controlIds, string grabbedId, string targetId, bool copy)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controlIds);
        if (SelectedProfile is not { } target ||
            !_controlsById.TryGetValue(grabbedId, out var grabbed) ||
            !_controlsById.TryGetValue(targetId, out var over))
        {
            return;
        }

        var moving = ControlItems.Where(item => controlIds.Contains(item.Id) && source.GetModel(item.Id) is not null).Select(static item => item.Control).ToList();
        var places = LayoutTransfer.PlanPlaces([.. ControlItems.Select(static item => item.Control)], moving, grabbed.Control, over.Control, flow: false);
        if (places is null)
        {
            Warn(grabbed.Type == over.Type
                ? T($"The {moving.Count} selected controls don't fit around {over.DisplayName}, so they stay where they were.")
                : T($"The selected controls don't fit on {over.DisplayName}, so they stay where they were."));
            return;
        }

        if (Relocate(source, target, places, copy))
        {
            SelectIds(places.Values, targetId);
        }
    }

    /// <summary>
    /// Moves (or copies) several controls' bindings to another page or folder: each onto the same control
    /// when it's free there, else the first free one of its kind. Nothing changes when they don't all fit.
    /// </summary>
    public void MoveToLayout(ProfileItemViewModel source, IReadOnlyCollection<string> controlIds, ProfileItemViewModel target, bool copy)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controlIds);
        ArgumentNullException.ThrowIfNull(target);
        if (source == target)
        {
            return;
        }

        var moving = ControlItems.Where(item => controlIds.Contains(item.Id) && source.GetModel(item.Id) is not null).ToList();
        var places = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = ControlItems.Where(item => target.GetModel(item.Id) is not null).Select(static item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The ones that can keep their own place first, so another doesn't take it.
        foreach (var item in moving.OrderBy(item => taken.Contains(item.Id)).ToList())
        {
            var model = source.GetModel(item.Id)!;
            var place = LayoutTransfer.FindPlace([.. ControlItems.Select(static control => control.Control)], item.Id, taken.Contains,
                control => control.Type == item.Type && Fits(model, control.Id));
            if (place is null)
            {
                var where = LayoutName(target);
                Warn(T($"{char.ToUpperInvariant(where[0])}{where[1..]} has no room for all {moving.Count} controls, so they stay where they were."));
                return;
            }

            taken.Add(place);
            places[item.Id] = place;
        }

        Relocate(source, target, places, copy);
    }

    /// <summary>Carries out a move or copy to the planned places; false (with a warning) when something doesn't fit.</summary>
    private bool Relocate(ProfileItemViewModel source, ProfileItemViewModel target, IReadOnlyDictionary<string, string> planned, bool copy)
    {
        if (SelectedDevice is not { } device)
        {
            return false;
        }

        // Controls of another kind than the dragged one stay put on their own layout.
        var places = planned.Where(place => source != target || !string.Equals(place.Key, place.Value, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(static place => place.Key, static place => place.Value, StringComparer.OrdinalIgnoreCase);
        if (places.Count == 0)
        {
            return false;
        }

        var moves = places.Select(place => (From: place.Key, To: place.Value, Model: source.GetModel(place.Key)!)).ToList();

        // What the places had, and where it goes: to a control that comes free (a copy replaces it).
        var pushed = moves
            .Where(move => target.GetModel(move.To) is not null && !(source == target && places.ContainsKey(move.To)))
            .Select(move => (From: move.To, To: source == target ? LayoutTransfer.VacatedFor(move.To, places) : move.From, Model: target.GetModel(move.To)!))
            .ToList();

        foreach (var (_, to, model) in copy ? moves : moves.Concat(pushed))
        {
            if (!Fits(model, to))
            {
                Warn(T($"{T(model.Action.ActionName)} doesn't fit on {NameOfControl(to)}, so everything stays where it was."));
                return false;
            }
        }

        if (!copy && (moves.Any(move => FolderIdOf(move.Model) is { } id && Nests(id, target)) || pushed.Any(move => FolderIdOf(move.Model) is { } id && Nests(id, source))))
        {
            Warn(T("A folder can't go inside itself."));
            return false;
        }

        ControlSlot On(ProfileItemViewModel layout, string controlId) => new(device.Id, layout.Id, controlId);
        var trees = moves.Select(move => FolderIdOf(move.Model)).OfType<string>().Distinct()
            .ToDictionary(static id => id, id => LayoutTransfer.TreeOf(id, source.RootProfile.ToModels()));
        var what = Count(moves.Count);
        var toLayout = source == target ? null : LayoutName(target);
        var description = (copy, toLayout) switch
        {
            (true, null) => T($"copying {what}"),
            (true, _) => T($"copying {what} to {toLayout}"),
            (false, null) => T($"moving {what}"),
            _ => T($"moving {what} to {toLayout}"),
        };
        Batched(() =>
        {
            Grouped(description, () =>
            {
                TransferSettings(
                [
                    .. moves.Select(move => (On(source, move.From), On(target, move.To), copy)),
                    .. copy ? [] : pushed.Select(move => (On(target, move.From), On(source, move.To), false)),
                ]);

                if (!copy)
                {
                    foreach (var move in moves)
                    {
                        SetOn(source, move.From, null);
                    }
                }

                foreach (var (_, to, model) in moves)
                {
                    var placed = model with { ControlId = to };
                    if (FolderIdOf(model) is { } folderId)
                    {
                        if (copy)
                        {
                            placed = CopyFolder(placed, folderId, trees[folderId], target);
                        }
                        else if (FindFolder(folderId) is { } folder)
                        {
                            Reparent(folder, target.Id);
                        }
                    }

                    SetOn(target, to, placed);
                }

                if (!copy)
                {
                    foreach (var (_, to, model) in pushed)
                    {
                        if (FolderIdOf(model) is { } folderId && FindFolder(folderId) is { } folder)
                        {
                            Reparent(folder, source.Id);
                        }

                        SetOn(source, to, model with { ControlId = to });
                    }
                }
            });

            if (copy)
            {
                foreach (var replaced in pushed)
                {
                    RemoveFolderIfUnused(FolderIdOf(replaced.Model));
                }
            }

            SyncProfilesToHost();
        });
        StatusMessage = (copy, toLayout) switch
        {
            (true, null) => T($"Copied {what}."),
            (true, _) => T($"Copied {what} to {toLayout}."),
            (false, null) => T($"Moved {what}."),
            _ => T($"Moved {what} to {toLayout}."),
        };
        return true;
    }

    /// <summary>The plugins' own settings of several controls at once, through spare slots so that places that overlap don't mix.</summary>
    private void TransferSettings(IReadOnlyList<(ControlSlot From, ControlSlot To, bool Copy)> transfers)
    {
        if (_pluginState is null)
        {
            return;
        }

        ControlSlot Spare(int index) => transfers[index].To with { ControlId = $"__move{index}__" };
        for (var index = 0; index < transfers.Count; index++)
        {
            _pluginState.TransferControlSettings(transfers[index].From, Spare(index), transfers[index].Copy);
        }

        for (var index = 0; index < transfers.Count; index++)
        {
            _pluginState.TransferControlSettings(Spare(index), transfers[index].To, copy: false);
        }
    }

    // ---------------------------------------------------------------- styling

    private MultiSelectionViewModel CreateMultiEditor(ProfileItemViewModel layout) =>
        new(this, [.. SelectedControls.Select(item => (item, layout.GetModel(item.Id)))]);

    /// <summary>Applies a look to several controls from the editor for several: one undo step, quick changes of the same field merge.</summary>
    internal void ApplyStyles(IReadOnlyList<(string ControlId, ControlBinding? Binding)> styled, string field)
    {
        if (styled.Count == 0)
        {
            return;
        }

        _applyingFromEditor = true;
        try
        {
            Batched(() => Grouped(T($"the look of {Count(styled.Count)}"), () =>
            {
                foreach (var (controlId, binding) in styled)
                {
                    ApplyBinding(controlId, binding);
                }
            }, $"{field}|{string.Join('|', styled.Select(static item => item.ControlId))}"));
        }
        finally
        {
            _applyingFromEditor = false;
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Several changes that reach the device, the file and the editor once, at the end.</summary>
    private void Batched(Action changes)
    {
        _batchDepth++;
        try
        {
            changes();
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0)
            {
                if (_syncPending)
                {
                    _syncPending = false;
                    SyncProfilesToHost();
                }

                if (_editorPending)
                {
                    _editorPending = false;
                    RebuildEditor();
                }
            }
        }
    }

    /// <summary>Whether a binding can go on a control (one whose plugin isn't loaded can: it only moves between controls of a kind).</summary>
    private bool Fits(ControlBinding model, string controlId) =>
        _controlsById.TryGetValue(controlId, out var control) && Resolve(model)?.PrimaryAction.FitsControl(control.Control) != false;

    internal string NameOfControl(string controlId) => _controlsById.TryGetValue(controlId, out var control) ? control.DisplayName : controlId;

    private static string Count(int controls) => Plural(controls, $"{controls} control", $"{controls} controls");
}
