using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace DeckHost.App.Platform;

/// <summary>macOS: the apps in the Applications folders, how often Spotlight saw them used, and what is in the Dock.</summary>
internal static partial class UsedPrograms
{
    private const string AppSuffix = ".app";
    private const int MacIconSize = 256;
    private const string NoValue = "(null)";
    private const string FileNameKey = "kMDItemFSName";
    private const string UseCountKey = "kMDItemUseCount";
    private const string LastUsedKey = "kMDItemLastUsedDate";
    private static readonly TimeSpan SpotlightTimeout = TimeSpan.FromSeconds(15);

    private static List<ProgramUse> OnMac()
    {
        var pinned = DockApps();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var apps = new[] { "/Applications", Path.Combine(home, "Applications"), "/System/Applications" }
            .SelectMany(AppsIn)
            .Concat(pinned.Where(Directory.Exists))
            .DistinctBy(static app => Path.GetFileName(app), StringComparer.OrdinalIgnoreCase)
            .ToList();
        var use = ParseSpotlight(apps.Count == 0 ? string.Empty : RunOrEmpty("mdls", ["-name", FileNameKey, "-name", UseCountKey, "-name", LastUsedKey, .. apps], SpotlightTimeout));
        var pinnedNames = pinned.Select(static app => Path.GetFileName(app)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. apps.Select(app =>
        {
            var file = Path.GetFileName(app);
            var (runs, last) = use.GetValueOrDefault(file);
            return new ProgramUse(new UsedProgram(Path.GetFileNameWithoutExtension(file), app), runs, last, pinnedNames.Contains(file));
        })];
    }

    /// <summary>The apps in a folder and in its folders (Utilities, Adobe's), not what is inside an app.</summary>
    internal static IEnumerable<string> AppsIn(string folder)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true };
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var inside = Directory.GetDirectories(folder, "*", options);
        return inside.Where(IsApp).Concat(inside.Where(static path => !IsApp(path)).SelectMany(path => Directory.GetDirectories(path, "*" + AppSuffix, options)));
    }

    private static bool IsApp(string path) => path.EndsWith(AppSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>What <c>mdls</c> says of several apps: three lines for each, by the name of its file (pure).</summary>
    internal static IReadOnlyDictionary<string, (int Runs, DateTimeOffset? LastUsed)> ParseSpotlight(string output)
    {
        var apps = new Dictionary<string, (int, DateTimeOffset?)>(StringComparer.OrdinalIgnoreCase);
        var one = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            if (one.ContainsKey(key))
            {
                Finish();
            }

            one[key] = line[(equals + 1)..].Trim().Trim('"');
        }

        Finish();
        return apps;

        void Finish()
        {
            if (one.TryGetValue(FileNameKey, out var name) && name != NoValue)
            {
                var runs = int.TryParse(one.GetValueOrDefault(UseCountKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;
                DateTimeOffset? last = DateTimeOffset.TryParse(one.GetValueOrDefault(LastUsedKey), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
                apps[name] = (runs, last);
            }

            one.Clear();
        }
    }

    private static IReadOnlyList<string> DockApps()
    {
        try
        {
            return ParseDock(RunOrEmpty("defaults", ["export", "com.apple.dock", "-"]));
        }
        catch (XmlException)
        {
            return [];
        }
    }

    /// <summary>The apps the user keeps in the Dock, from its settings as XML (pure).</summary>
    internal static IReadOnlyList<string> ParseDock(string xml)
    {
        if (xml.Length == 0)
        {
            return [];
        }

        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return [.. XDocument.Load(reader).Descendants("key")
            .Where(static key => key.Value == "persistent-apps")
            .SelectMany(static key => key.ElementsAfterSelf().Take(1).Descendants("key"))
            .Where(static key => key.Value == "_CFURLString")
            .Select(static key => key.ElementsAfterSelf().FirstOrDefault()?.Value)
            .Select(static address => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath.TrimEnd('/') : null)
            .OfType<string>()
            .Where(IsApp)];
    }

    /// <summary>The app's icon as PNG, made with what macOS has for it.</summary>
    private static string? MacIcon(UsedProgram program)
    {
        var contents = Path.Combine(program.Path, "Contents");
        var name = RunOrEmpty("plutil", ["-extract", "CFBundleIconFile", "raw", "-o", "-", Path.Combine(contents, "Info.plist")]).Trim();
        if (name.Length == 0 || name != Path.GetFileName(name))
        {
            return null;
        }

        var icon = Path.Combine(contents, "Resources", Path.HasExtension(name) ? name : name + ".icns");
        if (!File.Exists(icon))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(AppIcons.CacheDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var png = Path.Combine(AppIcons.CacheDirectory, FileNameFor(program.Name) + ".png");
        RunOrEmpty("sips", ["-s", "format", "png", "-Z", MacIconSize.ToString(CultureInfo.InvariantCulture), icon, "--out", png]);
        return File.Exists(png) ? png : null;
    }

    private static string RunOrEmpty(string tool, IEnumerable<string> arguments, TimeSpan? timeout = null)
    {
        try
        {
            return ExternalTool.Run(tool, arguments, timeout);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }
}
