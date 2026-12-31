using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DeckHost.App.Sharing;
using DeckHost.App.SystemPlugins;
using DeckHost.Contracts.Models;
using DeckHost.Core.Icons;
using DeckHost.Core.Plugins;
using DeckHost.Core.Profiles;
using DeckHost.Core.Sharing;

namespace DeckHost.App.ViewModels;

/// <summary>Sharing a page or profile, and adding one that somebody else shared.</summary>
public partial class MainViewModel
{
    /// <summary>The set that icons of shared layouts are kept in, so they never replace one the user picked.</summary>
    private const string SharedIconSet = "shared";

    internal ActionItemViewModel? FindActionItem(ActionReference action) => _actionsByKey.GetValueOrDefault(EditorActionIds.Key(action.PluginId, action.ActionId));

    /// <summary>What goes out when a page or the whole profile is shared: only layouts that can be reached, in order.</summary>
    /// <param name="isLeftOut">Whether a control (of a layout) stays behind.</param>
    internal (IReadOnlyList<DeviceProfile> Layouts, IReadOnlyList<Workflow> SharedWorkflows) LayoutsToShare(ProfileItemViewModel layout, bool wholeProfile, Func<string, string, bool> isLeftOut)
    {
        var profile = layout.RootProfile;
        var first = wholeProfile ? profile : layout.PageLayout;
        var root = first.ToModel();
        if (!first.IsRoot)
        {
            // By itself it no longer gets its profile's looks, so it takes them along.
            var own = profile.ToModel();
            root = root with
            {
                Name = first.PageTitle,
                PageName = null,
                Background = first.OverridesBackground ? root.Background : own.OverridesBackground == false ? null : own.Background,
                OverridesBackground = first.OverridesBackground || own.OverridesBackground == true,
                SoundAppLook = root.SoundAppLook ?? own.SoundAppLook,
            };
        }

        root = root with { ParentId = null, Kind = null, AutoSwitchApps = profile.AutoSwitchApps.Count > 0 ? [.. profile.AutoSwitchApps] : null };
        DeviceProfile WithoutLeftOut(DeviceProfile model) => model with { Bindings = [.. model.Bindings.Where(binding => !isLeftOut(model.Id, binding.ControlId))] };

        var all = profile.Layouts.Select(static other => other.ToModel()).ToList();
        var shared = new List<DeviceProfile> { WithoutLeftOut(root) };
        if (wholeProfile)
        {
            shared.AddRange(all.Where(static other => other.Kind == ProfileKinds.Page).Select(WithoutLeftOut));
        }

        // Folders come along with the key that opens them.
        for (var index = 0; index < shared.Count; index++)
        {
            var opened = shared[index].Bindings.SelectMany(LayoutContents.ActionsOf).SelectMany(static action => action.EffectiveSettings.Values).ToHashSet(StringComparer.Ordinal);
            shared.AddRange(all.Where(other => other.Kind == ProfileKinds.Folder && opened.Contains(other.Id) && shared.All(known => known.Id != other.Id)).Select(WithoutLeftOut).ToList());
        }

        return (shared, ProfileBundle.SharedWorkflowsUsed(shared, _sharedWorkflows));
    }

    /// <summary>The same without what is private in it.</summary>
    internal CleanedLayout CleanToShare(IReadOnlyList<DeviceProfile> layouts, IReadOnlyList<Workflow> sharedWorkflows, PrivateText privateText) =>
        new LayoutCleaner(
            privateText,
            action => FindActionItem(action) is { Action.HasSettingsPage: false } item ? item.SettingDefinitions : null,
            IconToShare,
            static (action, key) => key == TypeTextAction.TextSetting && action.ActionId == TypeTextAction.TypeTextId)
        .Clean(layouts, sharedWorkflows);

    /// <summary>Icons that were downloaded from open icon sets; packs and own pictures belong to someone.</summary>
    private (string Name, string Svg)? IconToShare(string path)
    {
        if (IconLibrary is not { } library || !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var folder = library.DownloadsDirectory;
        var name = Path.GetRelativePath(folder, path)[..^".svg".Length].Replace('\\', '/');
        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= SharedSvg.LargestIcon } && SharedLayout.IsIconPath(SharedLayout.IconPathOf(name))
                ? (name, File.ReadAllText(path))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A shared layout as it would be on the edited device: keys keep their row and column where they fit.</summary>
    internal LayoutMapResult MapSharedLayout(SharedLayout shared)
    {
        var controls = SelectedDevice?.Controls ?? [];
        IReadOnlyList<DeviceProfile> here = NeedsOtherModifiers(shared) ? [.. shared.Layouts.Select(SwapModifiers)] : shared.Layouts;
        return LayoutMapper.Map(here, controls, shared.Columns, static page => $"more.{page}");
    }

    /// <summary>Whether it was made on a Mac and this is something else, or the other way around.</summary>
    internal static bool NeedsOtherModifiers(SharedLayout shared) => shared.MadeOn is { } system && (system == PluginPlatforms.MacOS) != OperatingSystem.IsMacOS();

    /// <summary>Ctrl on one system is Cmd (stored as Win) on the other, so shortcuts made on a Mac work on a PC and the other way around.</summary>
    private DeviceProfile SwapModifiers(DeviceProfile layout)
    {
        ActionReference Swap(ActionReference action)
        {
            if (FindActionItem(action) is not { } item)
            {
                return action;
            }

            var hotkeys = item.SettingDefinitions.Where(static definition => definition.Kind == ActionSettingKind.Hotkey).Select(static definition => definition.Key).ToHashSet(StringComparer.Ordinal);
            return hotkeys.Count == 0 ? action : action with
            {
                Settings = new ActionSettings(action.EffectiveSettings.Select(setting =>
                    hotkeys.Contains(setting.Key.Split('@')[0]) ? new KeyValuePair<string, string>(setting.Key, SwapModifiers(setting.Value)) : setting)),
            };
        }

        return layout with
        {
            Bindings = [.. layout.Bindings.Select(binding => binding with
            {
                Action = Swap(binding.Action),
                Steps = [.. binding.Steps.Select(step => step with { Action = Swap(step.Action) })],
                Workflow = binding.Workflow is { } workflow
                    ? workflow with { Nodes = [.. workflow.Nodes.Select(node => node.Action is { } action ? node with { Action = Swap(action) } : node)] }
                    : null,
            })],
        };
    }

    internal static string SwapModifiers(string hotkey) => string.Join('+', hotkey.Split('+').Select(static part => part.Trim().ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" => "Win",
        "WIN" or "CMD" or "META" or "SUPER" => "Ctrl",
        _ => part,
    }));

