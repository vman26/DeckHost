using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Cut, copy and paste of what a control does, and moving it to another page or folder (dragging a
/// control onto a page button, a Folder key, the folder's Back key or Back button). A copy carries
/// the binding with its settings, appearance and steps, the plugins' own settings, and for a Folder
/// key a copy of the folder; a cut Folder key takes its folder along to where it's pasted.
/// </summary>
public partial class MainViewModel
{
    private BindingClip? _clipboard;

    /// <summary>Something was cut or copied, so Paste can put it on a control.</summary>
    public bool CanPaste => _clipboard is not null;

    /// <summary>What Paste would put on a control, for menus and tooltips.</summary>
    public string ClipboardName => _clipboard is null ? string.Empty : _clipboard.Name;

    /// <summary>Copies what a control does (Ctrl+C, right-click → Copy).</summary>
    public void CopyControl(string controlId)
    {
        if (Clip(controlId, cut: false) is { } binding)
        {
            StatusMessage = $"Copied {binding.DisplayName}. Select a control (on any page or in a folder) and paste it with Ctrl+V or right-click → Paste.";
        }
    }

    /// <summary>Takes what a control does off it to paste it elsewhere (Ctrl+X, right-click → Cut). A Folder key keeps its folder until it's pasted.</summary>
    public void CutControl(string controlId)
    {
        if (Clip(controlId, cut: true) is not { } binding)
        {
            return;
        }

        Grouped($"cutting {binding.DisplayName}", () => ApplyBinding(controlId, null));
        StatusMessage = $"Cut {binding.DisplayName}. Select a control (on any page or in a folder) and paste it with Ctrl+V or right-click → Paste.";
    }

    /// <summary>Puts what was cut or copied on a control (Ctrl+V, right-click → Paste), replacing what it did.</summary>
    public void PasteToControl(string controlId)
    {
        if (_clipboard is not { } clip ||
            SelectedProfile is not { } layout ||
            SelectedDevice is not { } device ||
            !_controlsById.TryGetValue(controlId, out var target))
        {
            return;
        }

        var model = clip.Binding with { ControlId = target.Id };
        if (Resolve(model) is not { } resolved)
        {
            StatusMessage = $"Can't paste {clip.Name}: its plugin isn't loaded.";
            return;
        }

        if (!resolved.PrimaryAction.FitsControl(target.Control))
        {
            StatusMessage = $"{clip.Name} doesn't fit on {target.DisplayName}.";
            return;
        }

        var folderId = FolderIdOf(clip.Binding);
        var moveFolder = clip.Cut && folderId is not null && FindFolder(folderId) is { } cutFolder && !IsFolderUsed(folderId) &&
            cutFolder.RootProfile == layout.RootProfile;
        if (moveFolder && Nests(folderId!, layout))
        {
            StatusMessage = "A folder can't go inside itself.";
            return;
        }

        var replacedFolder = FolderIdOf(layout.GetModel(target.Id));
        var here = new ControlSlot(device.Id, layout.Id, target.Id);
        Grouped($"pasting {clip.Name}", () =>
        {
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
            _clipboard = clip with { Cut = false, Source = here };
            if (!moveFolder)
            {
                // Pasted as a copy (another profile): the cut folder itself isn't needed any more.
                RemoveFolderIfUnused(folderId);
            }
        }

        SelectControl(target.Control);
        StatusMessage = $"Pasted {clip.Name} on {target.DisplayName}.";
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
        target is not null &&
        SelectedProfile is { } source &&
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
        ArgumentNullException.ThrowIfNull(target);
        if (SelectedProfile is not { } source || SelectedDevice is not { } device || target == source ||
            source.GetBinding(sourceControlId) is not { } binding)
        {
            return;
        }

        if (PlaceOn(target, sourceControlId, binding.PrimaryAction) is not { } placeId)
        {
            StatusMessage = $"There's no free control for {binding.DisplayName} on {LayoutName(target)}.";
            return;
        }

        var folderId = FolderIdOf(binding.Model);
        if (folderId is not null && !copy && Nests(folderId, target))
        {
            StatusMessage = "A folder can't go inside itself.";
            return;
        }

        var model = binding.Model with { ControlId = placeId };
        var tree = folderId is null ? [] : LayoutTransfer.TreeOf(folderId, source.RootProfile.ToModels());
        Grouped(copy ? $"copying {binding.DisplayName} to {LayoutName(target)}" : $"moving {binding.DisplayName} to {LayoutName(target)}", () =>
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

            _pluginState?.TransferControlSettings(new ControlSlot(device.Id, source.Id, sourceControlId), new ControlSlot(device.Id, target.Id, placeId), copy);
            RecordBindingChange(target, placeId, model);
            PutOn(target, placeId, model);
            if (!copy)
            {
                ApplyBinding(sourceControlId, null);
            }
        });

        SyncProfilesToHost();
        var place = _controlsById.TryGetValue(placeId, out var placed) ? placed.DisplayName : placeId;
        StatusMessage = $"{(copy ? "Copied" : "Moved")} {binding.DisplayName} to {place} on {LayoutName(target)}.";
    }

    /// <summary>Copies a control's binding to the clipboard; null when the control has none.</summary>
    private ControlBindingViewModel? Clip(string controlId, bool cut)
    {
        if (SelectedProfile is not { } layout || SelectedDevice is not { } device || layout.GetBinding(controlId) is not { } binding)
        {
            return null;
        }

        var previous = _clipboard;
        var folderId = FolderIdOf(binding.Model);
        _clipboard = new BindingClip(
            new ControlSlot(device.Id, layout.Id, binding.ControlId),
            binding.Model,
            folderId is null ? [] : LayoutTransfer.TreeOf(folderId, layout.RootProfile.ToModels()),
            cut,
            binding.DisplayName);

        // A cut Folder key that was never pasted: its folder goes now.
        if (previous is { Cut: true })
        {
            RemoveFolderIfUnused(FolderIdOf(previous.Binding));
        }

        OnPropertyChanged(nameof(CanPaste));
        OnPropertyChanged(nameof(ClipboardName));
        return binding;
    }

    /// <summary>Where a binding goes on another layout (see <see cref="LayoutTransfer.FindPlace"/>).</summary>
    private string? PlaceOn(ProfileItemViewModel target, string preferredId, ActionItemViewModel action) =>
        LayoutTransfer.FindPlace(
            [.. ControlItems.Select(static item => item.Control)],
            preferredId,
            id => target.GetModel(id) is not null,
            action.FitsControl);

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
    private bool IsFolderUsed(string folderId) =>
        AllLayouts.Any(layout => layout.ToModel().Bindings.Any(binding => FolderIdOf(binding) == folderId));

    /// <summary>Whether a layout is the folder or inside it (a folder can't be moved there).</summary>
    private bool Nests(string folderId, ProfileItemViewModel layout) =>
        LayoutTransfer.Subtree(folderId, layout.RootProfile.ToModels()).Contains(layout.Id);

    /// <summary>Removes a folder no key opens any more, unless it waits on the clipboard (cut, not pasted yet).</summary>
    private void RemoveFolderIfUnused(string? folderId)
    {
        if (folderId is null || IsFolderUsed(folderId) ||
            (_clipboard is { Cut: true } clip && FolderIdOf(clip.Binding) == folderId) ||
            FindFolder(folderId) is not { } folder)
        {
            return;
        }

        RemoveLayoutTree(folder);
        SyncProfilesToHost();
    }

    private static string LayoutName(ProfileItemViewModel layout) =>
        layout.IsFolder ? $"the {layout.Name} folder" : PageName(layout);

    /// <summary>
    /// What was cut or copied: the binding as it was, where it came from (for the plugins'
    /// settings), and for a Folder key the folder's layouts as they were.
    /// </summary>
    private sealed record BindingClip(ControlSlot Source, ControlBinding Binding, IReadOnlyList<DeviceProfile> Folder, bool Cut, string Name);
}
