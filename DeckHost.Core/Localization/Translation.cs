using System.Globalization;

namespace DeckHost.Core.Localization;

/// <summary>One language's texts, read from its <c>.po</c> file. Looking a text up gives null when it has no translation.</summary>
public sealed class Translation
{
    private readonly Dictionary<string, PoEntry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _results = new(ReferenceEqualityComparer.Instance);
    private readonly PluralRule _plurals;

    public Translation(string code, PoFile file)
    {
        Code = code;
        _plurals = PluralRule.Parse(file.HeaderValue("Plural-Forms"));
        foreach (var entry in file.Entries.Where(static entry => entry.IsTranslated && FindProblem(entry) is null))
        {
            _entries[entry.Source] = entry;
            _results.UnionWith(entry.Translations);
        }
    }

    /// <summary>The language's code (<c>de</c>, <c>pt-BR</c>).</summary>
    public string Code { get; }

    public string? Find(string source) => _entries.TryGetValue(source, out var entry) ? entry.Translations[0] : null;

    /// <summary>
    /// Whether a text is one of this language's translations (the very instance, not an equal one): it must not be
    /// looked up again. "Profiles" is "Profile" in German, which is also the English for "Profil".
    /// </summary>
    public bool IsResult(string text) => _results.Contains(text);

    public string? FindPlural(string source, long count) =>
        _entries.TryGetValue(source, out var entry) && entry.Plural is not null && _plurals.FormOf(count) is var form && form < entry.Translations.Count
            ? entry.Translations[form]
            : null;

    /// <summary>
    /// What makes a translation unusable: a placeholder (<c>{0}</c>) that the English text doesn't have, or one
    /// it has and the translation lost. Such a text shows in English instead of failing or dropping a name.
    /// </summary>
    public static string? FindProblem(PoEntry entry)
    {
        var expected = Placeholders(entry.Plural ?? entry.Source);
        for (var form = 0; form < entry.Translations.Count; form++)
        {
            var text = entry.Translations[form];
            if (text.Length == 0)
            {
                continue;
            }

            var actual = Placeholders(text);
            if (actual is null)
            {
                return "it has a { or } that isn't part of a placeholder such as {0} (write {{ for a brace)";
            }

            // A form for one may leave the count out ("one plugin").
            var wrong = entry.Plural is null
                ? expected is not null && !expected.SetEquals(actual)
                : expected is not null && !actual.IsSubsetOf(expected);
            if (wrong)
            {
                return $"its placeholders ({string.Join(", ", actual.Order())}) aren't those of the English text ({string.Join(", ", expected!.Order())})";
            }
        }

        return null;
    }

    /// <summary>The numbers of a text's placeholders; null when it isn't a valid format string.</summary>
    private static HashSet<int>? Placeholders(string text)
    {
        var numbers = new HashSet<int>();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('{' or '}'))
            {
                continue;
            }

            if (index + 1 < text.Length && text[index + 1] == text[index])
            {
                index++;
                continue;
            }

            var end = text[index] == '{' ? text.IndexOf('}', index) : -1;
            if (end < 0 || !int.TryParse(text[(index + 1)..end].Split(',', ':')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return null;
            }

            numbers.Add(number);
            index = end;
        }

        return numbers;
    }
}
