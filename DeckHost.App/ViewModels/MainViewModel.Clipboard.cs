using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Cut, copy and paste of what a control does, and moving it to another page or folder (dragging a
/// control onto a page in the list, a Folder key, the folder's Back key or Back button). A copy carries
/// the binding with its settings, appearance and steps, the plugins' own settings, and for a Folder
/// key a copy of the folder; a cut Folder key takes its folder along to where it's pasted.
/// </summary>
public partial class MainViewModel
{
    private IReadOnlyList<BindingClip> _clipboard = [];
    private string _dropWarning = string.Empty;
    private Avalonia.Threading.DispatcherTimer? _warningTimer;

    /// <summary>How long a refused drop or paste is shown above the device.</summary>
    public static readonly TimeSpan WarningShownFor = TimeSpan.FromSeconds(6);

    /// <summary>Why the last drop or paste didn't happen (a full folder, a control it doesn't fit), shown for a few seconds; empty otherwise.</summary>
    public string DropWarning
    {
        get => _dropWarning;
        private set
        {
            if (SetProperty(ref _dropWarning, value))
            {
                OnPropertyChanged(nameof(HasDropWarning));
            }
        }
    }

    public bool HasDropWarning => DropWarning.Length > 0;

    /// <summary>A drop or paste was refused: the binding stays where it was, and the reason shows above the device.</summary>
    private void Warn(string message)
    {
        StatusMessage = message;
        DropWarning = message;
        if (_warningTimer is null)
        {
            _warningTimer = new Avalonia.Threading.DispatcherTimer { Interval = WarningShownFor };
            _warningTimer.Tick += (_, _) =>
            {
                _warningTimer.Stop();
                DropWarning = string.Empty;
            };
        }

        _warningTimer.Stop();
        _warningTimer.Start();
    }

    /// <summary>Something was cut or copied, so Paste can put it on a control.</summary>
    public bool CanPaste => _clipboard.Count > 0;

    /// <summary>What Paste would put on a control, for menus and tooltips.</summary>
    public string ClipboardName => NameOf(_clipboard);

    /// <summary>Copies what a control does (Ctrl+C, right-click → Copy).</summary>
    public void CopyControl(string controlId)
    {
        if (SelectedProfile?.GetBinding(controlId) is not null && Clip([controlId], cut: false))
        {
            StatusMessage = T($"Copied {ClipboardName}. Select a control (on any page or in a folder) and paste it with Ctrl+V or right-click → Paste.");
        }
    }

    /// <summary>
    /// Marks what a control does to move it elsewhere (Ctrl+X, right-click → Cut). Nothing changes yet:
    /// the control shows faded until the paste moves it (one undo step), and Esc or another cut or copy cancels it.
    /// </summary>
    public void CutControl(string controlId)
    {
        if (SelectedProfile?.GetBinding(controlId) is null || !Clip([controlId], cut: true))
        {
            return;
        }

        StatusMessage = T($"Cut {ClipboardName}. Select a control (on any page or in a folder) and paste it with Ctrl+V or right-click → Paste; Esc cancels.");
    }

    /// <summary>Whether something is cut and waits for a paste (its control shows faded).</summary>
    public bool HasPendingCut => _clipboard is [{ Cut: true }, ..];

    /// <summary>Forgets a cut that wasn't pasted (Esc): the control stays as it is. False when nothing was cut.</summary>
    public bool CancelCut()
    {
        if (!HasPendingCut)
        {
            return false;
        }

        var name = ClipboardName;
        SetClipboard([]);
        StatusMessage = T($"Cancelled cutting {name}.");
        return true;
    }

    /// <summary>Whether a control of a layout is the one a pending cut takes from (and still does what was cut).</summary>
    private bool IsCutSource(ProfileItemViewModel? layout, string controlId) =>
        layout is not null &&
        _clipboard.Any(clip => clip.Cut && clip.Source.ProfileId == layout.Id && clip.Source.ControlId == controlId && IsCutSourceOn(layout, clip));

    /// <summary>Replaces what is on the clipboard, and shows (or stops showing) what is cut.</summary>
    private void SetClipboard(IReadOnlyList<BindingClip> clips)
    {
        _clipboard = clips;
        OnPropertyChanged(nameof(CanPaste));
        OnPropertyChanged(nameof(ClipboardName));
        OnPropertyChanged(nameof(HasPendingCut));
        RefreshCutMarks();
    }

    private static string NameOf(IReadOnlyList<BindingClip> clips) => clips switch
    {
        [] => string.Empty,
        [var only] => only.Name,
        _ => $"{clips.Count} controls",
    };

    /// <summary>Fades the control a pending cut takes from, and only that one.</summary>
    private void RefreshCutMarks()
    {
        foreach (var item in ControlItems)
        {
            item.IsCut = IsCutSource(SelectedProfile, item.Id);
        }
    }

    /// <summary>Puts what was cut or copied on a control (Ctrl+V, right-click → Paste), replacing what it did.</summary>
    public void PasteToControl(string controlId)
    {
        if (_clipboard is not [var clip, ..] ||
            SelectedProfile is not { } layout ||
            SelectedDevice is not { } device ||
            !_controlsById.TryGetValue(controlId, out var target))
        {
            return;
        }

        if (_clipboard.Count > 1)
        {
            PasteSeveral(_clipboard, layout, device, target);
            return;
        }

        var model = clip.Binding with { ControlId = target.Id };
        if (Resolve(model) is not { } resolved)
        {
            Warn(T($"Can't paste {clip.Name}: its plugin isn't loaded."));
            return;
        }

        if (!resolved.PrimaryAction.FitsControl(target.Control))
        {
            Warn(T($"{clip.Name} doesn't fit on {target.DisplayName}."));
            return;
        }

        // A cut takes the binding off its control in the same step, if it's still there unchanged
        // (edited or removed since, the paste is a copy of what was cut).
        var cutFrom = clip.Cut && FindLayout(clip.Source.ProfileId) is { } from && IsCutSourceOn(from, clip) ? from : null;
        if (cutFrom == layout && clip.Source.ControlId == target.Id)
        {
            CancelCut();
            StatusMessage = T($"{clip.Name} stays on {target.DisplayName}.");
            return;
        }

        var folderId = FolderIdOf(clip.Binding);
        var moveFolder = clip.Cut && folderId is not null && FindFolder(folderId) is { } cutFolder &&
            FolderUses(folderId) <= (cutFrom is null ? 0 : 1) &&
            cutFolder.RootProfile == layout.RootProfile;
        if (moveFolder && Nests(folderId!, layout))
        {
            Warn(T("A folder can't go inside itself."));
            return;
        }

        var replacedFolder = FolderIdOf(layout.GetModel(target.Id));
        var here = new ControlSlot(device.Id, layout.Id, target.Id);
        Grouped(cutFrom is null ? T($"pasting {clip.Name}") : T($"moving {clip.Name}"), () =>
        {
            if (cutFrom is not null)
            {
                SetOn(cutFrom, clip.Source.ControlId, null);
            }

            if (folderId is not null)
            {
                if (moveFolder)
                {
                    Reparent(FindFolder(folderId)!, layout.Id);
                }
                else
                {
                    model = CopyFolder(model, folderId, clip.Folder, layout);
                }
            }

            // The first paste of a cut moves the plugins' settings; later pastes copy them from there.
            _pluginState?.TransferControlSettings(clip.Source, here, copy: !clip.Cut);
            ApplyBinding(target.Id, model);
        });

        if (replacedFolder != FolderIdOf(model))
        {
            RemoveFolderIfUnused(replacedFolder);
        }

        if (clip.Cut)
        {
            SetClipboard([clip with { Cut = false, Source = here }]);
            if (!moveFolder)
            {
                // Pasted as a copy (another profile): the cut folder itself isn't needed any more.
                RemoveFolderIfUnused(folderId);
            }
        }

        SelectControl(target.Control);
        StatusMessage = T($"Pasted {clip.Name} on {target.DisplayName}.");
    }

    /// <summary>Removes what a control does (Delete, right-click → Delete).</summary>
    public void DeleteControl(string controlId)
    {
        if (SelectedProfile?.GetModel(controlId) is not null)
        {
            RemoveAssignment(controlId);
        }
    }

    /// <summary>The layout a drop on this control sends a binding to: a Folder key's folder, or for a Back key the layout the folder is in.</summary>
    public ProfileItemViewModel? LayoutBehind(string controlId)
    {
        var model = SelectedProfile?.GetModel(controlId);
        if (FolderIdOf(model) is { } folderId)
        {
            return FindFolder(folderId);
        }

        return LayoutTransfer.IsFolderBack(model) ? FolderParent : null;
    }

    /// <summary>The layout the open folder hangs from (where its Back button goes), else null.</summary>
    public ProfileItemViewModel? FolderParent => SelectedProfile is { IsFolder: true, ParentLayout: { } parent } ? parent : null;

    /// <summary>Whether a control's binding can be dropped on another page or folder: it has a free control that fits.</summary>
    public bool CanMoveToLayout(string sourceControlId, ProfileItemViewModel? target) =>
        CanMoveToLayout(SelectedProfile, sourceControlId, target);

    /// <summary>The same for a control of any layout (a drag that started on another page or folder).</summary>
    public bool CanMoveToLayout(ProfileItemViewModel? source, string sourceControlId, ProfileItemViewModel? target) =>
        target is not null &&
        source is not null &&
        target != source &&
        source.GetBinding(sourceControlId) is { } binding &&
        PlaceOn(target, sourceControlId, binding.PrimaryAction) is not null;

    /// <summary>
    /// Moves (or with <paramref name="copy"/> copies) a control's binding to another page or folder:
    /// onto the same control when it's free there, else the first free one that fits. A moved Folder
    /// key takes its folder along; a copied one gets a copy of the folder.
    /// </summary>
    public void MoveToLayout(string sourceControlId, ProfileItemViewModel target, bool copy)
    {
        if (SelectedProfile is { } source)
        {
            MoveToLayout(source, sourceControlId, target, copy);
        }
    }

    /// <summary>The same for a control of any layout (a drag that started on another page or folder).</summary>
    public void MoveToLayout(ProfileItemViewModel source, string sourceControlId, ProfileItemViewModel target, bool copy)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (target == source || source.GetBinding(sourceControlId) is not { } binding)
        {
            return;
        }

        if (PlaceOn(target, sourceControlId, binding.PrimaryAction) is not { } placeId)
        {
            var kind = _controlsById.TryGetValue(sourceControlId, out var sourceItem) ? InSentence(sourceItem.TypeLabel) : T("control");
            var where = LayoutName(target);
            Warn(T($"{char.ToUpperInvariant(where[0])}{where[1..]} is full: there's no free {kind} for {binding.DisplayName}, so it stays where it was."));
            return;
        }

        MoveAcross(source, sourceControlId, target, placeId, copy);
    }

    /// <summary>Moves (or copies) controls to a page that is made for them and shown: a drop on New page in the list.</summary>
    public void MoveToNewPage(ProfileItemViewModel source, IReadOnlyList<string> controlIds, bool copy)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controlIds);
        if (!controlIds.Any(id => source.GetBinding(id) is not null) || AddPage(source.RootProfile) is not { } page)
        {
            return;
        }

        if (controlIds.Count == 1)
        {
            MoveToLayout(source, controlIds[0], page, copy);
        }
        else
        {
            MoveToLayout(source, controlIds, page, copy);
        }
    }

    /// <summary>
    /// A drag that started on another page or folder, dropped on a control of the shown layout (the
    /// drag opened it by hovering): the binding goes onto that control. When the control is taken the
    /// two swap places (with <paramref name="copy"/> the copy replaces it).
    /// </summary>
    public bool CanMoveFromLayout(ProfileItemViewModel? source, string sourceControlId, string targetControlId) =>
        source is not null &&
        SelectedProfile is { } target &&
        source != target &&
        source.GetBinding(sourceControlId) is { } binding &&
        _controlsById.TryGetValue(targetControlId, out var targetControl) &&
        binding.PrimaryAction.FitsControl(targetControl.Control);

    /// <inheritdoc cref="CanMoveFromLayout"/>
    public void MoveFromLayout(ProfileItemViewModel source, string sourceControlId, string targetControlId, bool copy)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (SelectedProfile is not { } target || source == target || source.GetBinding(sourceControlId) is not { } binding)
        {
            return;
        }

        if (!CanMoveFromLayout(source, sourceControlId, targetControlId))
        {
            var place = _controlsById.TryGetValue(targetControlId, out var item) ? item.DisplayName : targetControlId;
            Warn(T($"{binding.DisplayName} doesn't fit on {place}, so it stays where it was."));
            return;
        }

        MoveAcross(source, sourceControlId, target, targetControlId, copy);
    }

    /// <summary>Removes a control's binding from any layout (a drag from another page dropped where there is no control).</summary>
    public void RemoveFromLayout(ProfileItemViewModel layout, string controlId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (layout == SelectedProfile)
        {
            RemoveAssignment(controlId);
            return;
        }

        if (layout.GetModel(controlId) is not { } model)
        {
            return;
        }

        SetOn(layout, controlId, null);
        SyncProfilesToHost();
        RemoveFolderIfUnused(FolderIdOf(model));
        StatusMessage = T($"Removed {T(model.Action.ActionName)} from {LayoutName(layout)}.");
    }

    /// <summary>A page or folder of the edited device's profiles, by id.</summary>
    public ProfileItemViewModel? FindLayout(string? layoutId) =>
        layoutId is null ? null : AllLayouts.FirstOrDefault(layout => layout.Id == layoutId);

    /// <summary>
    /// Moves or copies a binding from one layout's control to another layout's control, swapping
    /// with what the target had when it's a move and that fits the source control.
    /// </summary>
    private void MoveAcross(ProfileItemViewModel source, string sourceControlId, ProfileItemViewModel target, string targetControlId, bool copy)
    {
        if (SelectedDevice is not { } device || source.GetBinding(sourceControlId) is not { } binding)
        {
            return;
        }

        var folderId = FolderIdOf(binding.Model);
        if (folderId is not null && !copy && Nests(folderId, target))
        {
            Warn(T("A folder can't go inside itself."));
            return;
        }

        var existing = target.GetBinding(targetControlId);
        var swap = !copy && existing is not null;
        if (swap && (!_controlsById.TryGetValue(sourceControlId, out var sourceControl) || !existing!.PrimaryAction.FitsControl(sourceControl.Control)))
        {
            Warn(T($"Can't swap: {existing!.DisplayName} doesn't fit where {binding.DisplayName} was. Remove it first, or hold Ctrl to copy over it."));
            return;
        }

        var existingFolder = FolderIdOf(existing?.Model);
        if (swap && existingFolder is not null && Nests(existingFolder, source))
        {
            Warn(T("A folder can't go inside itself."));
            return;
        }

        var model = binding.Model with { ControlId = targetControlId };
        var tree = folderId is null ? [] : LayoutTransfer.TreeOf(folderId, source.RootProfile.ToModels());
        var from = new ControlSlot(device.Id, source.Id, sourceControlId);
        var to = new ControlSlot(device.Id, target.Id, targetControlId);
        Grouped(copy ? T($"copying {binding.DisplayName} to {LayoutName(target)}") : T($"moving {binding.DisplayName} to {LayoutName(target)}"), () =>
        {
            if (folderId is not null)
            {
                if (copy)
                {
                    model = CopyFolder(model, folderId, tree, target);
                }
                else if (FindFolder(folderId) is { } folder)
                {
                    Reparent(folder, target.Id);
                }
            }

            if (swap)
            {
                // The plugins' settings of the two controls trade places through a spare slot.
                var spare = new ControlSlot(device.Id, target.Id, "__swap__");
                _pluginState?.TransferControlSettings(to, spare, copy: false);
                _pluginState?.TransferControlSettings(from, to, copy: false);
                _pluginState?.TransferControlSettings(spare, from, copy: false);
                if (existingFolder is not null && FindFolder(existingFolder) is { } other)
                {
                    Reparent(other, source.Id);
                }

                SetOn(target, targetControlId, model);
                SetOn(source, sourceControlId, existing!.Model with { ControlId = sourceControlId });
            }
            else
            {
                _pluginState?.TransferControlSettings(from, to, copy);
                SetOn(target, targetControlId, model);
                if (!copy)
                {
                    SetOn(source, sourceControlId, null);
                }
            }
        });

        if (copy && existingFolder is not null && existingFolder != FolderIdOf(model))
        {
            RemoveFolderIfUnused(existingFolder);
        }

        SyncProfilesToHost();
        var place = _controlsById.TryGetValue(targetControlId, out var placed) ? placed.DisplayName : targetControlId;
        StatusMessage = swap
            ? T($"Swapped {binding.DisplayName} with {existing!.DisplayName} on {place} of {LayoutName(target)}.")
            : copy ? T($"Copied {binding.DisplayName} to {place} on {LayoutName(target)}.")
            : T($"Moved {binding.DisplayName} to {place} on {LayoutName(target)}.");
        if (target == SelectedProfile && placed is not null)
        {
            SelectControl(placed.Control);
        }
    }

    /// <summary>Changes a binding on any layout as one recorded change (the shown one through <see cref="ApplyBinding"/>).</summary>
    private void SetOn(ProfileItemViewModel layout, string controlId, ControlBinding? model)
    {
        if (layout == SelectedProfile)
        {
            ApplyBinding(controlId, model);
            return;
        }

        RecordBindingChange(layout, controlId, model);
        PutOn(layout, controlId, model);
    }

    /// <summary>Puts what the controls do on the clipboard (the empty ones are left out); false when none does anything.</summary>
    private bool Clip(IReadOnlyCollection<string> controlIds, bool cut)
    {
        if (SelectedProfile is not { } layout || SelectedDevice is not { } device)
        {
            return false;
        }

        var clips = new List<BindingClip>();
        foreach (var item in ControlItems.Where(item => controlIds.Contains(item.Id)))
        {
            if (layout.GetModel(item.Id) is { } model)
            {
                clips.Add(new BindingClip(
                    new ControlSlot(device.Id, layout.Id, item.Id),
                    item.Control,
                    model,
                    FolderIdOf(model) is { } folderId ? LayoutTransfer.TreeOf(folderId, layout.RootProfile.ToModels()) : [],
                    cut,
                    NameOf(layout, model)));
            }
        }

        if (clips.Count == 0)
        {
            return false;
        }

        var previous = _clipboard;
        SetClipboard(clips);

        // A cut Folder key that was removed before it was pasted: its folder goes now.
        foreach (var clip in previous.Where(static clip => clip.Cut))
        {
            RemoveFolderIfUnused(FolderIdOf(clip.Binding), undoable: false);
        }

        return true;
    }

    /// <summary>What a binding is called in messages (its action's name when its plugin isn't loaded).</summary>
    private static string NameOf(ProfileItemViewModel layout, ControlBinding model) =>
        layout.GetBinding(model.ControlId)?.DisplayName ?? model.Action.ActionName;

    /// <summary>Where a binding goes on another layout (see <see cref="LayoutTransfer.FindPlace"/>).</summary>
    /// <remarks>Only controls of the same kind (a key goes onto a key), so a full folder is full and a key doesn't end up on a knob.</remarks>
    private string? PlaceOn(ProfileItemViewModel target, string preferredId, ActionItemViewModel action)
    {
        var kind = _controlsById.TryGetValue(preferredId, out var source) ? source.Control.Type : (ControlType?)null;
        return LayoutTransfer.FindPlace(
            [.. ControlItems.Select(static item => item.Control)],
            preferredId,
            id => target.GetModel(id) is not null,
            control => (kind is null || control.Type == kind) && action.FitsControl(control));
    }

    /// <summary>Adds a copy of a folder (with the folders inside it) under a layout and points the Folder key at it.</summary>
    private ControlBinding CopyFolder(ControlBinding model, string folderId, IReadOnlyList<DeviceProfile> tree, ProfileItemViewModel parent)
    {
        if (tree.Count == 0)
        {
            return model;
        }

        var root = parent.RootProfile;
        var (copies, ids) = LayoutTransfer.CopyTree(folderId, tree, parent.Id, () => NewLayoutId(root, "folder"));
        foreach (var (oldId, newId) in ids)
        {
            _pluginState?.CopyProfileSettings(oldId, newId);
        }

        foreach (var copy in copies)
        {
            var item = new ProfileItemViewModel(copy.Id, copy.Name, root.DeviceId, null, copy.Background, copy.OverridesBackground)
            {
                SoundAppLook = copy.SoundAppLook,
                ParentId = copy.ParentId,
                Kind = ProfileKinds.Folder,
                Owner = root,
            };
            foreach (var binding in copy.Bindings)
            {
                PutOn(item, binding.ControlId, binding);
            }

            root.Layouts.Add(item);
        }

        return LayoutTransfer.RepointFolder(model, ids);
    }

    private ProfileItemViewModel? FindFolder(string folderId) =>
        AllLayouts.FirstOrDefault(layout => layout.IsFolder && layout.Id == folderId);

    /// <summary>Whether some Folder key still opens the folder.</summary>
    private bool IsFolderUsed(string folderId) => FolderUses(folderId) > 0;

    /// <summary>How many Folder keys open the folder.</summary>
    private int FolderUses(string folderId) =>
        AllLayouts.Sum(layout => layout.ToModel().Bindings.Count(binding => FolderIdOf(binding) == folderId));

    private bool IsCutSourceOn(ProfileItemViewModel layout, BindingClip clip) =>
        clip.Source.DeviceId == SelectedDevice?.Id && Equals(layout.GetModel(clip.Source.ControlId), clip.Binding);

    /// <summary>Whether a layout is the folder or inside it (a folder can't be moved there).</summary>
    private bool Nests(string folderId, ProfileItemViewModel layout) =>
        LayoutTransfer.Subtree(folderId, layout.RootProfile.ToModels()).Contains(layout.Id);

    /// <summary>Removes a folder no key opens any more, unless it waits on the clipboard (cut, not pasted yet).</summary>
    /// <param name="undoable">Whether undoing the last step brings the folder back (the step removed its key).</param>
    private void RemoveFolderIfUnused(string? folderId, bool undoable = true)
    {
        if (folderId is null || IsFolderUsed(folderId) ||
            _clipboard.Any(clip => clip.Cut && FolderIdOf(clip.Binding) == folderId) ||
            FindFolder(folderId) is not { } folder)
        {
            return;
        }

        var removed = RemoveLayoutTree(folder);
        if (undoable)
        {
            RecordRemovedLayouts(removed);
        }

        SyncProfilesToHost();
    }

    private static string LayoutName(ProfileItemViewModel layout) =>
        layout.IsFolder ? T($"the {layout.Name} folder") : layout.PageTitle;

    /// <summary>
    /// What was cut or copied: the binding as it was, where it came from (for the plugins'
    /// settings), and for a Folder key the folder's layouts as they were.
    /// </summary>
    private sealed record BindingClip(ControlSlot Source, PhysicalControl Control, ControlBinding Binding, IReadOnlyList<DeviceProfile> Folder, bool Cut, string Name);
}
