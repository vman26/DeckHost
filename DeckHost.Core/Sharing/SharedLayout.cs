using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeckHost.Contracts.Models;

namespace DeckHost.Core.Sharing;

/// <summary>A shared layout that can't be used.</summary>
public sealed class SharedLayoutException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A page or profile someone shared: one JSON file in the <c>deckhost-plugins</c> repository (<c>layouts/&lt;id&gt;.json</c>). It has
/// no files of the maker's computer: pictures are left out and icons are inside as SVG texts. <see cref="LayoutCleaner"/> makes
/// one, <see cref="SharedLayoutReader"/> checks one that came from somewhere else.
/// </summary>
public sealed partial record SharedLayout
{
    public const string FormatName = "deckhost-layout";
    public const int CurrentVersion = 1;

    /// <summary>Where icons are in <see cref="Icons"/>: an icon path of a control starts with this.</summary>
    public const string IconFolder = "icons/";

    /// <summary>What starts a layout written as one line of text (<see cref="ToCode"/>).</summary>
    public const string CodePrefix = "DHL1:";

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Format { get; init; } = FormatName;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Its file name in the repository; given when it is accepted.</summary>
    public string? Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    /// <summary>The system it was made on (windows, macos, linux): its keyboard shortcuts are the ones there.</summary>
    public string? MadeOn { get; init; }

    /// <summary>The kind of device it was made on, for example "MiraBox N4 Pro".</summary>
    public string? Device { get; init; }

    /// <summary>Keys per row on that device, so keys keep their place on another one.</summary>
    public int? Columns { get; init; }

    /// <summary>The first page, then its other pages and folders.</summary>
    public IReadOnlyList<DeviceProfile> Layouts { get; init; } = [];

    /// <summary>The shared workflows its keys run.</summary>
    public IReadOnlyList<Workflow>? SharedWorkflows { get; init; }

    /// <summary>The icons its keys use, SVG texts by their path (<see cref="IconFolder"/>).</summary>
    public IReadOnlyDictionary<string, string>? Icons { get; init; }

    /// <summary>Whether it is more than one page: it then becomes a profile, or several pages.</summary>
    [JsonIgnore]
    public bool HasMorePages => Layouts.Any(static layout => layout.Kind == ProfileKinds.Page);

    [JsonIgnore]
    public IEnumerable<ControlBinding> Bindings => Layouts.SelectMany(static layout => layout.Bindings);

    /// <summary>Where the icon "mdi/microphone" is in <see cref="Icons"/>; its set's name stays, since that says who made it.</summary>
    public static string IconPathOf(string name) => $"{IconFolder}{name}.svg";

    /// <summary>Whether a path is one <see cref="IconPathOf"/> makes, and nothing else (no "..").</summary>
    public static bool IsIconPath(string path) => IconPath().IsMatch(path);

    [System.Text.RegularExpressions.GeneratedRegex(@"^icons/[A-Za-z0-9_-]{1,60}/[A-Za-z0-9_-]{1,80}\.svg\z")]
    private static partial System.Text.RegularExpressions.Regex IconPath();

    /// <summary>The layout as one line of text, small enough for a form on a web page.</summary>
    public string ToCode()
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(zlib, this, Json);
        }

        return CodePrefix + System.Buffers.Text.Base64Url.EncodeToString(packed.ToArray());
    }
}
