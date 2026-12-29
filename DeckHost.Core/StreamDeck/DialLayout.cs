using SkiaSharp;
using System.Text.Json;

namespace DeckHost.Core.StreamDeck;

/// <summary>An item as a layout file defines it; its other properties are defaults setFeedback can change.</summary>
internal sealed record DialLayoutItem(string Key, string Type, SKRect Rect, IReadOnlyDictionary<string, JsonElement> Properties);

/// <summary>
/// A touch-strip layout: one of the six Stream Deck has built in (<c>$X1</c>, <c>$A0</c>, <c>$A1</c>,
/// <c>$B1</c>, <c>$B2</c>, <c>$C1</c>) or a JSON file in the plugin's folder.
/// See https://docs.elgato.com/streamdeck/sdk/references/layouts.
/// </summary>
internal sealed record DialLayout(string Id, SKSizeI Size, IReadOnlyList<DialLayoutItem> Items)
{
    /// <summary>One dial's part of a Stream Deck + touch strip.</summary>
    internal static readonly SKSizeI DialSize = new(200, 100);

    /// <summary>The Stream Deck Neo's info bar.</summary>
    internal static readonly SKSizeI InfoBarSize = new(232, 50);

    private const string InfoBarController = "Neo";

    private const string Title = """{ "key": "title", "type": "text", "rect": [16, 10, 136, 24], "zOrder": 1, "font": { "size": 16, "weight": 600 }, "alignment": "left" }""";
    private const string Icon = """{ "key": "icon", "type": "pixmap", "rect": [16, 40, 48, 48] }""";
    private const string Value = """{ "key": "value", "type": "text", "rect": [76, 40, 108, 32], "font": { "size": 24, "weight": 600 }, "alignment": "right" }""";

    // As Elgato's SDK documentation lists them (Dials & Touch Strip, Built-in Layouts).
    private static readonly Dictionary<string, DialLayout> BuiltIn = new[]
    {
        BuiltInLayout("$X1", Title, """{ "key": "icon", "type": "pixmap", "rect": [76, 40, 48, 48] }"""),
        BuiltInLayout("$A0",
            """{ "key": "full-canvas", "type": "pixmap", "rect": [0, 0, 200, 100] }""",
            Title,
            """{ "key": "canvas", "type": "pixmap", "rect": [16, 34, 136, 54], "zOrder": 1 }"""),
        BuiltInLayout("$A1", Title, Icon, Value),
        BuiltInLayout("$B1", Title, Icon, Value,
            """{ "key": "indicator", "type": "bar", "rect": [76, 74, 108, 12], "value": 0, "subtype": 4, "border_w": 0 }"""),
        BuiltInLayout("$B2", Title, Icon, Value,
            """{ "key": "indicator", "type": "gbar", "rect": [76, 74, 108, 20], "value": 0, "subtype": 4, "bar_h": 12, "border_w": 0, "bar_bg_c": "0:#ff0000,0.33:#a6d4ec,0.66:#f4b675,1:#00ff00" }"""),
        BuiltInLayout("$C1", Title,
            """{ "key": "icon1", "type": "pixmap", "rect": [16, 40, 24, 24] }""",
            """{ "key": "icon2", "type": "pixmap", "rect": [16, 68, 24, 24] }""",
            """{ "key": "indicator1", "type": "bar", "rect": [48, 46, 136, 12], "value": 0, "subtype": 4, "border_w": 0 }""",
            """{ "key": "indicator2", "type": "bar", "rect": [48, 74, 136, 12], "value": 0, "subtype": 4, "border_w": 0 }"""),
    }.ToDictionary(static layout => layout.Id, StringComparer.OrdinalIgnoreCase);

    public static DialLayout? FindBuiltIn(string? name) => name is not null && BuiltIn.TryGetValue(name, out var layout) ? layout : null;

    /// <summary>
    /// The built-in layout that has the items a plugin sends, for one that names no layout or one
    /// that can't be read: what it sends still shows.
    /// </summary>
    public static DialLayout BestFor(DialFeedback? feedback)
    {
        bool Has(string key) => feedback?.Items?.ContainsKey(key) ?? false;
        var name =
            Has("indicator") ? "$B1" :
            Has("value") ? "$A1" :
            Has("indicator1") || Has("indicator2") || Has("icon1") || Has("icon2") ? "$C1" :
            Has("canvas") || Has("full-canvas") ? "$A0" :
            "$X1";
        return BuiltIn[name];
    }

    /// <summary>
    /// Reads a layout file's JSON. Items without a key, a known type or a usable rect are left out; an item that
    /// sticks out or overlaps, which Stream Deck refuses, is just drawn. Null when nothing is left.
    /// </summary>
    public static DialLayout? Parse(string json, string id, string controller)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json.TrimStart('\uFEFF'), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var items = list.EnumerateArray().Select(ReadItem).OfType<DialLayoutItem>().ToList();
            return items.Count == 0 ? null : new DialLayout(id, IsInfoBar(controller) ? InfoBarSize : DialSize, items);
        }
    }

    internal static bool IsInfoBar(string controller) => string.Equals(controller, InfoBarController, StringComparison.OrdinalIgnoreCase);

    private static DialLayout BuiltInLayout(string id, params string[] items) =>
        Parse($$"""{ "items": [{{string.Join(',', items)}}] }""", id, "Encoder") ?? throw new InvalidOperationException($"Layout {id} is broken.");

    private static DialLayoutItem? ReadItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String ||
            !item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
            type.GetString() is not (DialItemTypes.Text or DialItemTypes.Pixmap or DialItemTypes.Bar or DialItemTypes.GradientBar) ||
            !item.TryGetProperty("rect", out var rect) || rect.ValueKind != JsonValueKind.Array || rect.GetArrayLength() != 4 ||
            rect.EnumerateArray().Any(static side => side.ValueKind != JsonValueKind.Number))
        {
            return null;
        }

        var sides = rect.EnumerateArray().Select(static side => side.GetSingle()).ToArray();
        return sides[2] <= 0 || sides[3] <= 0
            ? null
            : new DialLayoutItem(
                key.GetString()!,
                type.GetString()!,
                SKRect.Create(sides[0], sides[1], sides[2], sides[3]),
                item.EnumerateObject().DistinctBy(static property => property.Name).ToDictionary(static property => property.Name, static property => property.Value.Clone()));
    }
}

internal static class DialItemTypes
{
    public const string Text = "text";
    public const string Pixmap = "pixmap";
    public const string Bar = "bar";
    public const string GradientBar = "gbar";
}
