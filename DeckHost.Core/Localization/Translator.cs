using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace DeckHost.Core.Localization;

/// <summary>
/// The texts DeckHost shows, in the language of this run. Write texts in English and wrap them:
/// <c>T("Saved.")</c>, <c>T($"Removed {name}.")</c>, <c>Plural(count, $"{count} action", $"{count} actions")</c>.
/// The English text is the key in the translation files; without a translation it shows as written.
/// Texts in the views (<c>.axaml</c>) need nothing: <c>ViewTexts</c> translates them.
/// </summary>
/// <remarks>The language can change while DeckHost runs: the window is made again then. What outlives a window makes its texts when they are read, or keeps them in a <see cref="PerLanguage{T}"/>.</remarks>
public static class Translator
{
    /// <summary>The language in use, or null for English.</summary>
    public static Translation? Current { get; private set; }

    public static void Use(Translation? translation) => Current = translation;

    /// <summary>The text in the user's language. White space around it is kept and isn't part of the key.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? T(string? text)
    {
        if (Current is not { } translation || string.IsNullOrWhiteSpace(text) || translation.IsResult(text))
        {
            return text;
        }

        // The files hold every text as a format string, so a brace in one is written twice there.
        var (before, key, after) = Split(text);
        var hasBraces = key.AsSpan().ContainsAny('{', '}');
        var found = translation.Find(hasBraces ? Escape(key) : key);
        return found is null ? text : before + (found.AsSpan().ContainsAny('{', '}') ? Unescape(found) : found) + after;
    }

    /// <summary>A text with values in it: <c>T($"Removed {name}.")</c> has the key <c>Removed {0}.</c>.</summary>
    public static string T(TranslatableText text) => text.Format(static (translation, key) => translation.Find(key));

    /// <summary>A text that depends on a number: the language's own plural rule picks the form.</summary>
    /// <param name="one">The text for 1; its values must be the ones of <paramref name="many"/>, in the same order.</param>
    public static string Plural(long count, TranslatableText one, TranslatableText many) =>
        (count == 1 ? one : many).Format((translation, _) => translation.FindPlural(one.Key, count));

    /// <summary>
    /// A name used inside a sentence ("starts when double pressed"): lower case, except in German, whose nouns keep
    /// their capital.
    /// </summary>
    public static string InSentence(string text) =>
        Current is null ? text.ToLowerInvariant()
        : Current.Code.StartsWith("de", StringComparison.OrdinalIgnoreCase) || text.Length == 0 ? text
        : char.ToLower(text[0], CultureInfo.InvariantCulture) + text[1..];

    /// <summary>A numbered name from a device plugin ("Key 3") with its word translated.</summary>
    public static string Numbered(string name)
    {
        var space = name.LastIndexOf(' ');
        return Current is not null && space > 0 && int.TryParse(name.AsSpan(space + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? T(name[..space]) + name[space..]
            : T(name);
    }

    internal static (string Before, string Key, string After) Split(string text)
    {
        var key = text.Trim();
        var start = text.IndexOf(key, StringComparison.Ordinal);
        return (text[..start], key, text[(start + key.Length)..]);
    }

    internal static string Escape(string text) =>
        text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

    private static string Unescape(string text) =>
        text.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);
}

/// <summary>An interpolated text kept in its parts (<c>Removed {0}.</c> and its values), so it can be translated before the values go in.</summary>
[InterpolatedStringHandler]
public readonly struct TranslatableText(int literalLength, int formattedCount)
{
    private readonly StringBuilder _format = new(literalLength + (formattedCount * 4));
    private readonly List<object?> _values = new(formattedCount);

    internal string Key => Translator.Split(_format.ToString()).Key;

    public void AppendLiteral(string value) => _format.Append(Translator.Escape(value));

    public void AppendFormatted<T>(T value, int alignment = 0, string? format = null)
    {
        _format.Append('{').Append(_values.Count);
        if (alignment != 0)
        {
            _format.Append(',').Append(alignment);
        }

        if (!string.IsNullOrEmpty(format))
        {
            _format.Append(':').Append(format);
        }

        _format.Append('}');
        _values.Add(value);
    }

    public void AppendFormatted<T>(T value, string? format) => AppendFormatted(value, 0, format);

    internal string Format(Func<Translation, string, string?> find)
    {
        var (before, key, after) = Translator.Split(_format.ToString());
        var format = Translator.Current is { } translation && find(translation, key) is { } found ? found : key;
        return before + string.Format(CultureInfo.CurrentCulture, format, [.. _values]) + after;
    }
}
