using SkiaSharp;
using System.Globalization;
using System.Text.Json;

namespace DeckHost.Core.StreamDeck;

/// <summary>How a bar is drawn (the layout's <c>subtype</c>).</summary>
internal enum DialBarShape
{
    Rectangle = 0,

    /// <summary>Filled from the middle out: a balance, a pan.</summary>
    DoubleRectangle = 1,

    /// <summary>Gets higher to the right.</summary>
    Trapezoid = 2,

    /// <summary>Gets higher from the middle out, and is filled from there.</summary>
    DoubleTrapezoid = 3,

    /// <summary>With round ends (the default).</summary>
    Groove = 4,
}

internal enum DialTextOverflow
{
    Clip,
    Ellipsis,
    Fade,
}

/// <summary>One color, or a gradient from left to right.</summary>
internal sealed record DialBrush(SKColor[] Colors, float[] Positions)
{
    public static DialBrush Solid(SKColor color) => new([color], [0f]);

    /// <summary>A named color, #hex, or a gradient as <c>offset:color,offset:color</c>; null for anything else.</summary>
    public static DialBrush? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (!text.Contains(':'))
        {
            return ParseColor(text) is { } color ? Solid(color) : null;
        }

        var stops = new List<(float Offset, SKColor Color)>();
        foreach (var stop in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = stop.Split(':', 2);
            if (parts.Length != 2 || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var offset) || ParseColor(parts[1]) is not { } color)
            {
                return null;
            }

            stops.Add((Math.Clamp(offset, 0f, 1f), color));
        }

        var ordered = stops.OrderBy(static stop => stop.Offset).ToList();
        return ordered.Count == 0 ? null : new DialBrush([.. ordered.Select(static stop => stop.Color)], [.. ordered.Select(static stop => stop.Offset)]);
    }

    internal static SKColor? ParseColor(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.StartsWith('#'))
        {
            return SKColor.TryParse(text, out var hex) ? hex : null;
        }

        var named = System.Drawing.Color.FromName(text);
        return named is { IsKnownColor: true, IsSystemColor: false } ? new SKColor((uint)named.ToArgb()) : null;
    }
}

/// <summary>A layout item with everything the plugin sent for it, ready to draw. Lengths are in the layout's pixels.</summary>
internal sealed record DialItem(string Key, string Type, SKRect Rect)
{
    public double Order { get; init; }

    public bool Enabled { get; init; } = true;

    public float Opacity { get; init; } = 1f;

    public DialBrush? Background { get; init; }

    /// <summary>The text of a text item, or where a pixmap's picture comes from; null when nothing gave one.</summary>
    public string? Value { get; init; }

    /// <summary>The value was sent by the plugin (not the layout's default).</summary>
    public bool ValueSent { get; init; }

    /// <summary>A pixmap's encoded picture (PNG, JPG, ...).</summary>
    public byte[]? Picture { get; init; }

    /// <summary>How full a bar is, 0..1; null hides it (the plugin sent null).</summary>
    public double? Level { get; init; }

    public DialBarShape Shape { get; init; } = DialBarShape.Groove;

    public DialBrush? BarBackground { get; init; }

    public DialBrush? BarFill { get; init; }

    public SKColor? BarBorder { get; init; }

    public float BorderWidth { get; init; } = 2f;

    /// <summary>Height of the triangle under a gradient bar.</summary>
    public float MarkerHeight { get; init; } = 10f;

    public SKTextAlign Alignment { get; init; } = SKTextAlign.Center;

    public SKColor? Color { get; init; }

    public float FontSize { get; init; } = 16f;

    public int FontWeight { get; init; } = 400;

    public DialTextOverflow Overflow { get; init; } = DialTextOverflow.Ellipsis;
}

/// <summary>A layout filled with what the plugin sent.</summary>
internal sealed record DialScene(DialLayout Layout, IReadOnlyList<DialItem> Items)
{
    /// <summary>Pictures are rendered from SVG at this many pixels per layout pixel, so they stay sharp on larger touch zones.</summary>
    private const float SvgScale = 2f;

    /// <param name="loadPicture">Reads a pixmap's value (a data: URL, SVG text or a file in the plugin's folder), given the size its longest side is drawn at.</param>
    /// <param name="previous">The scene before: pictures that didn't change are taken from it instead of decoded again (a dial's bar moves with every tick, its icon doesn't).</param>
    public static DialScene Create(DialLayout layout, DialFeedback? feedback, Func<string, int, byte[]?> loadPicture, DialScene? previous = null) =>
        new(layout, [.. layout.Items.Select(item => CreateItem(item, feedback?.Items?.GetValueOrDefault(item.Key), loadPicture, previous)).OrderBy(static item => item.Order)]);

