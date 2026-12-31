using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DeckHost.Core.Api;

/// <summary>
/// Hides what looks secret in settings DeckHost doesn't know the meaning of (a Stream Deck plugin's own). The name
/// decides, and so does a value with the form of a token. It is a guess, so plugins' shared settings, where
/// passwords and tokens usually are, aren't shown at all.
/// </summary>
public static partial class ApiSecrets
{
    /// <summary>Longer texts are pictures or data, not settings to read.</summary>
    private const int LongestText = 500;

    [GeneratedRegex("token|passw|pwd|secret|api_?-?key|access_?-?key|private|credential|auth|cookie|session|bearer|webhook|^pin$|^key$", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    // A JSON web token; a name and password in an address; a key or token in an address.
    [GeneratedRegex(@"eyJ[\w-]{10,}\.[\w-]+|://[^/\s:@]+:[^/\s@]+@|[?&][^=&\s]*(key|token|secret|sig|auth|password)[^=&\s]*=", RegexOptions.IgnoreCase)]
    private static partial Regex SecretValue();

    /// <summary>Whether a setting's name says that it holds a password, key or token.</summary>
    internal static bool IsSecretName(string name) => SecretName().IsMatch(name);

    /// <summary>Whether a text has the form of a token, or an address with a password or key in it.</summary>
    internal static bool IsSecretValue(string value) => SecretValue().IsMatch(value);

    public static JsonObject Hide(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var visible = new JsonObject();
        foreach (var (name, value) in settings)
        {
            visible[name] = value is not null && SecretName().IsMatch(name) ? HideAll(value) : Look(value);
        }

        return visible;
    }

    private static JsonNode? Look(JsonNode? value) => value switch
    {
        JsonObject nested => Hide(nested),
        JsonArray list => new JsonArray([.. list.Select(Look)]),
        JsonValue text when text.GetValueKind() == JsonValueKind.String => LookAt(text.GetValue<string>()),
        _ => value?.DeepClone(),
    };

    private static JsonNode LookAt(string text)
    {
        // Some plugins keep their settings as JSON in a text.
        if (text.TrimStart() is ['{' or '[', ..])
        {
            try
            {
                if (JsonNode.Parse(text) is { } nested)
                {
                    return Look(nested)!;
                }
            }
            catch (JsonException)
            {
                // Just a text.
            }
        }

        return SecretValue().IsMatch(text) ? ApiText.Hidden : text.Length > LongestText ? text[..LongestText] + "…" : text;
    }

    /// <summary>An empty value says that nothing is filled in, and true or false gives nothing away.</summary>
    private static JsonNode? HideAll(JsonNode value) => value switch
    {
        JsonValue plain when plain.GetValueKind() is JsonValueKind.True or JsonValueKind.False => plain.DeepClone(),
        JsonValue text when text.GetValueKind() == JsonValueKind.String && text.GetValue<string>().Length == 0 => string.Empty,
        _ => ApiText.Hidden,
    };
}
