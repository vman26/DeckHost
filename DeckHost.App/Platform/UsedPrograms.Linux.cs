using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DeckHost.App.Platform;

/// <summary>Linux: the .desktop files, GNOME's own count of use, and what is pinned in GNOME's dash or KDE's task bar.</summary>
internal static partial class UsedPrograms
{
    private const string DesktopSuffix = ".desktop";

    // GNOME keeps a score that has no unit; as a share of the highest it compares with the bonus for pinned ones.
    private const int HighestGnomeRuns = 100;

    private static List<ProgramUse> OnLinux()
    {
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var use = ReadOrEmpty(Path.Combine(data, "gnome-shell", "application_state"), ParseGnomeUse);
        var pinned = ReadOrEmpty(Path.Combine(config, "plasma-org.kde.plasma.desktop-appletsrc"), ParseKdeLaunchers).Concat(GnomeFavorites()).ToHashSet(StringComparer.Ordinal);
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var found = new List<ProgramUse>();
        foreach (var (id, file) in DesktopFiles(AppIcons.DataDirectories().Select(static directory => Path.Combine(directory, "applications"))))
        {
            if (ReadOrEmpty(file, text => ParseDesktopFile(text, language) is { } entry ? [entry] : Array.Empty<DesktopEntry>()).FirstOrDefault() is not { } entry
                || SplitExec(entry.Exec) is not { } start || ExternalPath(start.Program) is not { } program)
            {
                continue;
            }

            var (runs, last) = use.Where(item => item.Id == id).Select(static item => (item.Runs, (DateTimeOffset?)item.LastUsed)).FirstOrDefault();
            found.Add(new ProgramUse(new UsedProgram(entry.Name, program, start.Arguments, entry.Icon), runs, last, pinned.Contains(id)));
        }

        return found;
    }

    /// <summary>The picture for what a .desktop file calls its icon: a file, or a name in the icon theme.</summary>
    private static string? LinuxIcon(UsedProgram program) => Path.IsPathRooted(program.IconPath)
        ? (File.Exists(program.IconPath) ? program.IconPath : null)
        : AppIcons.ForLinux(program.IconPath, Path.GetFileName(program.Path));

    internal sealed record DesktopEntry(string Name, string Exec, string? Icon);

    /// <summary>The .desktop files by their id; the first folder that has an id wins, as the standard says.</summary>
    internal static IReadOnlyDictionary<string, string> DesktopFiles(IEnumerable<string> folders)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*" + DesktopSuffix, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                files.TryAdd(Path.GetRelativePath(folder, file).Replace('/', '-'), file);
            }
        }

        return files;
    }

    /// <summary>A program from its .desktop file, or null for one that isn't shown in menus or runs in a terminal (pure).</summary>
    internal static DesktopEntry? ParseDesktopFile(string text, string language)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var inEntry = false;
        foreach (var line in text.Split('\n').Select(static line => line.Trim()))
        {
            if (line.StartsWith('['))
            {
                inEntry = line == "[Desktop Entry]";
            }
            else if (inEntry && !line.StartsWith('#') && line.IndexOf('=') is > 0 and var equals)
            {
                values.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
            }
        }

        bool Is(string key) => values.GetValueOrDefault(key) == "true";
        return values.GetValueOrDefault("Type") == "Application" && !Is("NoDisplay") && !Is("Hidden") && !Is("Terminal")
            && (values.GetValueOrDefault($"Name[{language}]") ?? values.GetValueOrDefault("Name")) is { Length: > 0 } name
            && values.GetValueOrDefault("Exec") is { Length: > 0 } exec
                ? new DesktopEntry(name, exec, values.GetValueOrDefault("Icon"))
                : null;
    }

    /// <summary>
    /// The program and arguments of an Exec line without the places for files (<c>%U</c>), or null when it is empty (pure).
    /// </summary>
    internal static (string Program, string Arguments)? SplitExec(string exec)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        var (quoted, any) = (false, false);
        for (var index = 0; index < exec.Length; index++)
        {
            var character = exec[index];
            if (character == '\\' && index + 1 < exec.Length)
            {
                part.Append(exec[++index]);
                any = true;
            }
            else if (character == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (character == ' ' && !quoted)
            {
                Add();
            }
            else
            {
                part.Append(character);
                any = true;
            }
        }

        Add();
        return parts.Count == 0 ? null : (parts[0], string.Join(' ', parts.Skip(1).Select(Quote)));

        void Add()
        {
            // "@@u %U @@" marks the files for Flatpak.
            var text = part.ToString();
            if (any && !text.StartsWith("@@", StringComparison.Ordinal) && !(text.Length == 2 && text[0] == '%' && text[1] != '%'))
            {
                parts.Add(text.Replace("%%", "%", StringComparison.Ordinal));
            }

            part.Clear();
            any = false;
        }
    }

    private static string Quote(string argument) => argument.Length > 0 && !argument.Any(static character => character is ' ' or '"' or '\t')
        ? argument
        : $"\"{argument.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

    /// <summary>GNOME Shell's application_state: how much and when each app was used (pure).</summary>
    internal static IReadOnlyList<(string Id, int Runs, DateTimeOffset LastUsed)> ParseGnomeUse(string xml)
    {
        var apps = XDocument.Parse(xml).Descendants("application")
            .Select(static app => (
                Id: (string?)app.Attribute("id") ?? string.Empty,
                Score: double.TryParse((string?)app.Attribute("score"), NumberStyles.Float, CultureInfo.InvariantCulture, out var score) ? score : 0,
                Seen: long.TryParse((string?)app.Attribute("last-seen"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seen) ? seen : 0))
            .Where(static app => app is { Id.Length: > 0, Score: > 0 })
            .ToList();
        var highest = apps.Select(static app => app.Score).DefaultIfEmpty(1).Max();
        return [.. apps.Select(app => (app.Id, (int)Math.Ceiling(app.Score / highest * HighestGnomeRuns), DateTimeOffset.FromUnixTimeSeconds(app.Seen)))];
    }

    /// <summary>The ids pinned to KDE's task bar (pure).</summary>
    internal static IReadOnlyList<string> ParseKdeLaunchers(string text) =>
        [.. KdeLauncher().Matches(text).Select(static match => match.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    /// <summary>The ids in what gsettings prints: <c>['firefox.desktop', 'org.gnome.Nautilus.desktop']</c> (pure).</summary>
    internal static IReadOnlyList<string> ParseFavorites(string output) =>
        [.. QuotedId().Matches(output).Select(static match => match.Groups[1].Value)];

    private static IReadOnlyList<string> GnomeFavorites()
    {
        if (!ExternalTool.Exists("gsettings"))
        {
            return [];
        }

        try
        {
            return ParseFavorites(ExternalTool.Run("gsettings", ["get", "org.gnome.shell", "favorite-apps"]));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            // Not GNOME.
            return [];
        }
    }

    /// <summary>The full path of a program an Exec line names, or null when it isn't there.</summary>
    private static string? ExternalPath(string program) => Path.IsPathRooted(program)
        ? (File.Exists(program) ? program : null)
        : (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, program))
            .FirstOrDefault(File.Exists);

    private static IReadOnlyList<T> ReadOrEmpty<T>(string file, Func<string, IReadOnlyList<T>> parse)
    {
        try
        {
            return File.Exists(file) ? parse(File.ReadAllText(file)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentOutOfRangeException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"applications:([^,\s]+\.desktop)")]
    private static partial Regex KdeLauncher();

    [GeneratedRegex(@"'([^']+\.desktop)'")]
    private static partial Regex QuotedId();
}
