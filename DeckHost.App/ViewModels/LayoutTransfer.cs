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

    /// <summary>
    /// Where several controls go when one of them (<paramref name="grabbed"/>) goes to <paramref name="target"/>:
    /// the ones of its kind keep their shape around it. When the shape runs off the device they go on
    /// <paramref name="target"/> and the controls after it in reading order (with <paramref name="flow"/>), else the
    /// answer is null. Without <paramref name="grabbed"/> (copied on another device) there is no shape to keep. Controls of another kind (knobs selected with keys) keep their own number.
    /// </summary>
    /// <returns>Each source's id with the id of its place; sources of another kind the device doesn't have are left out.</returns>
    public static IReadOnlyDictionary<string, string>? PlanPlaces(
        IReadOnlyList<PhysicalControl> controls, IReadOnlyList<PhysicalControl> sources, PhysicalControl? grabbed, PhysicalControl target, bool flow)
    {
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(target);

        if (grabbed is not null && grabbed.Type != target.Type)
        {
            return null;
        }

        var places = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in sources.Where(source => source.Type != target.Type))
        {
            if (controls.FirstOrDefault(control => control.Type == other.Type && string.Equals(control.Id, other.Id, StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                places[other.Id] = same.Id;
            }
        }

        var moving = sources.Where(source => source.Type == target.Type).ToList();
        var candidates = controls.Where(control => control.Type == target.Type).ToList();
        var (fromX, fromY) = CenterOf(grabbed ?? target);
        var (toX, toY) = CenterOf(target);
        List<string> shaped = grabbed is null ? [] : moving.Select(source => NearestTo(candidates, source, toX - fromX, toY - fromY)).OfType<PhysicalControl>()
            .Select(static control => control.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (shaped.Count < moving.Count)
        {
            var start = candidates.FindIndex(control => string.Equals(control.Id, target.Id, StringComparison.OrdinalIgnoreCase));
            if (!flow || start < 0 || candidates.Count - start < moving.Count)
            {
                return null;
            }

            shaped = [.. candidates.Skip(start).Take(moving.Count).Select(static control => control.Id)];
        }

        foreach (var (source, place) in moving.Zip(shaped))
        {
            places[source.Id] = place;
        }

        return places;
    }

    /// <summary>The control a source lands on when it's shifted; null when there is none under its center.</summary>
    private static PhysicalControl? NearestTo(IEnumerable<PhysicalControl> candidates, PhysicalControl source, double shiftX, double shiftY)
    {
        var (sourceX, sourceY) = CenterOf(source);
        return candidates
            .Select(control => (Control: control, Center: CenterOf(control)))
            .Select(item => (item.Control, X: Math.Abs(item.Center.X - sourceX - shiftX), Y: Math.Abs(item.Center.Y - sourceY - shiftY)))
            .Where(item => item.X < item.Control.Bounds.Width / 2 && item.Y < item.Control.Bounds.Height / 2)
            .OrderBy(static item => item.X + item.Y)
            .FirstOrDefault().Control;
    }

    private static (double X, double Y) CenterOf(PhysicalControl control) =>
        (control.Bounds.X + (control.Bounds.Width / 2), control.Bounds.Y + (control.Bounds.Height / 2));

    /// <summary>
    /// The controls in the box between two controls (Shift+click), both included: those whose center is inside it.
    /// </summary>
    public static IReadOnlyList<PhysicalControl> Between(IEnumerable<PhysicalControl> controls, PhysicalControl first, PhysicalControl last)
    {
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(last);

        var left = Math.Min(first.Bounds.X, last.Bounds.X);
        var top = Math.Min(first.Bounds.Y, last.Bounds.Y);
        var right = Math.Max(first.Bounds.X + first.Bounds.Width, last.Bounds.X + last.Bounds.Width);
        var bottom = Math.Max(first.Bounds.Y + first.Bounds.Height, last.Bounds.Y + last.Bounds.Height);
        return [.. controls.Where(control => CenterOf(control) is var (x, y) && x > left && x < right && y > top && y < bottom)];
    }

    /// <summary>
    /// Where the binding that <paramref name="places"/> pushes off <paramref name="place"/> goes: back along the moves
    /// to the first control that ends up free (two controls swap; a row that shifts one to the right sends the one it covers to its start).
    /// </summary>
    public static string VacatedFor(string place, IReadOnlyDictionary<string, string> places)
    {
        ArgumentNullException.ThrowIfNull(places);

        var comingFrom = places.ToDictionary(static pair => pair.Value, static pair => pair.Key, StringComparer.OrdinalIgnoreCase);
        var home = comingFrom[place];
        while (comingFrom.TryGetValue(home, out var earlier))
        {
            home = earlier;
        }

        return home;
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
