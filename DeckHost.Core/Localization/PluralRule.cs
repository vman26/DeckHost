using System.Globalization;

namespace DeckHost.Core.Localization;

/// <summary>
/// A language's plural rule: the <c>Plural-Forms</c> header of its translation file, for example
/// <c>nplurals=2; plural=(n != 1);</c>. The rule is a C expression over <c>n</c>; Polish, Russian or
/// Arabic have more than two forms.
/// </summary>
public sealed class PluralRule
{
    private const string EnglishRule = "nplurals=2; plural=(n != 1);";

    // From loosest to tightest; within a level, longer operators first. (Before English, whose rule needs it.)
    private static readonly string[][] Levels = [["||"], ["&&"], ["==", "!="], ["<=", ">=", "<", ">"], ["+", "-"], ["*", "/", "%"]];

    private readonly string _expression;
    private readonly Lock _gate = new();
    private int _position;
    private long _count;

    private PluralRule(int forms, string expression)
    {
        Forms = forms;
        _expression = expression;
    }

    public static PluralRule English { get; } = Parse(EnglishRule);

    /// <summary>How many forms the language has.</summary>
    public int Forms { get; }

    /// <summary>Reads a <c>Plural-Forms</c> value; a missing one is English's, one that can't be read a <see cref="FormatException"/>.</summary>
    public static PluralRule Parse(string? header)
    {
        var fields = (string.IsNullOrWhiteSpace(header) ? EnglishRule : header)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static field => field.Split('=', 2))
            .Where(static field => field.Length == 2)
            .ToDictionary(static field => field[0].Trim(), static field => field[1].Trim(), StringComparer.Ordinal);
        if (!fields.TryGetValue("nplurals", out var forms) || !int.TryParse(forms, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1 ||
            !fields.TryGetValue("plural", out var expression))
        {
            throw new FormatException($"Not a Plural-Forms header: {header}");
        }

        var rule = new PluralRule(count, string.Concat(expression.Where(static character => !char.IsWhiteSpace(character))));
        rule.FormOf(1);
        return rule;
    }

    /// <summary>Which form <paramref name="count"/> takes, from 0.</summary>
    public int FormOf(long count)
    {
        lock (_gate)
        {
            _position = 0;
            _count = Math.Abs(count);
            var form = Conditional();
            if (_position != _expression.Length)
            {
                throw new FormatException($"Can't read the plural rule at '{_expression[_position..]}'.");
            }

            return (int)Math.Clamp(form, 0, Forms - 1);
        }
    }

    private long Conditional()
    {
        var condition = Binary(0);
        if (!Take("?"))
        {
            return condition;
        }

        var whenTrue = Conditional();
        if (!Take(":"))
        {
            throw new FormatException("The plural rule misses a ':'.");
        }

        var whenFalse = Conditional();
        return condition != 0 ? whenTrue : whenFalse;
    }

    private long Binary(int level)
    {
        if (level == Levels.Length)
        {
            return Unary();
        }

        var left = Binary(level + 1);
        while (Levels[level].FirstOrDefault(Take) is { } operation)
        {
            var right = Binary(level + 1);
            left = operation switch
            {
                "||" => left != 0 || right != 0 ? 1 : 0,
                "&&" => left != 0 && right != 0 ? 1 : 0,
                "==" => left == right ? 1 : 0,
                "!=" => left != right ? 1 : 0,
                "<=" => left <= right ? 1 : 0,
                ">=" => left >= right ? 1 : 0,
                "<" => left < right ? 1 : 0,
                ">" => left > right ? 1 : 0,
                "+" => left + right,
                "-" => left - right,
                "*" => left * right,
                _ when right == 0 => throw new FormatException("The plural rule divides by zero."),
                "/" => left / right,
                _ => left % right,
            };
        }

        return left;
    }

    private long Unary()
    {
        if (Take("!"))
        {
            return Unary() == 0 ? 1 : 0;
        }

        if (Take("("))
        {
            var value = Conditional();
            return Take(")") ? value : throw new FormatException("The plural rule misses a ')'.");
        }

        if (Take("n"))
        {
            return _count;
        }

        var start = _position;
        while (_position < _expression.Length && char.IsAsciiDigit(_expression[_position]))
        {
            _position++;
        }

        return long.TryParse(_expression.AsSpan(start, _position - start), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException($"Can't read the plural rule at '{_expression[start..]}'.");
    }

    private bool Take(string token)
    {
        if (!_expression.AsSpan(_position).StartsWith(token, StringComparison.Ordinal))
        {
            return false;
        }

        _position += token.Length;
        return true;
    }
}
