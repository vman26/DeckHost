using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeckHost.App.Profiles;

/// <summary>A profile the StreamDock app keeps on this computer.</summary>
/// <param name="Folder">Its <c>&lt;id&gt;.sdProfile</c> folder, which <see cref="StreamDeckProfileImporter"/> reads as it reads an exported file.</param>
/// <param name="Device">The model it was made on, as the app calls it (<c>VSDN4Pro</c>); empty when the app doesn't say.</param>
/// <param name="Pages">How many pages it has.</param>
public sealed record StreamDockInstalledProfile(string Name, string Folder, string Device, int Pages);

/// <summary>
/// What the profiles of the StreamDock app (MiraBox, Ajazz and other brands; <c>.streamDockProfile</c>) do differently from
/// Stream Deck's: where a key is on the device, and how its Multi Actions, folders and pages are written.
/// <see cref="Rewrite"/> turns those into Stream Deck's, so <see cref="StreamDeckProfileImporter"/> reads both the same way;
/// <see cref="StreamDockActions"/> has the app's own actions. There is no official description of the format: this follows
/// profiles and findings other projects published.
/// </summary>
internal static class StreamDockProfile
{
    public const string Extension = ".streamDockProfile";

    private const string AppPrefix = "com.hotspot.streamdock.";
    private const string FolderExtension = ".sdProfile";
    private const string Manifest = "manifest.json";
    private const string Images = "Images";
    private const string TouchStrip = "touchbar";
    private const int KeyRowsOfN4 = 2;
    private const int KeyColumnsOfN3 = 3;
    private const int ButtonColumnOfN3 = 5;

    /// <summary>The parts of the app: anything else under its prefix (weather, obsstudio, …) is a plugin.</summary>
    private static readonly string[] AppParts = ["system.", "multiactions.", "page.", "profile.", "device.", "quicktool.", "quickcontrol.", "hotkey.", "mouse.", "network.", "soundboard."];

