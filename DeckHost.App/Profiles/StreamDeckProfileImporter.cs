using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeckHost.App.Profiles;

/// <summary>What an import brought in and what it couldn't.</summary>
/// <param name="Layouts">The profile first, then its pages and folders.</param>
/// <param name="Imported">Keys and dials that got an action.</param>
/// <param name="NotPlaced">Keys and dials with no place on this device (a bigger Stream Deck).</param>
/// <param name="Unavailable">Actions DeckHost doesn't have (their key keeps its title and image).</param>
public sealed record StreamDeckImportResult(IReadOnlyList<DeviceProfile> Layouts, int Imported, int NotPlaced, IReadOnlyList<string> Unavailable)
{
    /// <summary>Every action DeckHost couldn't map, with the plugin the profile says it comes from (to find missing plugins).</summary>
    public IReadOnlyList<StreamDeckActionUse> UnavailableActions { get; init; } = [];

    /// <summary>Every key and dial of the file: how it arrives, and what to look at. Those with no place here have no control id.</summary>
    public IReadOnlyList<StreamDeckImportedKey> Keys { get; init; } = [];

    /// <summary>The settings of the plugins' own actions, which the plugin (not the profile) keeps in DeckHost.</summary>
    public IReadOnlyList<StreamDeckPluginSettings> PluginSettings { get; init; } = [];
}

/// <summary>How a key of a Stream Deck profile arrives.</summary>
public enum StreamDeckKeyState
{
    /// <summary>Works as it did, with its settings.</summary>
    Ready,

    /// <summary>Something didn't come along (<see cref="StreamDeckImportedKey.Note"/>).</summary>
    NeedsAttention,

    /// <summary>Its plugin isn't installed; it works with its settings once it is.</summary>
    MissingPlugin,

    /// <summary>The device has no such key or dial.</summary>
    NotPlaced,
}

/// <summary>A key or dial of an imported profile.</summary>
/// <param name="LayoutId">The profile, page or folder it is on.</param>
/// <param name="ControlId">Where it lands; null when the device has no place for it.</param>
/// <param name="Name">Its title, else its action's name.</param>
/// <param name="Note">What to do about it; null when it is ready.</param>
public sealed record StreamDeckImportedKey(string LayoutId, string? ControlId, string Name, StreamDeckKeyState State, string? Note = null);

/// <summary>What a plugin's action on a control was set to.</summary>
/// <param name="Step">The Multi Action step it belongs to (<see cref="Core.Plugins.StepInstance"/>); null for the control's own action.</param>
public sealed record StreamDeckPluginSettings(string LayoutId, string ControlId, string ActionUuid, JsonObject Settings, string? Step = null);

/// <summary>An action a Stream Deck profile uses, as the profile names it.</summary>
/// <param name="ActionUuid">The action's UUID (<c>&lt;plugin uuid&gt;.&lt;action&gt;</c> by Stream Deck convention).</param>
/// <param name="PluginUuid">The plugin's UUID, when the profile records it (Stream Deck 6 writes a <c>Plugin</c> object per action).</param>
/// <param name="PluginName">The plugin's name, when the profile records it.</param>
public sealed record StreamDeckActionUse(string ActionUuid, string? PluginUuid = null, string? PluginName = null);

/// <summary>A Stream Deck plugin an imported profile uses that isn't installed.</summary>
/// <param name="Id">The plugin's UUID (the store's id for Elgato archive and OpenAction plugins).</param>
/// <param name="Name">Its name, when the profile records it.</param>
/// <param name="ActionUuids">The actions of it the profile uses.</param>
public sealed record MissingPlugin(string Id, string? Name, IReadOnlyList<string> ActionUuids);

/// <summary>
/// Imports an Elgato <c>.streamDeckProfile</c> (a zip of a <c>&lt;id&gt;.sdProfile</c> folder) as
/// a DeckHost profile. Reads both layouts the Stream Deck app writes: one page with its
/// <c>Actions</c> in the profile's manifest, and pages (<c>Pages</c>) with a manifest each under
/// <c>Profiles/&lt;page&gt;</c> holding <c>Controllers</c> (Keypad, Encoder). Keys keep their place
/// ("column,row", as far as this device has room), their title and image. Elgato's built-in
/// actions become DeckHost's (hotkey, website, open, text, media, pages, folders, Multi Action,
/// Multi Action Switch) with their settings; plugins' actions stay those actions and keep their
/// settings, also for a plugin installed later; anything else keeps its title and image so the
/// layout still looks the same. Profiles of the StreamDock app (MiraBox, Ajazz) are read too:
/// <see cref="StreamDockProfile"/> has what they do differently.
/// </summary>
public static class StreamDeckProfileImporter
{
    public const string Extension = ".streamDeckProfile";

    private const string BuiltIn = SystemPluginSet.BuiltInPluginId;
    private const string Media = SystemPluginSet.MediaPluginId;
    private const string System = SystemPluginSet.SystemControlsPluginId;