    internal LayoutContents ContentsOf(SharedLayout shared, IReadOnlyList<DeviceProfile> onThisDevice) => new(
        onThisDevice,
        shared.SharedWorkflows ?? [],
        FindActionItem,
        action => UnavailableAction.ReasonFor(action, _pluginCatalog.Entries),
        NameOfControl);

    /// <summary>Adds a shared layout as a new profile, or its pages to the shown profile, and shows it.</summary>
    internal void AddSharedLayout(SharedLayout shared, bool asPage)
    {
        if (SelectedDevice is not { } device)
        {
            return;
        }

        var profile = asPage ? SelectedProfile?.RootProfile : null;
        var icons = SaveIcons(shared);
        var mapped = MapSharedLayout(shared).Layouts.Select(layout => layout with
        {
            Bindings = [.. layout.Bindings.Select(binding => binding with
            {
                Appearance = binding.Appearance with { IconPath = binding.Appearance.IconPath is { } icon ? icons.GetValueOrDefault(icon) : null },
            })],
        }).ToList();
        var copy = ProfileBundle.Copy(mapped, shared.SharedWorkflows ?? [], device.Id);
        _sharedWorkflows.AddRange(copy.SharedWorkflows);

        var layouts = copy.Layouts;
        if (profile is null)
        {
            SelectedProfile = AddLayouts([layouts[0] with { Name = shared.Name }, .. layouts.Skip(1)]);
            NotifyProfilesEdited();
            StatusMessage = T($"Added the profile {SelectedProfile.Name}.");
            return;
        }

        SelectedProfile = AddPages(profile, layouts, shared.Name);
        NotifyProfilesEdited();
        StatusMessage = T($"Added {shared.Name} to {profile.Name}. Swipe, or a Pages key, turns to it.");
    }

    /// <summary>Adds layouts as pages of a profile: the first one and its other pages, with their folders. Returns the first.</summary>
    private ProfileItemViewModel AddPages(ProfileItemViewModel profile, IReadOnlyList<DeviceProfile> layouts, string name)
    {
        ProfileItemViewModel? first = null;
        foreach (var layout in layouts)
        {
            var isFolder = layout.Kind == ProfileKinds.Folder;
            var item = new ProfileItemViewModel(layout.Id, first is null ? name : layout.Name, layout.DeviceId, null, layout.Background, layout.OverridesBackground)
            {
                SoundAppLook = layout.SoundAppLook,
                ParentId = isFolder ? layout.ParentId : profile.Id,
                Kind = isFolder ? ProfileKinds.Folder : ProfileKinds.Page,
                PageName = first is null ? name : layout.PageName,
                Owner = profile,
            };
            foreach (var binding in layout.Bindings)
            {
                if (Resolve(binding) is { } resolved)
                {
                    item.SetBinding(resolved);
                }
                else
                {
                    item.AddUnresolvedBinding(binding);
                }
            }

            profile.Layouts.Add(item);
            first ??= item;
        }

        return first!;
    }

    /// <summary>Keeps the icons of a shared layout with the downloaded ones. Returns their files by their path in the layout.</summary>
    private Dictionary<string, string> SaveIcons(SharedLayout shared)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, svg) in shared.Icons ?? new Dictionary<string, string>())
        {
            // The name says which set it is from; the hash keeps two icons with one name apart.
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(svg)))[..8];
            var name = $"{path[SharedLayout.IconFolder.Length..^".svg".Length].Replace('/', '-')}-{hash}";
            try
            {
                if (IconLibrary is { } library)
                {
                    files[path] = library.SaveDownloaded(new IconifyIcon(SharedIconSet, name, "Shared layouts", "see the icon's own set, which its name starts with", null, null, true), svg);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The key works without it: it shows the action's own icon.
            }
        }

        return files;
    }
}
