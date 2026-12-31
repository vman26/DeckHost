using DeckHost.Contracts.Models;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeckHost.Core.StreamDeck;

/// <summary>
/// manifest.json of an Elgato Stream Deck plugin (a "&lt;uuid&gt;.sdPlugin" folder).
/// Only the fields DeckHost uses are read; property names are matched case-insensitively.
/// </summary>
public sealed class StreamDeckManifest
{
    private const string FolderExtension = ".sdPlugin";

    private StreamDeckManifest(string directory, JsonObject json)
    {
        Directory = directory;
        var folder = Path.GetFileName(directory.TrimEnd('\\', '/'));
        Uuid = folder.EndsWith(FolderExtension, StringComparison.OrdinalIgnoreCase) ? UuidOf(directory) : Get(json, "UUID") ?? folder;
        Name = Get(json, "Name") ?? Uuid;
        Author = Get(json, "Author");
        Version = Get(json, "Version") ?? "1.0";
        Description = Get(json, "Description");
        Category = Get(json, "Category");
        Icon = Get(json, "Icon");
        Url = Get(json, "URL");
        PropertyInspectorPath = Get(json, "PropertyInspectorPath");
        DeviceNamespace = Get(json, "DeviceNamespace");
        NodeMajor = Find(json, "Nodejs") is JsonObject nodejs ? MajorOf(Find(nodejs, "Version")) : null;
        CodePath = SelectCodePath(json, out var unsupported);
        UnsupportedReason = unsupported;
        Platforms = Plugins.PluginPlatforms.From(Find(json, "OS"));

        foreach (var node in GetArray(json, "Actions"))
        {
            if (node is JsonObject action && Get(action, "UUID") is { } uuid)
            {
                Actions.Add(new StreamDeckActionManifest(
                    uuid,
                    Get(action, "Name") ?? uuid,
                    Get(action, "Tooltip"),
                    Get(action, "Icon"),
                    GetArray(action, "Controllers").Select(static controller => controller?.GetValue<string>() ?? string.Empty).Where(static c => c.Length > 0).DefaultIfEmpty("Keypad").ToArray(),
                    GetArray(action, "States").OfType<JsonObject>().Select(static state => new StreamDeckState(Get(state, "Image"), Get(state, "Title"))).ToArray(),
                    Get(action, "PropertyInspectorPath") ?? PropertyInspectorPath,
                    GetBool(action, "SupportedInMultiActions") ?? true,
                    GetBool(action, "VisibleInActionsList") ?? true)
                {
                    EncoderLayout = Find(action, "Encoder") is JsonObject encoder ? Get(encoder, "layout") : null,
                    EncoderIcon = Find(action, "Encoder") is JsonObject withIcon ? Get(withIcon, "Icon") : null,
                    EncoderBackground = Find(action, "Encoder") is JsonObject withBackground ? Get(withBackground, "background") : null,
                });
            }
        }
    }

    public string Directory { get; }

    public string Uuid { get; }

    public string Name { get; }

    public string? Author { get; }

    public string Version { get; }

    public string? Description { get; }

    public string? Category { get; }

    public string? Icon { get; }

    /// <summary>The plugin's website (the manifest's <c>URL</c>).</summary>
    public string? Url { get; }

    public string? PropertyInspectorPath { get; }

    /// <summary>
    /// OpenAction device plugins (OpenDeck's: Mirabox, Ajazz, ...) name the prefix of the ids of
    /// the devices they drive. Such a plugin has no actions: it registers devices and reports
    /// their input (<see cref="OpenActionDevicePlugin"/>).
    /// </summary>
    public string? DeviceNamespace { get; }

    public bool IsDevicePlugin => !string.IsNullOrWhiteSpace(DeviceNamespace);

    /// <summary>Path (relative to <see cref="Directory"/>) of the plugin program for this OS, or null.</summary>
    public string? CodePath { get; }

    /// <summary>The Node.js version it asks for (<c>Nodejs</c> → <c>Version</c>, such as "20"); null when it names none.</summary>
    public int? NodeMajor { get; }

