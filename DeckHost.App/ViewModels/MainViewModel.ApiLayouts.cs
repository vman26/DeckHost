using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using DeckHost.Core.Plugins;
using DeckHost.Core.Profiles;
using DeckHost.Core.Workflows;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The local API's larger changes: layouts as a whole, moving what a control does, parts of a workflow, undo and
/// backups. They work for every device, not only the one being edited.
/// </summary>
public partial class MainViewModel
{
    // ---------------------------------------------------------------- layouts

    public async Task<ApiLayout> ChangeLayoutAsync(string layoutId, ApiLayoutChange change)
    {
        var changed = await RenameAndPlaceAsync(layoutId, change).ConfigureAwait(false);
        var shown = await _deviceHostService.GetShownLayoutsAsync().ConfigureAwait(false);
        return changed with { Shown = shown.GetValueOrDefault(changed.Device) == changed.Id };
    }

    private Task<ApiLayout> RenameAndPlaceAsync(string layoutId, ApiLayoutChange change) => OnUi(() =>
    {
        ArgumentNullException.ThrowIfNull(change);
        var layout = LayoutForApi(layoutId);
        if (change.Name is null && change.Position is null)
        {
            throw new ApiException(400, "Give a 'name', a 'position' or both.");
        }

        // Both are checked before either is done.
        var name = change.Name is null ? null : NameForApi(change.Name);
        if (name is not null && layout.IsRoot && ProfilesOf(layout.DeviceId).Any(other => other != layout && string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ApiException(409, $"There is already a profile called '{name}' on this device.");
        }

        var positionBefore = PositionOf(layout);
        if (change.Position is { } wanted)
        {
            CheckPosition(layout, wanted);
        }

        if (name is not null)
        {
            var nameBefore = layout.Name;
            Rename(layout, name);
            _changeLog?.AddOther(() => EveryLayout.Contains(layout) && layout.Name == name && Done(() => Rename(layout, nameBefore)));
        }

        if (change.Position is { } position)
        {
            Reposition(layout, position);
            _changeLog?.AddOther(() => EveryLayout.Contains(layout) && PositionOf(layout) == position && Done(() => Reposition(layout, positionBefore)));
        }

        RefreshPageTabs();
        OnPropertyChanged(nameof(SelectedRootProfile));
        NotifyProfilesEdited();
        StatusMessage = $"{ApiActor} changed {layout.Name}.";
        return DescribeLayout(layout, shown: false, withControls: false);
    });

    private static bool Done(Action work)
    {
        work();
        return true;
    }

    /// <summary>A device's profiles, in their order.</summary>
    private List<ProfileItemViewModel> ProfilesOf(string deviceId) =>
        [.. EveryLayout.Where(layout => layout.IsRoot && SameId(layout.DeviceId, deviceId))];

    private void Rename(ProfileItemViewModel layout, string name)
    {
        if (layout.IsFolder)
        {
            // A folder's name is on the keys that open it.
            foreach (var (on, key) in KeysOpening(layout))
            {
                var binding = on.GetModel(key)!;
                PutOnShown(on, key, binding with { Action = binding.Action with { Settings = binding.Action.EffectiveSettings.With(SystemPlugins.FolderAction.NameKey, name) } });
            }
        }

        layout.Name = name;
        if (layout.Kind == ProfileKinds.Page)
        {
            layout.PageName = name == T($"Page {layout.PageNumber}") ? null : name;
        }
    }

    /// <summary>Changes a binding, on the canvas too when its layout is shown.</summary>
    private void PutOnShown(ProfileItemViewModel layout, string controlId, ControlBinding? binding)
    {
        if (ReferenceEquals(layout, SelectedProfile))
        {
            ApplyBinding(controlId, binding);
        }
        else
        {
            PutOn(layout, controlId, binding);
        }
    }

    private static List<(ProfileItemViewModel Layout, string Control)> KeysOpening(ProfileItemViewModel folder) =>
        [.. folder.RootProfile.AllLayouts.SelectMany(layout => layout.ToModel().Bindings
            .Where(binding => FolderIdOf(binding) == folder.Id)
            .Select(binding => (layout, binding.ControlId)))];

    /// <summary>From 1: among the device's profiles, or the page number. 0 for a folder.</summary>
    private int PositionOf(ProfileItemViewModel layout) =>
        layout.IsRoot ? ProfilesOf(layout.DeviceId).IndexOf(layout) + 1
        : layout.IsFolder ? 0
        : layout.RootProfile.PageLayouts.ToList().IndexOf(layout) + 1;

    private void CheckPosition(ProfileItemViewModel layout, int position)
    {
        if (layout.IsFolder)
        {
            throw new ApiException(400, "A folder has no place of its own: it is where its key is.");
        }

        var (first, last) = layout.IsRoot ? (1, ProfilesOf(layout.DeviceId).Count) : (2, layout.RootProfile.PageLayouts.Count);
        if (position < first || position > last)
        {
            throw new ApiException(400, layout.IsRoot
                ? $"'position' goes from 1 to {last}."
                : $"'position' of this page goes from 2 to {last}: page 1 is the profile itself.");
        }
    }

    private void Reposition(ProfileItemViewModel layout, int position)
    {
        if (!layout.IsRoot)
        {
            var layouts = layout.RootProfile.Layouts;
            var there = layout.RootProfile.PageLayouts[position - 1];
            layouts.Move(layouts.IndexOf(layout), layouts.IndexOf(there));
        }
        else if (Profiles.Contains(layout))
        {
            Profiles.Move(Profiles.IndexOf(layout), position - 1);
        }
        else
        {
            var there = _otherDeviceProfiles.IndexOf(ProfilesOf(layout.DeviceId)[position - 1]);
            _otherDeviceProfiles.Remove(layout);
            _otherDeviceProfiles.Insert(there, layout);
        }
    }

    public Task<ApiLayout> CopyLayoutAsync(string layoutId, string? name) => OnUi(() =>
    {
        var source = LayoutForApi(layoutId);
        if (source.IsFolder)
        {
            throw new ApiException(400, "A folder belongs to the key that opens it. Copy that key in DeckHost's editor, or copy the page it is on.");
        }

        var root = source.RootProfile;
        var tree = LayoutTransfer.TreeOf(source.Id, root.ToModels());
        if (source.IsRoot)
        {
            // A second page is no child of the first, but it belongs to the profile.
            tree = [.. root.ToModels()];
        }

        var wanted = string.IsNullOrWhiteSpace(name) ? source.Name : NameForApi(name);
        var id = source.IsRoot ? $"profile.{Guid.NewGuid():N}"[..20] : null;
        var (copies, ids) = LayoutTransfer.CopyTree(source.Id, tree, root.Id, () => id is not null ? $"{id}.{Guid.NewGuid():N}"[..Math.Min(80, id.Length + 33)] : NewLayoutId(root, "copy"));
        var made = new List<ProfileItemViewModel>();
        foreach (var layout in copies.OrderBy(layout => layout.Id != ids[source.Id]))
        {
            var isTop = layout.Id == ids[source.Id];
            var copy = new ProfileItemViewModel(
                layout.Id,
                isTop ? source.IsRoot ? FreeName(wanted, source.DeviceId) : wanted : layout.Name,
                layout.DeviceId,
                layout.AutoSwitchApps,
                layout.Background,
                layout.OverridesBackground)
            {
                SoundAppLook = layout.SoundAppLook,
                ParentId = isTop && source.IsRoot ? null : layout.ParentId,
                Kind = layout.Kind,
                PageName = isTop && !source.IsRoot && !string.IsNullOrWhiteSpace(name) ? wanted : layout.PageName,
                Owner = source.IsRoot ? isTop ? null : made[0] : root,
            };
            foreach (var binding in layout.Bindings)
            {
                PutOn(copy, binding.ControlId, binding);
            }

            made.Add(copy);
        }

        foreach (var (from, to) in ids)
        {
            _pluginState?.CopyProfileSettings(from, to);
        }

        var top = made[0];
        if (!source.IsRoot)
        {
            made.ForEach(root.Layouts.Add);
        }
        else
        {
            made.Skip(1).ToList().ForEach(top.Layouts.Add);
            if (Profiles.Contains(source))
            {
                Profiles.Add(top);
            }
            else
            {
                _otherDeviceProfiles.Add(top);
            }
        }

        RefreshPageTabs();
        NotifyProfilesEdited();
        StatusMessage = $"{ApiActor} copied {source.Name} as {top.Name}.";
        var asMade = PrintOf(top);
        _changeLog?.AddOther(() => EveryLayout.Contains(top) && PrintOf(top) == asMade && Done(() => RemoveForApi(top)));
        return DescribeLayout(top, shown: false, withControls: false);
    });

    private string FreeName(string name, string deviceId)
    {
        var taken = ProfilesOf(deviceId).Select(static profile => profile.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Enumerable.Range(1, taken.Count + 1).Select(number => number == 1 ? name : $"{name} {number}").First(candidate => !taken.Contains(candidate));
    }

    /// <summary>Everything on a layout and under it, to see whether it was changed since.</summary>
    private static string PrintOf(ProfileItemViewModel layout) =>
        JsonSerializer.Serialize(layout.IsRoot ? layout.ToModels() : LayoutTransfer.TreeOf(layout.Id, layout.RootProfile.ToModels()));

    public Task<ApiLayout> DeleteLayoutAsync(string layoutId) => OnUi(() =>
    {
        var layout = LayoutForApi(layoutId);
        if (layout.IsRoot && ProfilesOf(layout.DeviceId).Count == 1)
        {
            throw new ApiException(409, "A device keeps at least one profile. Make another one first, or clear this one's controls.");
        }

        var backup = BackUpForApi();
        var described = DescribeLayout(layout, shown: false, withControls: true);
        RemoveForApi(layout);
        StatusMessage = backup is null ? $"{ApiActor} deleted {layout.Name}." : $"{ApiActor} deleted {layout.Name}. The backup from before is under More, Default background and backups.";
        return described;
    });

    private void RemoveForApi(ProfileItemViewModel layout)
    {
        // The keys that open a deleted folder would open nothing.
        foreach (var (on, key) in layout.IsFolder ? KeysOpening(layout) : [])
        {
            PutOnShown(on, key, null);
        }

        if (layout.IsRoot && Profiles.Contains(layout))
        {
            if (SelectedProfile?.RootProfile == layout)
            {
                // From one of its pages or folders the editor couldn't go on to another profile.
                SelectedProfile = layout;
            }

            DeleteProfile(layout);
        }
        else if (layout.IsRoot)
        {
            _otherDeviceProfiles.Remove(layout);
        }
        else
        {
            var parent = layout.IsFolder ? layout.ParentLayout : null;
            var root = layout.RootProfile;
            RemoveLayoutTree(layout);
            if (SelectedProfile is { } shown && shown.RootProfile == root && !root.AllLayouts.Contains(shown))
            {
                SelectedProfile = parent is not null && root.AllLayouts.Contains(parent) ? parent : root;
            }
        }

        // The history may have steps for controls that are gone.
        ClearUndo();
        RefreshPageTabs();
        NotifyProfilesEdited();
    }

    // ---------------------------------------------------------------- moving what a control does

    public Task<ApiMoveResult> MoveControlAsync(string layoutId, string controlId, ApiMove move) => OnUi(() =>
    {
        ArgumentNullException.ThrowIfNull(move);
        var from = LayoutForApi(layoutId);
        var to = string.IsNullOrWhiteSpace(move.Layout) ? from : LayoutForApi(move.Layout);
        var source = ControlForApi(from, controlId);
        var target = ControlForApi(to, string.IsNullOrWhiteSpace(move.Control) ? source.Id : move.Control);
        if (from == to && source.Id == target.Id)
        {
            throw new ApiException(400, "That is the same control. Give another 'control', another 'layout' or both.");
        }

        var moved = from.GetModel(source.Id) ?? throw new ApiException(404, $"'{source.Id}' on '{from.Name}' does nothing.");
        var there = to.GetModel(target.Id);
        if (move.Copy || from != to)
        {
            // Its folder would have to be copied or hung somewhere else.
            MustNotHoldFolder(moved, source);
            MustNotHoldFolder(there, target);
        }

        if (move.Copy && there is not null && !move.Replace)
        {
            throw new ApiException(409, $"'{target.Id}' already has {there.Action.ActionName}. Send 'replace': true to copy over it.");
        }

        MustFit(moved, source, target);
        var swap = !move.Copy && there is not null;
        if (swap)
        {
            MustFit(there!, target, source);
        }

        var sourceSlot = new ControlSlot(from.DeviceId, from.Id, source.Id);
        var targetSlot = new ControlSlot(to.DeviceId, to.Id, target.Id);
        Grouped(move.Copy ? T("the copy") : T("the move"), () =>
        {
            if (swap)
            {
                // The plugins' settings of the two controls trade places through a spare slot.
                var spare = new ControlSlot(to.DeviceId, to.Id, "__swap__");
                _pluginState?.TransferControlSettings(targetSlot, spare, copy: false);
                _pluginState?.TransferControlSettings(sourceSlot, targetSlot, copy: false);
                _pluginState?.TransferControlSettings(spare, sourceSlot, copy: false);
            }
            else
            {
                // The source keeps them, so that taking the move back finds them.
                _pluginState?.TransferControlSettings(sourceSlot, targetSlot, copy: true);
            }

            ChangeFromApi(to, target, moved with { ControlId = target.Id });
            if (!move.Copy)
            {
                ChangeFromApi(from, source, swap ? there! with { ControlId = source.Id } : null);
            }
        });
        StatusMessage = $"{ApiActor} {(swap ? "swapped" : move.Copy ? "copied" : "moved")} {source.DisplayName}{(swap ? " and " : " to ")}{target.DisplayName}{Where(to)}.";
        return new ApiMoveResult(
            from.GetModel(source.Id) is { } now ? DescribeBinding(now, from) : null,
            DescribeBinding(to.GetModel(target.Id)!, to),
            swap);
    });

    private void MustFit(ControlBinding binding, PhysicalControl source, PhysicalControl target)
    {
        var fits = _actionsByKey.TryGetValue(EditorActionIds.Key(binding.Action.PluginId, binding.Action.ActionId), out var action)
            ? action.FitsControl(target)
            : source.Type == target.Type;
        if (!fits)
        {
            throw new ApiException(400, $"{binding.Action.ActionName} doesn't fit on '{target.Id}'.");
        }
    }

    // ---------------------------------------------------------------- parts of a workflow

    public Task<ApiChangeResult> EditWorkflowAsync(string layoutId, string controlId, ApiWorkflowEdit edit) => OnUi(() =>
    {
        ArgumentNullException.ThrowIfNull(edit);
        var layout = LayoutForApi(layoutId);
        var control = ControlForApi(layout, controlId);
        if (layout.GetModel(control.Id) is not { ActionKind: ProfileActionKind.Workflow, Workflow: { } before } binding)
        {
            throw new ApiException(409, $"'{control.Id}' on '{layout.Name}' has no workflow. Send a whole one with PUT /api/v1/layouts/<id>/controls/<id>.");
        }

        var after = Edited(before, edit, out var note);
        var changed = binding with { Workflow = after };
        ChangeFromApi(layout, control, changed);
        StatusMessage = $"{ApiActor} changed the workflow of {control.DisplayName}{Where(layout)}.";
        return new ApiChangeResult(DescribeBinding(changed, layout), null) { Note = note };
    });

    private Workflow Edited(Workflow before, ApiWorkflowEdit edit, out string? note)
    {
        var removed = (edit.RemoveNodes ?? []).ToHashSet(StringComparer.Ordinal);
        if (removed.FirstOrDefault(id => before.Find(id) is null) is { } unknown)
        {
            throw new ApiException(404, $"The workflow has no node '{unknown}'. Nodes: {string.Join(", ", before.Nodes.Select(static node => node.Id))}.");
        }

        var nodes = before.Nodes.Where(node => !removed.Contains(node.Id)).ToList();
        var added = new List<string>();
        foreach (var given in edit.Nodes ?? [])
        {
            if (string.IsNullOrWhiteSpace(given.Id))
            {
                throw new ApiException(400, "Every node needs an 'id': an existing one to change it, a new one to add it.");
            }

            var index = nodes.FindIndex(node => node.Id == given.Id.Trim());
            if (index < 0)
            {
                nodes.Add(ToNode(given, given.Id.Trim(), null));
                added.Add(given.Id.Trim());
                continue;
            }

            var old = nodes[index];
            if (given.Kind is { Length: > 0 } kind && kind.Trim() != old.Kind)
            {
                throw new ApiException(400, $"Node '{old.Id}' is a {old.Kind} node. Remove it and add another one with a new id to change its kind.");
            }

            // Only what is given changes. The action stays when none is given, also one whose plugin isn't loaded.
            var settings = new ActionSettings(old.EffectiveSettings);
            foreach (var (key, value) in given.Settings ?? new Dictionary<string, string>())
            {
                CheckNodeSetting(old.Id, old.Kind, key, value);
                settings = settings.With(key, value);
            }

            var action = given.Action is null && given.ActionSettings is null ? old.Action
                : ToNode(given with { Kind = old.Kind, Settings = null, Action = given.Action ?? KeyOf(old.Action) }, old.Id, before).Action;
            nodes[index] = old with
            {
                Settings = settings.Any() ? settings : null,
                Action = action,
                Title = given.Title is null ? old.Title : given.Title.Trim() is { Length: > 0 } title ? title : null,
            };
        }

        if (!nodes.Any(static node => node.Kind == WorkflowNodeKinds.Trigger))
        {
            throw new ApiException(400, "A workflow keeps at least one trigger node.");
        }

        var links = before.Links.Where(link => !removed.Contains(link.From) && !removed.Contains(link.To)).ToList();
        foreach (var link in (edit.RemoveLinks ?? []).Select(ToLink))
        {
            if (!links.Remove(link))
            {
                throw new ApiException(404, $"There is no link {link.From}.{link.Port} → {link.To}.");
            }
        }

        links.AddRange((edit.Links ?? []).Select(ToLink).Where(link => !links.Contains(link)));
        nodes = Placed(nodes, links, added);
        return Checked(before with { Nodes = nodes, Links = links, WhileRunning = WhileRunningFor(edit.WhileRunning, before) }, out note);
    }

    private static string? KeyOf(ActionReference? action) => action is null ? null : EditorActionIds.Key(action.PluginId, action.ActionId);

    /// <summary>New nodes go to the right of the one that leads to them, on a free spot, so the user's own arrangement stays.</summary>
    private static List<WorkflowNode> Placed(List<WorkflowNode> nodes, List<WorkflowLink> links, List<string> added)
    {
        var placed = nodes.Where(node => !added.Contains(node.Id)).ToList();
        foreach (var id in added)
        {
            var node = nodes.First(candidate => candidate.Id == id);
            var from = links.Where(link => link.To == id).Select(link => placed.FirstOrDefault(other => other.Id == link.From)).FirstOrDefault(static other => other is not null);
            var x = from is null ? WorkflowConverter.Left : from.X + WorkflowConverter.ColumnWidth;
            var y = from?.Y ?? WorkflowConverter.Top;
            while (placed.Any(other => Math.Abs(other.X - x) < WorkflowConverter.ColumnWidth * 0.8 && Math.Abs(other.Y - y) < WorkflowConverter.RowHeight * 0.8))
            {
                y += WorkflowConverter.RowHeight;
            }

            placed.Add(node with { X = x, Y = y });
        }

        return placed;
    }

    public Task<IReadOnlyList<ApiSharedWorkflow>> GetSharedWorkflowsAsync() => OnUi<IReadOnlyList<ApiSharedWorkflow>>(() =>
        [.. _sharedWorkflows
            .Where(static workflow => workflow.Id is not null)
            .Select(workflow => new ApiSharedWorkflow(workflow.Id!, workflow.Name ?? workflow.Id!, DescribeWorkflow(workflow), CallersOf(workflow.Id!)))]);

    // ---------------------------------------------------------------- undo and backups

    public Task<ApiUndoResult> UndoAsync(bool redo) => OnUi(() =>
    {
        var steps = redo ? _redo : _undo;
        if (steps.Count == 0)
        {
            throw new ApiException(409, redo ? "There is nothing to redo." : "There is nothing to undo. Undo covers what controls do on the device being edited, not profiles and pages; a backup can bring those back.");
        }

        var step = steps[^1].Description;
        if (redo)
        {
            Redo();
        }
        else
        {
            Undo();
        }

        return new ApiUndoResult(redo ? $"Did again: {step}" : $"Undid: {step}", steps.Count > 0);
    });

    public Task<IReadOnlyList<ApiBackup>> GetBackupsAsync() => OnUi<IReadOnlyList<ApiBackup>>(() =>
        [.. ProfileBackups.Select(DescribeBackup).OrderByDescending(static backup => backup.At)]);

    public Task<ApiBackup> BackUpAsync() => OnUi(() =>
    {
        var file = BackUpForApi() ?? throw new ApiException(409, "There are no saved profiles to back up yet.");
        StatusMessage = $"{ApiActor} backed up all profiles.";
        return DescribeBackup(file);
    });

    public Task<ApiBackup> RestoreBackupAsync(string name) => OnUi(() =>
    {
        var file = ProfileBackups.FirstOrDefault(file => string.Equals(Path.GetFileNameWithoutExtension(file.Name), name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ApiException(404, $"There is no backup '{name}'. List them with GET /api/v1/backups.");
        var described = DescribeBackup(file);
        BackUpForApi();
        try
        {
            RestoreBackup(file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ApiException(409, $"That backup can't be read: {ex.Message}");
        }

        return described;
    });

    private FileInfo? BackUpForApi()
    {
        try
        {
            FlushPendingSave();
            var file = _profileStore?.BackUpNow();
            OnPropertyChanged(nameof(ProfileBackups));
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ApiException(500, $"Nothing was changed, because the backup before it couldn't be written: {ex.Message}");
        }
    }

    private static ApiBackup DescribeBackup(FileInfo file) =>
        new(Path.GetFileNameWithoutExtension(file.Name), ProfileStore.TimeOfExtra(file) is { } at ? new DateTimeOffset(at) : new DateTimeOffset(file.LastWriteTime));
}