    private static DialItem CreateItem(DialLayoutItem item, IReadOnlyDictionary<string, JsonElement>? sent, Func<string, int, byte[]?> loadPicture, DialScene? previous)
    {
        JsonElement? Property(string name) =>
            sent is not null && sent.TryGetValue(name, out var update) ? update :
            item.Properties.TryGetValue(name, out var initial) ? initial : null;
        JsonElement? Inner(string name, string inner) =>
            Member(sent?.GetValueOrDefault(name), inner) ?? Member(item.Properties.GetValueOrDefault(name), inner);

        var value = Property(DialFeedback.ValueProperty);
        var result = new DialItem(item.Key, item.Type, item.Rect)
        {
            Order = Number(Property("zOrder")) ?? 0,
            Enabled = Property("enabled")?.ValueKind != JsonValueKind.False,
            Opacity = (float)Math.Clamp(Number(Property("opacity")) ?? 1, 0, 1),
            Background = DialBrush.Parse(Text(Property("background"))),
        };

        switch (item.Type)
        {
            case DialItemTypes.Text:
                return result with
                {
                    Value = Text(value),
                    ValueSent = sent is not null && sent.TryGetValue(DialFeedback.ValueProperty, out var text) && Text(text) is not null,
                    Alignment = Text(Property("alignment")) switch
                    {
                        "left" => SKTextAlign.Left,
                        "right" => SKTextAlign.Right,
                        _ => SKTextAlign.Center,
                    },
                    Color = DialBrush.ParseColor(Text(Property("color"))),
                    FontSize = (float)Math.Clamp(Number(Inner("font", "size")) ?? 16, 1, 200),
                    FontWeight = (int)Math.Clamp(Number(Inner("font", "weight")) ?? 400, 100, 1000),
                    Overflow = Text(Property("text-overflow")) switch
                    {
                        "clip" => DialTextOverflow.Clip,
                        "fade" => DialTextOverflow.Fade,
                        // Stream Deck clips by default; an ellipsis shows that there is more.
                        _ => DialTextOverflow.Ellipsis,
                    },
                };

            case DialItemTypes.Pixmap:
                var source = Text(value);
                return result with
                {
                    Value = source,
                    Picture = string.IsNullOrWhiteSpace(source) ? null :
                        previous?.Items.FirstOrDefault(known => known.Key == item.Key && known.Rect == item.Rect && known.Value == source) is { } same ? same.Picture :
                        loadPicture(source, (int)Math.Ceiling(Math.Max(item.Rect.Width, item.Rect.Height) * SvgScale)),
                };

            default:
                var minimum = Number(Inner("range", "min")) ?? 0;
                var maximum = Number(Inner("range", "max")) ?? 100;
                return result with
                {
                    Level = value is { ValueKind: JsonValueKind.Null } || maximum <= minimum ? null : Math.Clamp(((Number(value) ?? minimum) - minimum) / (maximum - minimum), 0, 1),
                    Shape = Number(Property("subtype")) is >= 0 and <= 4 and var shape ? (DialBarShape)(int)shape : DialBarShape.Groove,
                    BarBackground = DialBrush.Parse(Text(Property("bar_bg_c"))),
                    BarFill = DialBrush.Parse(Text(Property("bar_fill_c"))),
                    BarBorder = DialBrush.ParseColor(Text(Property("bar_border_c"))),
                    BorderWidth = (float)Math.Clamp(Number(Property("border_w")) ?? 2, 0, 50),
                    MarkerHeight = (float)Math.Clamp(Number(Property("bar_h")) ?? 10, 0, item.Rect.Height),
                };
        }
    }

    private static JsonElement? Member(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(name, out var member) ? member : null;

    private static string? Text(JsonElement? element) => element?.ValueKind switch
    {
        JsonValueKind.String => element.Value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.Value.GetRawText(),
        _ => null,
    };

    private static double? Number(JsonElement? element) => element?.ValueKind switch
    {
        JsonValueKind.Number => element.Value.GetDouble(),
        JsonValueKind.String when double.TryParse(element.Value.GetString()!.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) => number,
        _ => null,
    };
}
