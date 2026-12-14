using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The pure parts of moving and copying bindings between layouts (pages and folders): where a
/// binding lands, which layouts a folder holds and how a folder is copied with new ids.
/// </summary>
internal static class LayoutTransfer
{
    /// <summary>The folder a binding's Folder key opens, if it is one.</summary>
    public static string? FolderIdOf(ControlBinding? binding) =>
        binding is { ActionKind: ProfileActionKind.Single } &&
        binding.Action.ActionId == SystemPlugins.FolderAction.ActionId &&
        binding.Action.EffectiveSettings.TryGetValue(SystemPlugins.FolderAction.FolderIdKey, out var id) &&
        !string.IsNullOrEmpty(id) ? id : null;

    /// <summary>Whether a binding is a folder's Back key.</summary>
    public static bool IsFolderBack(ControlBinding? binding) =>
        binding is { ActionKind: ProfileActionKind.Single } && binding.Action.ActionId == SystemPlugins.FolderBackAction.ActionId;

    /// <summary>
    /// The control a binding goes to on another layout: the same control when it's free and fits,
    /// else the first free control (in reading order) that fits; null when none is left.
    /// </summary>
    public static string? FindPlace(IReadOnlyList<PhysicalControl> controls, string preferredId, Func<string, bool> isTaken, Func<PhysicalControl, bool> fits)
    {
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(isTaken);
        ArgumentNullException.ThrowIfNull(fits);

        if (controls.FirstOrDefault(control => string.Equals(control.Id, preferredId, StringComparison.OrdinalIgnoreCase)) is { } preferred &&
            !isTaken(preferred.Id) && fits(preferred))
        {
            return preferred.Id;
        }

        return controls.FirstOrDefault(control => !isTaken(control.Id) && fits(control))?.Id;
    }

    /// <summary>A folder's id and the ids of every folder inside it (through their parents).</summary>
    public static IReadOnlySet<string> Subtree(string folderId, IEnumerable<DeviceProfile> layouts)
    {
        var all = layouts.ToList();
        var ids = new HashSet<string>(StringComparer.Ordinal) { folderId };
        bool added;
        do
        {
            added = false;
            foreach (var layout in all)
            {
                if (layout.ParentId is { } parent && ids.Contains(parent) && !ids.Contains(layout.Id))
                {
                    added |= ids.Add(layout.Id);
                }
            }
        }
        while (added);

        return ids;
    }

    /// <summary>A folder and the folders inside it, in the order they're given.</summary>
    public static IReadOnlyList<DeviceProfile> TreeOf(string folderId, IEnumerable<DeviceProfile> layouts)
    {
        var all = layouts.ToList();
        var ids = Subtree(folderId, all);
        return [.. all.Where(layout => ids.Contains(layout.Id))];
    }

    /// <summary>
    /// Copies a folder (from <see cref="TreeOf"/>) with new ids: the folder hangs from
    /// <paramref name="newParentId"/>, the folders inside it from their copied parents, and Folder
    /// keys inside it open the copies. <c>Ids</c> maps each old id to its new one.
    /// </summary>
    public static (IReadOnlyList<DeviceProfile> Layouts, IReadOnlyDictionary<string, string> Ids) CopyTree(
        string folderId, IReadOnlyList<DeviceProfile> tree, string newParentId, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(newId);

        var ids = tree.ToDictionary(static layout => layout.Id, _ => newId(), StringComparer.Ordinal);
        var copies = tree.Select(layout => layout with
        {
            Id = ids[layout.Id],
            ParentId = layout.Id == folderId ? newParentId : layout.ParentId is { } parent && ids.TryGetValue(parent, out var newParent) ? newParent : newParentId,
            Bindings = [.. layout.Bindings.Select(binding => RepointFolder(binding, ids))],
        }).ToList();
        return (copies, ids);
    }

    /// <summary>A Folder key opening a copied folder instead of the original (other bindings unchanged).</summary>
    public static ControlBinding RepointFolder(ControlBinding binding, IReadOnlyDictionary<string, string> ids)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(ids);

        if (FolderIdOf(binding) is not { } folderId || !ids.TryGetValue(folderId, out var newFolderId))
        {
            return binding;
        }

        return binding with
        {
            Action = binding.Action with
            {
                Settings = new ActionSettings(binding.Action.EffectiveSettings
                    .Where(static pair => pair.Key != SystemPlugins.FolderAction.FolderIdKey)
                    .Append(new KeyValuePair<string, string>(SystemPlugins.FolderAction.FolderIdKey, newFolderId))),
            },
        };
    }
}
