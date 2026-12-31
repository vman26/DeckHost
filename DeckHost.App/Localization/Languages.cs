using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DeckHost.App.Platform;
using DeckHost.Core.Localization;

namespace DeckHost.App.Localization;

/// <summary>A language DeckHost can be shown in.</summary>
/// <param name="Code">Its code, which is also its file's name (<c>de</c>, <c>pt-BR</c>).</param>
/// <param name="Name">Its own name ("Deutsch"), with how much is translated while that isn't everything.</param>
public sealed record LanguageChoice(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The languages DeckHost comes with (<c>Languages/*.po</c>, embedded) and the ones in the user's
/// <c>languages</c> folder: a translator tries a file there without building DeckHost, and it wins over the
/// built-in one of the same language. See <c>docs/translating.md</c>.
/// </summary>
public static class Languages
{
    /// <summary>The setting's value for "the system's language".</summary>
    public const string System = "system";

    public const string English = "en";

    private const string ResourcePrefix = "DeckHost.Languages.";
    private const string Extension = ".po";

    /// <summary>Where a translator puts a file to try it.</summary>
    public static string UserDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "languages");

    /// <summary>Shows DeckHost in the language of the settings, from here on; what is on the screen already has to be made again. A file that can't be read leaves it in English.</summary>
    public static void Apply()
    {
        var code = Resolve(AppSettings.Load().Language, CultureInfo.CurrentUICulture, [.. Codes(UserDirectory)]);
        Translator.Use(code == English ? null : Load(code, UserDirectory));
    }

    /// <summary>The languages to choose from, English first, then by name.</summary>
    public static IReadOnlyList<LanguageChoice> All() => All(UserDirectory);

    internal static IReadOnlyList<LanguageChoice> All(string userDirectory) =>
    [
        new(English, "English"),
        .. Codes(userDirectory).Select(code => new LanguageChoice(code, Describe(code, userDirectory))).OrderBy(static language => language.Name, StringComparer.CurrentCultureIgnoreCase),
    ];

    /// <summary>The language to use: the chosen one when it's there, else the system's (its region first, then its language), else English.</summary>
    internal static string Resolve(string? setting, CultureInfo system, IReadOnlyCollection<string> available)
    {
        string? Find(string code) => available.FirstOrDefault(candidate => string.Equals(candidate, code, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(setting) && setting != System)
        {
            return Find(setting) ?? English;
        }

        for (var culture = system; !string.IsNullOrEmpty(culture.Name); culture = culture.Parent)
        {
            if (string.Equals(culture.Name, English, StringComparison.OrdinalIgnoreCase))
            {
                return English;
            }

            if (Find(culture.Name) is { } found)
            {
                return found;
            }
        }

        return English;
    }

    internal static IEnumerable<string> Codes(string userDirectory) =>
        BuiltInCodes().Concat(UserFiles(userDirectory)).Where(static code => code != English).Distinct(StringComparer.OrdinalIgnoreCase);

    internal static IEnumerable<string> BuiltInCodes() =>
        typeof(Languages).Assembly.GetManifestResourceNames()
            .Where(static name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(Extension, StringComparison.Ordinal))
            .Select(static name => name[ResourcePrefix.Length..^Extension.Length]);

    internal static Translation? Load(string code, string userDirectory)
    {
        try
        {
            return Read(code, userDirectory) is { } file ? new Translation(code, file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private static IEnumerable<string> UserFiles(string userDirectory)
    {
        try
        {
            return Directory.Exists(userDirectory) ? [.. Directory.EnumerateFiles(userDirectory, "*" + Extension).Select(static path => Path.GetFileNameWithoutExtension(path))] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static PoFile? Read(string code, string userDirectory)
    {
        var own = Path.Combine(userDirectory, code + Extension);
        if (File.Exists(own))
        {
            return PoFile.Parse(File.ReadAllText(own));
        }

        using var stream = typeof(Languages).Assembly.GetManifestResourceStream(ResourcePrefix + code + Extension);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return PoFile.Parse(reader.ReadToEnd());
    }

    /// <summary>What was said about each file, with when the user's own was written: reading them all takes long enough to feel when the settings open.</summary>
    private static readonly ConcurrentDictionary<(string Code, string Directory), (DateTime Written, string Text)> Described = new();

    private static string Describe(string code, string userDirectory)
    {
        // The same fixed time for each file that isn't there: then it is the built-in one, which never changes.
        var written = File.GetLastWriteTimeUtc(Path.Combine(userDirectory, code + Extension));
        if (Described.TryGetValue((code, userDirectory), out var known) && known.Written == written)
        {
            return known.Text;
        }

        var text = ReadDescription(code, userDirectory);
        Described[(code, userDirectory)] = (written, text);
        return text;
    }

    private static string ReadDescription(string code, string userDirectory)
    {
        var name = NameOf(code);
        try
        {
            if (Read(code, userDirectory) is { Entries.Count: > 0 } file)
            {
                // Rounded down: 100 % means everything.
                var percent = file.Entries.Count(static entry => entry.IsTranslated) * 100 / file.Entries.Count;
                return percent == 100 ? name : $"{name} ({percent} %)";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return $"{name} (⚠ {ex.Message})";
        }

        return name;
    }

    /// <summary>The language's name in that language ("Nederlands"), with a capital as in a list.</summary>
    private static string NameOf(string code)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            var name = culture.NativeName;
            return name.Length == 0 ? code : char.ToUpper(name[0], culture) + name[1..];
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }
}