    /// <summary>Whether <see cref="Import"/> reads it: a file of the Stream Deck or StreamDock app, or a profile's folder of the StreamDock app.</summary>
    public static bool CanRead(string path) =>
        path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(StreamDockProfile.Extension, StringComparison.OrdinalIgnoreCase) || Directory.Exists(path);

    /// <param name="controls">The device's controls (keys in reading order, then the rest).</param>
    /// <param name="actions">Every loaded action, to find DeckHost's and installed Stream Deck plugins' actions.</param>
    /// <param name="assetDirectory">Where the keys' images are unpacked (a folder per import).</param>
    public static StreamDeckImportResult Import(string path, string deviceId, IReadOnlyList<PhysicalControl> controls, IReadOnlyCollection<ActionItemViewModel> actions, string assetDirectory)
    {
        try
        {
            using var file = Directory.Exists(path) ? StreamDockProfile.Pack(path) : File.OpenRead(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            return new Reader(zip, deviceId, controls, actions, assetDirectory).Read(Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new Core.Profiles.ProfileBundleException($"Couldn't read {Path.GetFileName(path)}: {ex.Message}", ex);
        }
    }

    /// <summary>The Stream Deck app's own actions: part of the app, not a plugin anybody can install.</summary>
    private const string StreamDeckAppPrefix = "com.elgato.streamdeck.";

    /// <summary>
    /// The plugins behind <paramref name="actions"/> that aren't installed, most used first. A plugin is the one the profile
    /// names, else the action's UUID without its last part. It counts as installed when an installed id is that plugin
    /// or a prefix of the action's UUID (<c>com.elgato.discord</c> for <c>com.elgato.discord.voice.mute</c>). The Stream
    /// Deck and StreamDock apps' own actions (<c>com.elgato.streamdeck.*</c>) are left out.
    /// </summary>
    public static IReadOnlyList<MissingPlugin> FindMissingPlugins(IEnumerable<StreamDeckActionUse> actions, IEnumerable<string> installedPluginIds)
    {
        var installed = installedPluginIds.Where(static id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var uses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var action in actions)
        {
            if (PluginIdOf(action) is not { } id || IsAppAction(action.ActionUuid) || IsAppAction(id + ".") ||
                installed.Contains(id) || installed.Any(installedId => action.ActionUuid.StartsWith(installedId + ".", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!uses.TryGetValue(id, out var actionUuids))
            {
                uses[id] = actionUuids = [];
                order.Add(id);
            }

            if (!actionUuids.Contains(action.ActionUuid, StringComparer.OrdinalIgnoreCase))
            {
                actionUuids.Add(action.ActionUuid);
            }

            if (names.GetValueOrDefault(id) is null && !string.IsNullOrWhiteSpace(action.PluginName))
            {
                names[id] = action.PluginName.Trim();
            }
        }

        return [.. order
            .Select(id => new MissingPlugin(id, names.GetValueOrDefault(id), uses[id]))
            .OrderByDescending(static plugin => plugin.ActionUuids.Count)];
    }

    /// <summary>An action that is part of the app that made the profile.</summary>
    private static bool IsAppAction(string uuid) => uuid.StartsWith(StreamDeckAppPrefix, StringComparison.OrdinalIgnoreCase) || StreamDockProfile.IsAppAction(uuid);

    private static string? PluginIdOf(StreamDeckActionUse action)
    {
        if (!string.IsNullOrWhiteSpace(action.PluginUuid))
        {
            return action.PluginUuid.Trim();
        }

        var dot = action.ActionUuid.LastIndexOf('.');
        return dot > 0 ? action.ActionUuid[..dot] : null;
    }

    /// <summary>"column,row" of a key, counted from 0.</summary>
    internal static (int Column, int Row)? ParsePlace(string place)
    {
        var parts = place.Split(',');
        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var column) &&
               int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            ? (column, row)
            : null;
    }

    /// <summary>What a Text action types.</summary>
    internal static string? TypedText(JsonObject? settings)
    {
        var text = Text(settings, "pastedText") ?? Text(settings, "text");
        var pressesEnter = settings?["isSendingEnter"] is JsonValue value && value.TryGetValue<bool>(out var on) && on;
        return pressesEnter ? text + "\n" : text;
    }

    private static string? Text(JsonObject? json, string key) =>
        json?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private sealed class Reader(ZipArchive zip, string deviceId, IReadOnlyList<PhysicalControl> controls, IReadOnlyCollection<ActionItemViewModel> actions, string assetDirectory)
    {
        private readonly string _stamp = Guid.NewGuid().ToString("N")[..8];
        private readonly List<DeviceProfile?> _layouts = [];
        private readonly HashSet<string> _unavailable = new(StringComparer.Ordinal);
        private readonly List<StreamDeckActionUse> _unavailableActions = [];
        private readonly HashSet<string> _read = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<StreamDeckImportedKey> _keys = [];
        private readonly List<StreamDeckPluginSettings> _pluginSettings = [];
        private readonly List<string> _notes = [];
        private string _assets = assetDirectory;
        private readonly HashSet<string> _opening = new(StringComparer.OrdinalIgnoreCase);
        private int _imported;
        private int _notPlaced;

        /// <summary>The model a profile of the StreamDock app was made on; null for one of the Stream Deck app.</summary>
        private string? _streamDock;

        private string _profileFolder = string.Empty;

        private List<PhysicalControl> Keys => [.. controls.Where(static control => control.Type == ControlType.Key)];

        private List<PhysicalControl> Encoders => [.. controls.Where(static control => control.Type == ControlType.Encoder)];

        public StreamDeckImportResult Read(string fallbackName)
        {
            // The profile's manifest: the one closest to the top of the archive.
            var top = zip.Entries
                .Where(static entry => entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static entry => entry.FullName.Count(static c => c == '/'))
                .FirstOrDefault() ?? throw new InvalidDataException("It isn't a Stream Deck or StreamDock profile (no manifest.json).");
            var manifest = ReadJson(top) ?? throw new InvalidDataException("Its manifest is empty.");
            var folder = FolderOf(top.FullName);
            _profileFolder = folder;
            var name = Text(manifest, "Name") is { Length: > 0 } title ? title : fallbackName;
            var rootId = $"profile.import.{_stamp}";
            _assets = Path.Combine(assetDirectory, rootId);
            _streamDock = StreamDockProfile.Wrote(manifest) ? Text(manifest, "DeviceUUID") ?? string.Empty : null;

            if (manifest["Pages"] is JsonObject pages && pages["Pages"] is JsonArray pageIds && pageIds.Count > 0)
            {
                // Pages: the first is the profile itself, the others its pages.
                var first = true;
                foreach (var pageId in pageIds.Select(static id => id?.GetValue<string>()).OfType<string>())
                {
                    var pageManifest = FindLayout(folder, pageId);
                    if (pageManifest is null && first && _streamDock is not null)
                    {
                        // The StreamDock app keeps the first page in the profile's own manifest.
                        pageManifest = (manifest, folder);
                    }

                    var id = first ? rootId : $"{rootId}.page.{_layouts.Count}";
                    AddLayout(id, first ? name : $"{name} page", first ? null : ProfileKinds.Page, first ? null : rootId, pageManifest, folder);
                    first = false;
                }

                if (_layouts.Count == 0)
                {
                    AddLayout(rootId, name, null, null, null, folder);
                }
            }
            else
            {
                AddLayout(rootId, name, null, null, (manifest, folder), folder);
            }

            return new StreamDeckImportResult([.. _layouts.OfType<DeviceProfile>()], _imported, _notPlaced, [.. _unavailable.Order(StringComparer.Ordinal)])
            {
                UnavailableActions = [.. _unavailableActions.Distinct()],
                Keys = [.. _keys],
                PluginSettings = [.. _pluginSettings],
            };
        }

        /// <summary>A page or child profile's manifest, by its id: a folder named after it under Profiles.</summary>
        private (JsonObject Manifest, string Folder)? FindLayout(string profileFolder, string id)
        {
            var entry = zip.Entries.FirstOrDefault(candidate =>
                candidate.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) &&
                FolderOf(candidate.FullName) is var folder &&
                folder.StartsWith(profileFolder, StringComparison.OrdinalIgnoreCase) &&
                (Path.GetFileName(folder.TrimEnd('/')).Equals(id, StringComparison.OrdinalIgnoreCase) ||
                 Path.GetFileName(folder.TrimEnd('/')).Equals(id + ".sdProfile", StringComparison.OrdinalIgnoreCase)));
            return entry is not null && ReadJson(entry) is { } manifest ? (manifest, FolderOf(entry.FullName)) : null;
        }

        private void AddLayout(string id, string name, string? kind, string? parentId, (JsonObject Manifest, string Folder)? source, string profileFolder)
        {
            if (!_read.Add(id))
            {
                return;
            }

            // Its place first: a layout comes before the folders its keys open (read while reading it).
            var slot = _layouts.Count;
            _layouts.Add(null);
            var bindings = new List<ControlBinding>();
            if (source is { } layout)
            {
                // One page: Actions at the top (single-page profiles) or per controller (paged ones).
                if (_streamDock is not null)
                {
                    AddKeys(StreamDockProfile.Place(layout.Manifest["Actions"] as JsonObject, Text(layout.Manifest, "DeviceUUID") is { Length: > 0 } device ? device : _streamDock, controls), layout.Folder, id, profileFolder, bindings);
                }
                else if (layout.Manifest["Controllers"] is JsonArray controllers)
                {
                    foreach (var controller in controllers.OfType<JsonObject>())
                    {
                        var encoder = string.Equals(Text(controller, "Type"), "Encoder", StringComparison.OrdinalIgnoreCase);
                        AddActions(controller["Actions"] as JsonObject, encoder, layout.Folder, id, profileFolder, bindings);
                    }
                }
                else
                {
                    AddActions(layout.Manifest["Actions"] as JsonObject, encoder: false, layout.Folder, id, profileFolder, bindings);
                }
            }

            _layouts[slot] = new DeviceProfile(id, name, deviceId, bindings) { Kind = kind, ParentId = parentId };
        }

        private void AddActions(JsonObject? actionsByPlace, bool encoder, string layoutFolder, string layoutId, string profileFolder, List<ControlBinding> bindings)
        {
            if (actionsByPlace is null)
            {
                return;
            }

            var keys = Keys;
            var encoders = Encoders;
            var columns = Math.Max(1, keys.Count(key => Math.Abs(key.Bounds.Y - (keys.FirstOrDefault()?.Bounds.Y ?? 0)) < 0.5));
            var placed = new List<StreamDockProfile.Placed>();
            foreach (var (place, node) in actionsByPlace)
            {
                if (node is not JsonObject action || ParsePlace(place) is not { } at)
                {
                    continue;
                }

                var control = encoder
                    ? (at.Column < encoders.Count ? encoders[at.Column] : null)
                    : (at.Column < columns && (at.Row * columns) + at.Column < keys.Count ? keys[(at.Row * columns) + at.Column] : null);
                placed.Add(new StreamDockProfile.Placed(action, control, encoder ? $"dial {at.Column + 1}" : $"row {at.Row + 1}, column {at.Column + 1}"));
            }

            AddKeys(placed, layoutFolder, layoutId, profileFolder, bindings);
        }

        private void AddKeys(IReadOnlyList<StreamDockProfile.Placed> placed, string layoutFolder, string layoutId, string profileFolder, List<ControlBinding> bindings)
        {
            foreach (var (action, control, where) in placed)
            {
                if (control is null)
                {
                    _notPlaced++;
                    _keys.Add(new StreamDeckImportedKey(layoutId, null, KeyName(action, null), StreamDeckKeyState.NotPlaced, $"This device has no {where}, so it is left out."));
                    continue;
                }

                // Its place in the list first: a folder's keys are read while its Folder key is mapped.
                var slot = _keys.Count;
                _keys.Add(new StreamDeckImportedKey(layoutId, control.Id, string.Empty, StreamDeckKeyState.Ready));
                var outerNotes = _notes.ToList();
                _notes.Clear();
                var binding = MapBinding(action, control, layoutFolder, layoutId, profileFolder);
                if (binding is not null)
                {
                    bindings.Add(binding);
                    _imported++;
                }

                var missing = binding is not null && (binding.ActionKind == ProfileActionKind.Single ? IsMissingPlugin(binding.Action) : binding.Steps.Any(step => IsMissingPlugin(step.Action)));
                _keys[slot] = _keys[slot] with
                {
                    Name = KeyName(action, binding),
                    State = missing ? StreamDeckKeyState.MissingPlugin : _notes.Count > 0 ? StreamDeckKeyState.NeedsAttention : StreamDeckKeyState.Ready,
                    Note = _notes.Count > 0 ? string.Join(" ", _notes.Distinct()) : null,
                };
                _notes.Clear();
                _notes.AddRange(outerNotes);
            }
        }

        /// <summary>A plugin's action that isn't loaded (Elgato's own actions aren't a plugin anybody can install).</summary>
        private bool IsMissingPlugin(ActionReference action) =>
            !IsAppAction(action.ActionId) && !IsAppAction(action.PluginId + ".") && !actions.Any(item => item.PluginId == action.PluginId && item.Id == action.ActionId);

        private static string KeyName(JsonObject action, ControlBinding? binding) =>
            new[] { binding?.Appearance.Text, StateTitle(action), Text(action, "Name"), binding?.Action.ActionName, Text(action, "UUID") }
                .FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name))?.ReplaceLineEndings(" ").Trim() ?? "Key";

        private static string? StateTitle(JsonObject action) =>
            (action["States"] as JsonArray)?.OfType<JsonObject>().Select(static state => Text(state, "Title")).FirstOrDefault(static title => !string.IsNullOrWhiteSpace(title));

        private ControlBinding? MapBinding(JsonObject action, PhysicalControl control, string layoutFolder, string layoutId, string profileFolder)
        {
            var uuid = Text(action, "UUID") ?? string.Empty;
            var settings = action["Settings"] as JsonObject;
            var appearance = Appearance(action, layoutFolder);

            switch (uuid)
            {
                case "com.elgato.streamdeck.multiactions.routine":
                    return Steps(control, appearance, ProfileActionKind.MultiAction, layoutId, (RoutineOf(action, 0), null));
                case "com.elgato.streamdeck.multiactions.routine2":
                    return Steps(control, appearance, ProfileActionKind.MultiActionSwitch, layoutId, (RoutineOf(action, 0), StepGroups.First), (RoutineOf(action, 1), StepGroups.Second));
                case HotkeyUuid or HotkeySwitchUuid when MapHotkeys(uuid, settings, control, appearance) is { } hotkeys:
                    return hotkeys;
                case StreamDockActions.HotkeyUuid or StreamDockActions.SuperHotkeyUuid or StreamDockActions.HotkeySwitchUuid:
                    return MapStreamDockHotkeys(uuid, settings, control, appearance);
                case StreamDockActions.MultimediaUuid when control.Type == ControlType.Encoder && StreamDockActions.Map(uuid, settings, onDial: true) is { } media:
                    // Turning steps through the tracks, pressing does what was chosen.
                    Note(media.Note);
                    return OnDial(control, appearance, Reference(Media, "media.previous", []), Reference(Media, "media.next", []), Reference(media.PluginId, media.ActionId, media.Settings));
                case "com.elgato.streamdeck.profile.openchild" when Text(settings, "ProfileUUID") is { } child:
                {
                    // The folder's keys are in the child profile; it opens from this layout.
                    var folderId = $"{layoutId}.folder.{_layouts.Count + 1}";
                    // A folder inside itself would never end.
                    var opened = _opening.Add(child);
                    var childLayout = opened ? FindLayout(profileFolder, child) : null;
                    if (childLayout is null)
                    {
                        _notes.Add("The file doesn't have this folder's keys, so it is empty.");
                    }

                    AddLayout(folderId, Text(childLayout?.Manifest, "Name") is { Length: > 0 } folderName ? folderName : appearance.Text ?? "Folder", ProfileKinds.Folder, layoutId, childLayout, profileFolder);
                    if (opened)
                    {
                        _opening.Remove(child);
                    }

                    return Single(control, appearance, BuiltIn, FolderAction.ActionId, (FolderAction.FolderIdKey, folderId), (FolderAction.NameKey, appearance.Text ?? "Folder"));
                }
            }

            if (MapAction(uuid, settings, control.Type == ControlType.Encoder) is { } mapped)
            {
                Note(mapped.Note);
                return Single(control, appearance, mapped.PluginId, mapped.ActionId, mapped.Settings);
            }

            // An installed Stream Deck plugin's action stays that action, with the settings the plugin saved for the key.
            if (actions.FirstOrDefault(item => item.Id.Equals(uuid, StringComparison.OrdinalIgnoreCase)) is { } plugin && plugin.FitsControl(control))
            {
                _pluginSettings.Add(PluginSettings(layoutId, control, plugin.Id, settings));
                return new ControlBinding(control.Id, ProfileActionKind.Single, plugin.ToActionReference(plugin.DefaultSettings), appearance, []);
            }

            // Not available here: keep how the key looked, and which plugin's action it is, so the key
            // shows it as unavailable and gets the action back by itself once the plugin is installed.
            var name = Text(action, "Name") is { Length: > 0 } actionName ? actionName : uuid;
            _unavailable.Add(name);
            if (NoteUnavailable(action, uuid) is { } use)
            {
                var pluginId = PluginIdOf(use) ?? uuid;
                if (IsAppAction(uuid))
                {
                    _notes.Add($"DeckHost has no “{name}” action. The key only keeps its look.");
                }
                else
                {
                    _pluginSettings.Add(PluginSettings(layoutId, control, uuid, settings));
                    _notes.Add($"Needs the {use.PluginName ?? pluginId} plugin.");
                }

                var reference = new ActionReference(pluginId, use.PluginName ?? pluginId, uuid, name, InputCapabilities.None, OutputCapabilities.None, ActionSettings.Empty);
                return new ControlBinding(control.Id, ProfileActionKind.Single, reference, appearance, []);
            }

            return appearance.Text is null && appearance.ImagePath is null
                ? null
                : Single(control, appearance, BuiltIn, "builtin.display-content");
        }

        private static MappedAction? MapAction(string uuid, JsonObject? settings, bool onDial) => uuid switch
        {
            "com.elgato.streamdeck.system.website" => new(System, "system.open", Pair("target", Text(settings, "path") ?? Text(settings, "url"))),
            "com.elgato.streamdeck.system.open" => new(System, "system.launch", Program(Text(settings, "path"))),
            "com.elgato.streamdeck.system.text" => new(System, "system.type-text", Pair("text", TypedText(settings))),
            "com.elgato.streamdeck.system.multimedia" => new(Media, MediaAction(settings), []),
            "com.elgato.streamdeck.page.next" => new(BuiltIn, "builtin.page", [("mode", "next")]),
            "com.elgato.streamdeck.page.previous" => new(BuiltIn, "builtin.page", [("mode", "previous")]),
            "com.elgato.streamdeck.page.goto" => GoToPage(settings),
            "com.elgato.streamdeck.page.indicator" => new(BuiltIn, "builtin.page", [("mode", "next")]),
            "com.elgato.streamdeck.profile.backtoparent" => new(BuiltIn, FolderBackAction.ActionId, []),
            "com.elgato.streamdeck.profile.rotate" => new(BuiltIn, "builtin.switch-profile", [("mode", "next")]),
            _ => StreamDockActions.Map(uuid, settings, onDial),
        };

        /// <summary>The app counts pages from 0, the Pages action from 1.</summary>
        private static MappedAction GoToPage(JsonObject? settings) =>
            settings?["PageIndex"] is JsonValue value && value.TryGetValue<int>(out var index) && index is >= 0 and < LastPage
                ? new(BuiltIn, "builtin.page", [("mode", "specific"), ("page", (index + 1).ToString(CultureInfo.InvariantCulture))])
                : new(BuiltIn, "builtin.page", [("mode", "next")], "The file doesn't say which page, so it goes to the next one. Pick the page in the key's settings.");

        /// <summary>The highest page the Pages action can be set to.</summary>
        private const int LastPage = 20;

        /// <summary>The Open action's path; the app writes a program with arguments as <c>"C:\app.exe" --flag</c>.</summary>
        private static (string, string)[] Program(string? path)
        {
            path = path?.Trim();
            if (path is not ['"', ..] || path.IndexOf('"', 1) is not (> 1 and var end))
            {
                return Pair("path", path);
            }

            return [.. Pair("path", path[1..end]), .. Pair("arguments", path[(end + 1)..].Trim())];
        }

        private const string HotkeyUuid = "com.elgato.streamdeck.system.hotkey";
        private const string HotkeySwitchUuid = "com.elgato.streamdeck.system.hotkeyswitch";
        private const string DelayUuid = "com.elgato.streamdeck.multiactions.delay";

        private (string, string)[] HotkeySettings(string keys) => [("preset", "custom"), ("keys", keys)];

        /// <summary>The combinations of a Hotkey (Switch) action; notes the ones DeckHost can't send.</summary>
        private IReadOnlyList<string> ReadHotkeys(JsonObject? settings)
        {
            var (keys, unreadable) = StreamDeckHotkey.Read(settings);
            if (unreadable > 0)
            {
                _notes.Add("DeckHost can't send its key combination. Record another one in the key's settings.");
            }
            else if (keys.Count == 0)
            {
                _notes.Add("The file has no key combination for it. Record one in the key's settings.");
            }

            return keys;
        }

        /// <summary>One combination: a Hotkey. Several: a Multi Action that presses them in turn. Hotkey Switch: a Multi Action Switch.</summary>
        private ControlBinding MapHotkeys(string uuid, JsonObject? settings, PhysicalControl control, ControlAppearance appearance)
        {
            var keys = ReadHotkeys(settings);
            if (keys.Count < 2)
            {
                return Single(control, appearance, System, "system.hotkey", keys.Count == 0 ? [] : HotkeySettings(keys[0]));
            }

            var isSwitch = uuid == HotkeySwitchUuid;
            var steps = keys.Take(isSwitch ? 2 : keys.Count).Select((key, index) => new MultiActionStep(index, Reference(System, "system.hotkey", HotkeySettings(key)))
            {
                Group = !isSwitch ? null : index == 0 ? StepGroups.First : StepGroups.Second,
            });
            return Scaffold(control, appearance, isSwitch ? ProfileActionKind.MultiActionSwitch : ProfileActionKind.MultiAction, [.. steps]);
        }

        /// <summary>
        /// The StreamDock app's Hotkey: a key presses its first combination; a knob has one for turning left, turning right
        /// and pressing. A Hotkey Switch presses its first two in turn.
        /// </summary>
        private ControlBinding MapStreamDockHotkeys(string uuid, JsonObject? settings, PhysicalControl control, ControlAppearance appearance)
        {
            var slots = StreamDeckHotkey.ReadSlots(settings);
            if (uuid == StreamDockActions.HotkeySwitchUuid)
            {
                return MapHotkeys(HotkeySwitchUuid, settings, control, appearance);
            }

            var used = control.Type == ControlType.Encoder ? slots.Take(3).ToList() : [.. slots.Take(1)];
            if (used.Any(static slot => slot.IsUnreadable))
            {
                _notes.Add("DeckHost can't send its key combination. Record another one in the key's settings.");
            }
            else if (used.All(static slot => slot.Keys is null))
            {
                _notes.Add("The file has no key combination for it. Record one in the key's settings.");
            }

            var hotkeys = used.Select(slot => slot.Keys is null ? null : Reference(System, "system.hotkey", HotkeySettings(slot.Keys))).ToList();
            return hotkeys.Count > 1 && (hotkeys[0] ?? hotkeys[1]) is not null
                ? OnDial(control, appearance, hotkeys[0], hotkeys[1], hotkeys.ElementAtOrDefault(2))
                : new ControlBinding(control.Id, ProfileActionKind.Single, hotkeys.LastOrDefault() ?? Reference(System, "system.hotkey", []), appearance, []);
        }

        /// <summary>A knob that does something else for each way it is used: a workflow with a row for each.</summary>
        private ControlBinding OnDial(PhysicalControl control, ControlAppearance appearance, ActionReference? left, ActionReference? right, ActionReference? press)
        {
            var nodes = new List<WorkflowNode>();
            var links = new List<WorkflowLink>();
            foreach (var (trigger, action) in new[] { (WorkflowTriggers.RotateLeft, left), (WorkflowTriggers.RotateRight, right), (WorkflowTriggers.Down, press) })
            {
                if (action is null)
                {
                    continue;
                }

                var y = WorkflowConverter.Top + (links.Count * WorkflowConverter.RowHeight);
                var start = new WorkflowNode($"n{nodes.Count + 1}", WorkflowNodeKinds.Trigger, WorkflowConverter.Left, y)
                {
                    Settings = new ActionSettings([new(WorkflowKeys.On, trigger)]),
                };
                var run = new WorkflowNode($"n{nodes.Count + 2}", WorkflowNodeKinds.Action, WorkflowConverter.Left + WorkflowConverter.ColumnWidth, y) { Action = action };
                nodes.AddRange([start, run]);
                links.Add(new WorkflowLink(start.Id, WorkflowPorts.Next, run.Id));
            }

            return new ControlBinding(control.Id, ProfileActionKind.Workflow, Reference(BuiltIn, WorkflowAction.ActionId, []), appearance, []) { Workflow = new Workflow { Nodes = nodes, Links = links } };
        }

        private ControlBinding Scaffold(PhysicalControl control, ControlAppearance appearance, ProfileActionKind kind, IReadOnlyList<MultiActionStep> steps) =>
            new(control.Id, kind, Reference(BuiltIn, kind == ProfileActionKind.MultiActionSwitch ? "builtin.multi-action-switch" : "builtin.multi-action", []), appearance, steps);

        private void Note(string? note)
        {
            if (note is not null)
            {
                _notes.Add(note);
            }
        }

        private static StreamDeckPluginSettings PluginSettings(string layoutId, PhysicalControl control, string actionUuid, JsonObject? settings, string? step = null) =>
            new(layoutId, control.Id, actionUuid, settings?.DeepClone() as JsonObject ?? [], step);

        /// <summary>
        /// A Multi Action's steps: the app writes them as sets on the action itself (<c>Actions[0].Actions</c>, a switch's
        /// second set in <c>Actions[1]</c>), older profiles as <c>Routine</c> and <c>RoutineAlt</c> in its settings.
        /// </summary>
        private static JsonArray? RoutineOf(JsonObject action, int set)
        {
            var settings = action["Settings"] as JsonObject;
            var sets = action["Actions"] as JsonArray ?? settings?["Actions"] as JsonArray;
            return sets is not null
                ? (sets.ElementAtOrDefault(set) as JsonObject)?["Actions"] as JsonArray
                : settings?[set == 0 ? "Routine" : "RoutineAlt"] as JsonArray;
        }

        private static int DelayOf(JsonObject? settings) =>
            (settings?["delay"] ?? settings?["Delay"]) is JsonValue value && value.TryGetValue<double>(out var milliseconds)
                ? (int)Math.Clamp(milliseconds, 0, StepGroups.MaxDelayMs)
                : 0;

        /// <summary>The Multimedia action's choice (actionIdx): play/pause, next, previous, mute, volume up, volume down.</summary>
        private static string MediaAction(JsonObject? settings) =>
            (settings?["actionIdx"] is JsonValue value && value.TryGetValue<int>(out var index) ? index : 0) switch
            {
                1 => "media.next",
                2 => "media.previous",
                3 => "media.mute",
                4 => "media.volumeup",
                5 => "media.volumedown",
                _ => "media.playpause",
            };

        private static (string, string)[] Pair(string key, string? value) => value is { Length: > 0 } ? [(key, value)] : [];

        private ControlBinding Steps(PhysicalControl control, ControlAppearance appearance, ProfileActionKind kind, string layoutId, params (JsonArray? Routine, string? Group)[] sets)
        {
            var steps = new List<MultiActionStep>();
            foreach (var (routine, group) in sets)
            {
                // The app has waits as steps of their own; here a step has the wait before it.
                var wait = 0;
                foreach (var step in (routine ?? []).OfType<JsonObject>())
                {
                    var uuid = Text(step, "UUID") ?? string.Empty;
                    var settings = step["Settings"] as JsonObject;
                    if (uuid == DelayUuid)
                    {
                        wait = Math.Min(wait + DelayOf(settings), StepGroups.MaxDelayMs);
                    }
                    else if (uuid is HotkeyUuid or HotkeySwitchUuid)
                    {
                        var keys = ReadHotkeys(settings);
                        foreach (var key in uuid == HotkeySwitchUuid ? keys.Take(1) : keys)
                        {
                            Add(Reference(System, "system.hotkey", HotkeySettings(key)));
                        }

                        if (keys.Count == 0)
                        {
                            Add(Reference(System, "system.hotkey", []));
                        }
                    }
                    else if (MapAction(uuid, settings, onDial: false) is { } mapped)
                    {
                        Note(mapped.Note);
                        Add(Reference(mapped.PluginId, mapped.ActionId, mapped.Settings));
                    }
                    else if (actions.FirstOrDefault(item => item.Id.Equals(uuid, StringComparison.OrdinalIgnoreCase)) is { CanBeMultiActionStep: true } plugin)
                    {
                        // Each step has settings of its own, also when the same action comes back in the Multi Action.
                        var name = (steps.Count + 1).ToString(CultureInfo.InvariantCulture);
                        _pluginSettings.Add(PluginSettings(layoutId, control, plugin.Id, settings, name));
                        Add(plugin.ToActionReference(plugin.DefaultSettings.With(Core.Plugins.StepInstance.Key, name)));
                    }
                    else
                    {
                        var name = Text(step, "Name") is { Length: > 0 } stepName ? stepName : uuid;
                        _unavailable.Add(name);
                        if (NoteUnavailable(step, uuid) is { } use && !IsAppAction(uuid) && !actions.Any(item => item.Id.Equals(uuid, StringComparison.OrdinalIgnoreCase)))
                        {
                            // Skipped until its plugin is installed, then it runs with the settings it had.
                            var pluginId = PluginIdOf(use) ?? uuid;
                            var stepId = (steps.Count + 1).ToString(CultureInfo.InvariantCulture);
                            _pluginSettings.Add(PluginSettings(layoutId, control, uuid, settings, stepId));
                            _notes.Add($"Its step “{name}” needs the {use.PluginName ?? pluginId} plugin.");
                            Add(new ActionReference(pluginId, use.PluginName ?? pluginId, uuid, name, InputCapabilities.None, OutputCapabilities.None,
                                ActionSettings.Empty.With(Core.Plugins.StepInstance.Key, stepId)));
                        }
                        else
                        {
                            _notes.Add($"Its step “{name}” isn't available in DeckHost and is left out.");
                        }
                    }
                }

                void Add(ActionReference reference)
                {
                    steps.Add(new MultiActionStep(steps.Count, reference) { Group = group, DelayMs = wait });
                    wait = 0;
                }
            }

            return Scaffold(control, appearance, kind, steps);
        }

        /// <summary>Keeps an unmapped action with the plugin its <c>Plugin</c> object names (Stream Deck 6 profiles).</summary>
        private StreamDeckActionUse? NoteUnavailable(JsonObject action, string uuid)
        {
            if (uuid.Length == 0)
            {
                return null;
            }

            var plugin = action["Plugin"] as JsonObject;
            var use = new StreamDeckActionUse(uuid, Text(plugin, "UUID"), Text(plugin, "Name"));
            _unavailableActions.Add(use);
            return use;
        }

        private ControlBinding Single(PhysicalControl control, ControlAppearance appearance, string pluginId, string actionId, params (string, string)[] settings) =>
            new(control.Id, ProfileActionKind.Single, Reference(pluginId, actionId, settings), appearance, []);

        private ActionReference Reference(string pluginId, string actionId, (string, string)[] settings)
        {
            var item = actions.FirstOrDefault(candidate => candidate.PluginId == pluginId && candidate.Id == actionId);
            var values = new ActionSettings((item?.DefaultSettings ?? ActionSettings.Empty)
                .Where(pair => !settings.Any(setting => setting.Item1 == pair.Key))
                .Concat(settings.Select(static setting => new KeyValuePair<string, string>(setting.Item1, setting.Item2))));
            return item is not null
                ? item.ToActionReference(values)
                : new ActionReference(pluginId, pluginId, actionId, actionId, InputCapabilities.None, OutputCapabilities.None, values);
        }

        /// <summary>The key's title and image (of its current state), the image unpacked next to the profile.</summary>
        private ControlAppearance Appearance(JsonObject action, string layoutFolder)
        {
            var states = action["States"] as JsonArray;
            var stateIndex = action["State"] is JsonValue value && value.TryGetValue<int>(out var index) ? index : 0;
            var state = states is { Count: > 0 } ? states[Math.Clamp(stateIndex, 0, states.Count - 1)] as JsonObject : null;
            var title = Text(state, "Title");
            var showTitle = Text(state, "TitleShow") is not "off" and not "false" && !(state?["ShowTitle"] is JsonValue shown && shown.TryGetValue<bool>(out var show) && !show);
            return new ControlAppearance(showTitle && !string.IsNullOrWhiteSpace(title) ? title : null, Unpack(Text(state, "Image"), layoutFolder));
        }

        private string? Unpack(string? image, string layoutFolder)
        {
            if (string.IsNullOrWhiteSpace(image) || image.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var relative = image.Replace('\\', '/').TrimStart('/');
            var entry = _streamDock is not null ? FindStreamDockImage(relative, layoutFolder) : zip.GetEntry(layoutFolder + relative)
                        ?? zip.Entries.FirstOrDefault(candidate => candidate.FullName.StartsWith(layoutFolder, StringComparison.OrdinalIgnoreCase) &&
                                                                   candidate.FullName.EndsWith("/" + relative, StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > Core.Plugins.StoreMedia.MaxImageBytes)
            {
                return null;
            }

            Directory.CreateDirectory(_assets);
            var target = Path.Combine(_assets, $"{zip.Entries.IndexOf(entry):D4}{Path.GetExtension(entry.Name).ToLowerInvariant()}");
            if (!File.Exists(target))
            {
                entry.ExtractToFile(target);
            }

            return target;
        }

        /// <summary>A picture by its name, in the page's Images or else the profile's; a name with a folder is one of the app's own icons.</summary>
        private ZipArchiveEntry? FindStreamDockImage(string name, string layoutFolder) => name.Contains('/', StringComparison.Ordinal)
            ? null
            : new[] { layoutFolder, _profileFolder }
                .Select(folder => zip.Entries.FirstOrDefault(entry => entry.FullName.Equals($"{folder}Images/{name}", StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(static entry => entry is not null);

        private static JsonObject? ReadJson(ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            return JsonNode.Parse(stream) as JsonObject;
        }

        private static string FolderOf(string entryPath)
        {
            var slash = entryPath.LastIndexOf('/');
            return slash < 0 ? string.Empty : entryPath[..(slash + 1)];
        }
    }
}