    /// <summary>The plugin is a web page (run in a hidden browser) rather than a program.</summary>
    public bool IsHtml => CodePath is { } path &&
        (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));

    /// <summary>Why the plugin can't run here (wrong OS, HTML plugin, ...); null when it can.</summary>
    public string? UnsupportedReason { get; }

    /// <summary>The systems its <c>OS</c> list names (<see cref="Plugins.PluginPlatforms"/>); null when it lists none.</summary>
    public IReadOnlyList<string>? Platforms { get; }

    public List<StreamDeckActionManifest> Actions { get; } = [];

    /// <summary>How a manifest.json starts that the Elgato Marketplace encrypted (then a version byte and the data).</summary>
    private static ReadOnlySpan<byte> ProtectedHeader => "ELGATO"u8;

    /// <summary>Reads the manifest of a plugin folder.</summary>
    /// <exception cref="ProtectedPluginException">The Elgato Marketplace encrypted it (DRM).</exception>
    /// <exception cref="InvalidDataException">There is no manifest.json, or it isn't a JSON object.</exception>
    /// <exception cref="JsonException">It isn't valid JSON.</exception>
    public static StreamDeckManifest Load(string directory)
    {
        var path = Path.Combine(directory, "manifest.json");
        if (!File.Exists(path))
        {
            throw new InvalidDataException(T("manifest.json not found."));
        }

        if (IsProtected(path))
        {
            throw new ProtectedPluginException(UuidOf(directory));
        }

        var text = File.ReadAllText(path).TrimStart('﻿');
        if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject json)
        {
            throw new InvalidDataException(T("manifest.json is not a JSON object."));
        }

        // manifest.windows.json / manifest.macos.json / manifest.linux.json override fields.
        var osName = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        var overridePath = Path.Combine(directory, $"manifest.{osName}.json");
        if (File.Exists(overridePath) && JsonNode.Parse(File.ReadAllText(overridePath).TrimStart('﻿')) is JsonObject overrides)
        {
            foreach (var (key, value) in overrides)
            {
                json[key] = value?.DeepClone();
            }
        }

        return new StreamDeckManifest(directory, json);
    }

    /// <summary>Finds an image the way Stream Deck does: path without extension, @2x preferred.</summary>
    public string? ResolveImage(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var basePath = Path.Combine(Directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        foreach (var candidate in new[] { basePath + "@2x.png", basePath + ".png", basePath + ".svg", basePath, basePath + ".gif", basePath + ".jpg" })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsProtected(string manifestPath)
    {
        using var stream = File.OpenRead(manifestPath);
        Span<byte> start = stackalloc byte[ProtectedHeader.Length];
        return stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual(ProtectedHeader);
    }

    /// <summary>The plugin's id from its folder's name ("&lt;uuid&gt;.sdPlugin").</summary>
    private static string UuidOf(string directory)
    {
        var folder = Path.GetFileName(directory.TrimEnd('\\', '/'));
        return folder.EndsWith(FolderExtension, StringComparison.OrdinalIgnoreCase) ? folder[..^FolderExtension.Length] : folder;
    }

    private static string? SelectCodePath(JsonObject json, out string? unsupported)
    {
        unsupported = null;
        var platforms = GetArray(json, "OS").OfType<JsonObject>().Select(static os => Get(os, "Platform")?.ToLowerInvariant()).ToList();
        var current = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux";
        if (platforms.Count > 0 && !platforms.Contains(current))
        {
            var known = Plugins.PluginPlatforms.From(Find(json, "OS"));
            unsupported = known is null ? T($"Made for {string.Join(", ", platforms)} only.") : T($"Made for {Plugins.PluginPlatforms.List(known)} only.");
            return null;
        }

        var codePath = (OperatingSystem.IsWindows() ? Get(json, "CodePathWin") : OperatingSystem.IsMacOS() ? Get(json, "CodePathMac") : Get(json, "CodePathLin"))
            ?? Get(json, "CodePath");
        if (codePath is null)
        {
            unsupported = T("The manifest has no CodePath for this system.");
            return null;
        }

        // HTML plugins run in DeckHost's hidden browser (see IHtmlPluginHost).
        return codePath;
    }

    private static JsonNode? Find(JsonObject json, string name) =>
        json.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string? Get(JsonObject json, string name) => Find(json, name) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The first number of a version ("24", "20.5.1", or the number 20).</summary>
    private static int? MajorOf(JsonNode? version) =>
        version is JsonValue value && int.TryParse(value.ToString().Split('.')[0], System.Globalization.CultureInfo.InvariantCulture, out var major) ? major : null;

    private static bool? GetBool(JsonObject json, string name) => Find(json, name) is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static IEnumerable<JsonNode?> GetArray(JsonObject json, string name) => Find(json, name) as JsonArray ?? [];
}

/// <summary>
/// The Elgato Marketplace encrypted the plugin (DRM), so only Elgato's own app can read it. DeckHost
/// recognizes such a plugin to say so; it doesn't try to open it.
/// </summary>
public sealed class ProtectedPluginException(string pluginId) : IOException(
    T($"{pluginId} is locked by the Elgato Marketplace's copy protection (DRM), so only Elgato's Stream Deck app can open it. " +
    $"Look for the author's own download, on their website or GitHub, and install that file instead."))
{
    public string PluginId { get; } = pluginId;
}

public sealed record StreamDeckState(string? Image, string? Title);

public sealed record StreamDeckActionManifest(
    string Uuid,
    string Name,
    string? Tooltip,
    string? Icon,
    IReadOnlyList<string> Controllers,
    IReadOnlyList<StreamDeckState> States,
    string? PropertyInspectorPath,
    bool SupportedInMultiActions,
    bool VisibleInActionsList)
{
    /// <summary>The touch-strip layout of a dial action (<c>Encoder.layout</c>): a built-in one such as <c>$B1</c>, or a JSON file in the plugin's folder.</summary>
    public string? EncoderLayout { get; init; }

    /// <summary>The dial action's own icon (<c>Encoder.Icon</c>), without extension.</summary>
    public string? EncoderIcon { get; init; }

    /// <summary>The picture behind the dial action's layout (<c>Encoder.background</c>), without extension.</summary>
    public string? EncoderBackground { get; init; }

    public bool SupportsKeypad => Controllers.Contains("Keypad", StringComparer.OrdinalIgnoreCase);

    /// <summary>A dial action: Stream Deck's <c>Encoder</c>, or <c>Knob</c> as MiraBox StreamDock plugins say.</summary>
    public bool SupportsEncoder => Controllers.Contains("Encoder", StringComparer.OrdinalIgnoreCase) || Controllers.Contains("Knob", StringComparer.OrdinalIgnoreCase);

    /// <summary>The controller name the plugin uses for a dial (sent back in its events).</summary>
    public string EncoderController => Controllers.Contains("Encoder", StringComparer.OrdinalIgnoreCase) || !Controllers.Contains("Knob", StringComparer.OrdinalIgnoreCase) ? "Encoder" : "Knob";

    /// <summary>
    /// The controller the plugin is told for an instance on <paramref name="controlId"/>: a knob
    /// (<c>encoder.N</c>) is a dial when the action has one, anything else a key when it has one;
    /// otherwise the action's own first controller, so a dial action on a key or touch zone still
    /// runs as a dial and an information-display action (StreamDock's <c>Information</c>) as itself.
    /// </summary>
    public string ControllerFor(string controlId)
    {
        if (controlId.StartsWith("encoder.", StringComparison.Ordinal))
        {
            return SupportsEncoder ? EncoderController : SupportsKeypad ? "Keypad" : FirstController;
        }

        return SupportsKeypad ? "Keypad" : SupportsEncoder ? EncoderController : FirstController;
    }

    private string FirstController => Controllers.Count > 0 ? Controllers[0] : "Keypad";

    /// <summary>An action for a display that isn't a key or a dial (StreamDock's <c>Information</c>, the Neo's info bar).</summary>
    private bool SupportsInformationDisplay => Controllers.Any(static controller =>
        !controller.Equals("Keypad", StringComparison.OrdinalIgnoreCase) &&
        !controller.Equals("Encoder", StringComparison.OrdinalIgnoreCase) &&
        !controller.Equals("Knob", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the manifest lists a controller for this kind of control: a dial for a knob, a key for
    /// anything that can be pressed, an information display for a touch zone or an extra screen.
    /// </summary>
    public bool IsMadeFor(PhysicalControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control.Id.StartsWith("encoder.", StringComparison.Ordinal))
        {
            return SupportsEncoder;
        }

        var isInformationDisplay = control.Id.StartsWith("touch.", StringComparison.Ordinal) || control.Id.StartsWith("screen.", StringComparison.Ordinal);
        return (SupportsKeypad && control.Inputs.HasFlag(Contracts.Enums.InputCapabilities.Press)) ||
               (SupportsInformationDisplay && isInformationDisplay);
    }

    /// <summary>
    /// What doesn't work when this action is on <paramref name="control"/> because its plugin was made
    /// for another kind of control (see <see cref="ControllerFor"/>); null when it fits.
    /// </summary>
    public string? AdviceFor(PhysicalControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var controller = ControllerFor(control.Id);
        var onKnob = control.Id.StartsWith("encoder.", StringComparison.Ordinal);
        var onTouch = control.Id.StartsWith("touch.", StringComparison.Ordinal);
        var dial = controller is "Encoder" or "Knob";
        var advice = new List<string>();

        if (dial && !onKnob)
        {
            advice.Add(onTouch
                ? T("Made for dials: here it can't be turned. A tap works like touching its strip on a Stream Deck +.")
                : T("Made for dials: here it can't be turned. A press works like pressing the dial."));
        }
        else if (controller == "Keypad" && onKnob)
        {
            advice.Add(T("Made for keys: pressing this knob works, turning it does nothing."));
        }
        else if (controller == "Information")
        {
            advice.Add(T("Made for an information display: it shows its picture here, but may not react to presses or turns."));
        }
        else if (!dial && controller != "Keypad")
        {
            advice.Add(T($"Made for {controller} controls: it may not react to every input here."));
        }

        if (control.Outputs == Contracts.Enums.OutputCapabilities.None && !control.HasLinkedDisplay)
        {
            advice.Add(T("This control has no display, so its picture isn't shown."));
        }

        return advice.Count == 0 ? null : string.Join(' ', advice);
    }
}
