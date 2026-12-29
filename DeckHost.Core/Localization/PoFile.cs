using System.Text;

namespace DeckHost.Core.Localization;

/// <summary>One text of a translation file: the English text, its translation(s) and the notes for translators.</summary>
/// <param name="Source">The English text (<c>msgid</c>).</param>
/// <param name="Plural">The English text for more than one (<c>msgid_plural</c>), or null.</param>
/// <param name="Translations">The translation, or one per plural form; empty strings while it isn't translated.</param>
public sealed record PoEntry(string Source, string? Plural, IReadOnlyList<string> Translations)
{
    /// <summary>Notes made from the code (<c>#.</c>): what a placeholder stands for.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The files that use the text (<c>#:</c>).</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>A translator's own comments (<c>#</c>).</summary>
    public IReadOnlyList<string> Comments { get; init; } = [];

    /// <summary>Marked as needing another look (<c>#, fuzzy</c>): not shown in the app until a translator confirms it.</summary>
    public bool IsFuzzy { get; init; }

    public bool IsTranslated => !IsFuzzy && Translations.Count > 0 && Translations.All(static text => text.Length > 0);
}

/// <summary>
/// A gettext <c>.po</c> file: the format translation tools (Poedit, Weblate, Lokalize) open directly.
/// The English text is the key, so a text without a translation shows in English.
/// </summary>
public sealed class PoFile
{
    /// <summary>The header fields (<c>Language</c>, <c>Plural-Forms</c>…), in the file's order.</summary>
    public List<KeyValuePair<string, string>> Header { get; } = [];

    /// <summary>The comment lines at the top of the file, without their <c>#</c>.</summary>
    public List<string> HeaderComments { get; } = [];

    public List<PoEntry> Entries { get; } = [];

    public string? HeaderValue(string name) =>
        Header.FirstOrDefault(field => string.Equals(field.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Reads a file; a line that isn't PO throws a <see cref="FormatException"/> that names the line.</summary>
    public static PoFile Parse(string text)
    {
        var file = new PoFile();
        var entry = new Draft();
        var number = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            number++;
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0)
            {
                file.Add(entry);
                entry = new Draft();
            }
            else if (line[0] == '#')
            {
                if (entry.HasTexts)
                {
                    file.Add(entry);
                    entry = new Draft();
                }

                entry.AddComment(line);
            }
            else if (!entry.AddText(line, startNew: () =>
            {
                file.Add(entry);
                return entry = new Draft();
            }))
            {
                throw new FormatException($"Line {number} isn't part of a .po file: {raw}");
            }
        }

        file.Add(entry);
        return file;
    }

    /// <summary>The file's text, always written the same way, so a change shows only what changed.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var comment in HeaderComments)
        {
            text.Append(comment.Length == 0 ? "#" : "# " + comment).Append('\n');
        }

        text.Append("msgid \"\"\nmsgstr \"\"\n");
        foreach (var (name, value) in Header)
        {
            text.Append(Quote($"{name}: {value}\n")).Append('\n');
        }

        foreach (var entry in Entries)
        {
            text.Append('\n');
            foreach (var comment in entry.Comments)
            {
                text.Append(comment.Length == 0 ? "#" : "# " + comment).Append('\n');
            }

            foreach (var note in entry.Notes)
            {
                text.Append("#. ").Append(note).Append('\n');
            }

            foreach (var reference in entry.References)
            {
                text.Append("#: ").Append(reference).Append('\n');
            }

            if (entry.IsFuzzy)
            {
                text.Append("#, fuzzy\n");
            }

            text.Append("msgid ").Append(Quote(entry.Source)).Append('\n');
            if (entry.Plural is null)
            {
                text.Append("msgstr ").Append(Quote(entry.Translations.Count > 0 ? entry.Translations[0] : string.Empty)).Append('\n');
                continue;
            }

            text.Append("msgid_plural ").Append(Quote(entry.Plural)).Append('\n');
            for (var form = 0; form < Math.Max(1, entry.Translations.Count); form++)
            {
                text.Append("msgstr[").Append(form).Append("] ").Append(Quote(form < entry.Translations.Count ? entry.Translations[form] : string.Empty)).Append('\n');
            }
        }

        return text.ToString();
    }

    private void Add(Draft draft)
    {
        if (!draft.HasTexts)
        {
            return;
        }

        if (draft.Source.Length > 0)
        {
            Entries.Add(draft.ToEntry());
            return;
        }

        HeaderComments.AddRange(draft.Comments);
        foreach (var line in (draft.Translations.Count > 0 ? draft.Translations[0].ToString() : string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                Header.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }
    }

    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal) + "\"";

    private static string? Unquote(string text)
    {
        text = text.Trim();
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return null;
        }

        var value = new StringBuilder();
        for (var index = 1; index < text.Length - 1; index++)
        {
            if (text[index] != '\\' || index + 1 >= text.Length - 1)
            {
                value.Append(text[index]);
                continue;
            }

            index++;
            value.Append(text[index] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', var other => other });
        }

        return value.ToString();
    }

    private sealed class Draft
    {
        private readonly StringBuilder _source = new();
        private StringBuilder? _plural;
        private StringBuilder? _current;
        private bool _fuzzy;

        public List<string> Comments { get; } = [];

        public List<string> Notes { get; } = [];

        public List<string> References { get; } = [];

        public List<StringBuilder> Translations { get; } = [];

        public bool HasTexts { get; private set; }

        public string Source => _source.ToString();

        public PoEntry ToEntry() => new(Source, _plural?.ToString(), [.. Translations.Select(static text => text.ToString())])
        {
            Comments = Comments,
            Notes = Notes,
            References = References,
            IsFuzzy = _fuzzy,
        };

        public void AddComment(string line)
        {
            switch (line.Length > 1 ? line[1] : ' ')
            {
                case '.':
                    Notes.Add(line[2..].Trim());
                    break;
                case ':':
                    References.Add(line[2..].Trim());
                    break;
                case ',':
                    _fuzzy |= line.Contains("fuzzy", StringComparison.Ordinal);
                    break;
                case '|' or '~':
                    // The previous source text and retired entries, which tools keep for themselves.
                    break;
                default:
                    Comments.Add(line[1..].Trim());
                    break;
            }
        }

        public bool AddText(string line, Func<Draft> startNew)
        {
            if (line[0] == '"')
            {
                if (_current is null || Unquote(line) is not { } more)
                {
                    return false;
                }

                _current.Append(more);
                return true;
            }

            var space = line.IndexOf('"');
            if (space < 0 || Unquote(line[space..]) is not { } value)
            {
                return false;
            }

            var keyword = line[..space].Trim();
            var target = this;
            if (keyword == "msgid" && HasTexts)
            {
                target = startNew();
            }

            return target.Start(keyword, value);
        }

        private bool Start(string keyword, string value)
        {
            HasTexts = true;
            if (keyword == "msgid")
            {
                _current = _source;
            }
            else if (keyword == "msgid_plural")
            {
                _current = _plural = new StringBuilder();
            }
            else if (keyword.StartsWith("msgstr", StringComparison.Ordinal))
            {
                Translations.Add(_current = new StringBuilder());
            }
            else
            {
                return false;
            }

            _current.Append(value);
            return true;
        }
    }
}
