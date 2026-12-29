using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeckHost.Core.StreamDeck;

/// <summary>
/// What a dial action asked to show on its part of the touch strip: the layout it picked
/// (setFeedbackLayout) and what it sent for the layout's items (setFeedback). Updates are partial,
/// so each one is merged into the previous state. Immutable: the plugin's connection makes a new
/// one while the host draws the old one.
/// </summary>
/// <param name="Layout">The layout the plugin set while running; null uses the manifest's.</param>
/// <param name="Items">The properties sent per item, by the item's key; a plain value is its <c>value</c>.</param>
internal sealed record DialFeedback(string? Layout = null, IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>>? Items = null)
{
    internal const string ValueProperty = "value";

    private static readonly JsonElement Nothing = JsonSerializer.SerializeToElement<object?>(null);

    public static DialFeedback Merge(DialFeedback? current, JsonObject? payload)
    {
        current ??= new DialFeedback();
        if (payload is null || payload.Count == 0)
        {
            return current;
        }

        var items = Copy(current.Items);
        foreach (var (key, node) in payload)
        {
            // An item is its value, or an object with the value and other properties (color, opacity, ...).
            var properties = items.TryGetValue(key, out var known) ? new Dictionary<string, JsonElement>(known) : [];
            if (node is JsonObject update)
            {
                foreach (var (name, value) in update)
                {
                    properties[name] = value is null ? Nothing : value.Deserialize<JsonElement>();
                }
            }
            else
            {
                properties[ValueProperty] = node is null ? Nothing : node.Deserialize<JsonElement>();
            }

            items[key] = properties;
        }

        return current with { Items = items };
    }

    /// <summary>
    /// Switches to another layout. The values stay for the items both have (plugins send values and
    /// layout in either order); colors and other looks belong to the layout before and go. Setting
    /// the same layout again changes nothing, so the strip doesn't flicker.
    /// </summary>
    public DialFeedback WithLayout(string? layout)
    {
        if (string.Equals(layout, Layout, StringComparison.Ordinal))
        {
            return this;
        }

        var items = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>(StringComparer.Ordinal);
        foreach (var (key, properties) in Copy(Items))
        {
            if (properties.TryGetValue(ValueProperty, out var value))
            {
                items[key] = new Dictionary<string, JsonElement> { [ValueProperty] = value };
            }
        }

        return new DialFeedback(layout, items);
    }

    /// <summary>Forgets an item's value: a later setTitle replaces the title sent with setFeedback.</summary>
    public DialFeedback WithoutValue(string key)
    {
        if (Items is null || !Items.TryGetValue(key, out var properties) || !properties.ContainsKey(ValueProperty))
        {
            return this;
        }

        var items = Copy(Items);
        items[key] = properties.Where(static property => property.Key != ValueProperty).ToDictionary();
        return this with { Items = items };
    }

    /// <summary>Without the values longer than <paramref name="length"/> (big pictures), to keep on disk.</summary>
    public DialFeedback WithoutLongValues(int length) => Items is null
        ? this
        : this with
        {
            Items = Items.ToDictionary(
                static item => item.Key,
                item => (IReadOnlyDictionary<string, JsonElement>)item.Value.Where(property => property.Value.ValueKind != JsonValueKind.String || property.Value.GetString()!.Length <= length).ToDictionary()),
        };

    private static Dictionary<string, IReadOnlyDictionary<string, JsonElement>> Copy(IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>>? items) =>
        items is null ? new(StringComparer.Ordinal) : new(items, StringComparer.Ordinal);
}