    /// <summary>One of the app's own actions: nothing anybody can install.</summary>
    public static bool IsAppAction(string uuid) =>
        uuid.StartsWith(AppPrefix, StringComparison.OrdinalIgnoreCase) &&
        AppParts.Any(part => uuid.AsSpan(AppPrefix.Length).StartsWith(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a profile's manifest was written by the StreamDock app: it names the device in fields of its own.</summary>
    public static bool Wrote(JsonObject manifest) => manifest.ContainsKey("DeviceUUID") || manifest.ContainsKey("DeviceModel");

    // --- Where a key is -----------------------------------------------------------------------------------------------

    /// <summary>A key or dial of a page: the control it belongs on (null when this device has none) and its place in words.</summary>
    public sealed record Placed(JsonObject Action, PhysicalControl? Control, string Where);

    /// <summary>
    /// The actions of a page with the control each belongs on. The N4 models count their rows from below, under them the
    /// knobs; the N3 has its buttons and knobs in columns after the keys; the others count from the top left.
    /// </summary>
    /// <param name="device">The model the profile was made on (<c>DeviceUUID</c>).</param>
    public static IReadOnlyList<Placed> Place(JsonObject? actions, string device, IReadOnlyList<PhysicalControl> controls)
    {
        var result = new List<Placed>();
        var isN4 = device.Contains("N4", StringComparison.OrdinalIgnoreCase);
        var isN3 = device.Contains("N3", StringComparison.OrdinalIgnoreCase);
        var keys = controls.Where(static control => control.Type == ControlType.Key && !IsScreen(control)).ToList();
        var columns = Math.Max(1, keys.Count(key => Math.Abs(key.Bounds.Y - keys[0].Bounds.Y) < 0.5));

        foreach (var (place, node) in actions ?? [])
        {
            if (place.Equals(TouchStrip, StringComparison.OrdinalIgnoreCase))
            {
                var index = 0;
                foreach (var zone in (node as JsonArray ?? []).OfType<JsonObject>().Where(static zone => HasAction(zone)))
                {
                    Add(zone, NthOf(ControlType.TouchSurface, index, static control => control.Inputs.HasFlag(InputCapabilities.Press)), $"touch zone {index + 1}");
                    index++;
                }

                continue;
            }

            // "-1,-1" is a copy the app keeps for itself.
            if (node is not JsonObject action || !HasAction(action) || StreamDeckProfileImporter.ParsePlace(place) is not var (column, row))
            {
                continue;
            }

            var controller = action["Controller"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;
            if (isN4 && row == 0)
            {
                Dial(action, column);
            }
            else if (isN4)
            {
                Key(action, column, KeyRowsOfN4 - row);
            }
            else if (isN3 && column >= KeyColumnsOfN3)
            {
                if (column == ButtonColumnOfN3)
                {
                    Add(action, NthOf(ControlType.Button, row), $"button {row + 1}");
                }
                else
                {
                    // The big knob on top, then the two below it.
                    Dial(action, row == 0 ? 0 : column - KeyColumnsOfN3 + 1);
                }
            }
            else if (controller.Equals("Knob", StringComparison.OrdinalIgnoreCase))
            {
                Dial(action, column);
            }
            else if (controller.Equals("Information", StringComparison.OrdinalIgnoreCase) || controller.Equals("SecondaryScreen", StringComparison.OrdinalIgnoreCase))
            {
                Add(action, controls.Where(IsScreen).ElementAtOrDefault(row), $"small display {row + 1}");
            }
            else
            {
                Key(action, column, row);
            }
        }

        return result;

        void Dial(JsonObject action, int index) => Add(action, NthOf(ControlType.Encoder, index), $"dial {index + 1}");

        void Key(JsonObject action, int column, int row) =>
            Add(action, row >= 0 && column < columns ? keys.ElementAtOrDefault((row * columns) + column) : null, $"row {row + 1}, column {column + 1}");

        PhysicalControl? NthOf(ControlType type, int index, Func<PhysicalControl, bool>? where = null) =>
            controls.Where(control => control.Type == type && (where?.Invoke(control) ?? true)).ElementAtOrDefault(index);

        void Add(JsonObject action, PhysicalControl? control, string where) =>
            result.Add(new Placed(Rewrite(action), result.Any(other => other.Control is not null && other.Control == control) ? null : control, where));
    }

    private static bool IsScreen(PhysicalControl control) => control.Id.StartsWith("screen.", StringComparison.Ordinal);

    /// <summary>The app writes an empty object for a place without an action.</summary>
    private static bool HasAction(JsonObject action) => action["UUID"] is JsonValue value && value.TryGetValue<string>(out var uuid) && uuid.Length > 0;

    // --- In Stream Deck's words ---------------------------------------------------------------------------------------

    private const string StreamDeckPrefix = "com.elgato.streamdeck.";

    /// <summary>
    /// An action as the Stream Deck app would write it where the two apps have the same one; the others stay as they are.
    /// The steps of a Multi Action are straight on the action here and in sets there; the wait after a step is part of it
    /// here and a step of its own there; Go to page counts from 1 here and from 0 there.
    /// </summary>
    public static JsonObject Rewrite(JsonObject action)
    {
        var result = (JsonObject)action.DeepClone();
        var uuid = Text(result, "UUID");
        if (uuid is null || !uuid.StartsWith(AppPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        var name = uuid[AppPrefix.Length..];
        switch (name)
        {
            case "multiactions.routine":
                Become(name);
                result["Actions"] = new JsonArray(new JsonObject { ["Actions"] = StepsOf(result) });
                break;
            case "multiactions.toggle" when result["Actions"] is JsonArray { Count: 2 } turns:
                Become("multiactions.routine2");
                result["Actions"] = new JsonArray([.. turns.OfType<JsonObject>().Select(static turn => new JsonObject { ["Actions"] = new JsonArray(Rewrite(turn)) })]);
                break;
            case "multiactions.delay" or "profile.openchild" or "profile.backtoparent" or "page.next" or "page.previous" or "page.indicator":
                Become(name);
                break;
            case "page.goto":
                Become(name);
                if (result["Settings"] is JsonObject settings)
                {
                    if (Number(settings["PageIndex"]) is { } page)
                    {
                        settings["PageIndex"] = page - 1;
                    }
                }

                break;
        }

        return result;

        void Become(string streamDeckName) => result["UUID"] = StreamDeckPrefix + streamDeckName;
    }

    private static JsonArray StepsOf(JsonObject action)
    {
        var steps = new JsonArray();
        foreach (var step in (action["Actions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            steps.Add(Rewrite(step));
            if (Number(((step["MultiActionDelays"] ?? step["Settings"]?["MultiActionDelays"]) as JsonObject)?["Delay2"]) is > 0 and var wait)
            {
                steps.Add(new JsonObject { ["UUID"] = StreamDeckPrefix + "multiactions.delay", ["Settings"] = new JsonObject { ["delay"] = (double)wait } });
            }
        }

        return steps;
    }

    internal static string? Text(JsonObject? json, string key) => json?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>A whole number, which the app writes as a number or as text.</summary>
    internal static int? Number(JsonNode? node) =>
        node is not JsonValue value ? null
        : value.TryGetValue<double>(out var number) ? (int)Math.Clamp(number, int.MinValue, int.MaxValue)
        : value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed
        : null;

    // --- The app's own folder -----------------------------------------------------------------------------------------

    /// <summary>Where the StreamDock app keeps its profiles (Windows and macOS; there is none for Linux).</summary>
    public static IReadOnlyList<string> Folders { get; } =
    [
        .. new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(static folder => Environment.GetFolderPath(folder))
            .Where(static folder => folder.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Select(static folder => Path.Combine(folder, "HotSpot", "StreamDock", "profiles")),
    ];

    /// <summary>The profiles in the app's folders, by name. One that can't be read is left out.</summary>
    public static IReadOnlyList<StreamDockInstalledProfile> FindInstalled(IEnumerable<string> folders)
    {
        var found = new List<StreamDockInstalledProfile>();
        foreach (var folder in folders)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    found.AddRange(Directory.EnumerateDirectories(folder, "*" + FolderExtension).Select(ReadInstalled).OfType<StreamDockInstalledProfile>());
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not ours to read: the user can still export the profile and choose the file.
            }
        }

        return [.. found.OrderBy(static profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(static profile => profile.Device, StringComparer.Ordinal)];
    }

    private static StreamDockInstalledProfile? ReadInstalled(string folder)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(folder, Manifest));
            if (JsonNode.Parse(stream) is not JsonObject manifest)
            {
                return null;
            }

            var name = Text(manifest, "Name") is { Length: > 0 } text ? text : Path.GetFileNameWithoutExtension(folder);
            var pages = (manifest["Pages"] as JsonObject)?["Pages"] as JsonArray;
            return new StreamDockInstalledProfile(name, folder, Text(manifest, "DeviceUUID") ?? string.Empty, Math.Max(1, pages?.Count ?? 0));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A profile's folder as the file the app would export: its manifests and pictures, in memory. The app's own backups
    /// (<c>manifest.json.A.bak</c>) stay out.
    /// </summary>
    public static Stream Pack(string folder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var isPicture = string.Equals(file.Directory?.Name, Images, StringComparison.OrdinalIgnoreCase) && file.Length <= Core.Plugins.StoreMedia.MaxImageBytes;
                if (isPicture || file.Name.Equals(Manifest, StringComparison.OrdinalIgnoreCase))
                {
                    zip.CreateEntryFromFile(file.FullName, $"{name}/{Path.GetRelativePath(folder, file.FullName).Replace('\\', '/')}", CompressionLevel.NoCompression);
                }
            }
        }

        stream.Position = 0;
        return stream;
    }
}
