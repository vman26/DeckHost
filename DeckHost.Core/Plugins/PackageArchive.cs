using System.IO.Compression;

namespace DeckHost.Core.Plugins;

/// <summary>
/// Reads plugin packages (.zip, .dhplugin, .streamDeckPlugin). Some are zipped on Windows with
/// <c>\</c> between folder names instead of the <c>/</c> the zip format asks for. Windows unpacks
/// those as folders anyway; Linux and macOS would create files with a backslash in their name.
/// </summary>
internal static class PackageArchive
{
    /// <summary>The entry's path with <c>/</c> between the folders.</summary>
    public static string PathOf(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    /// <summary>Unpacks the package into the folder. Entries that would end up outside it, or over an existing file, are refused.</summary>
    /// <exception cref="IOException">An entry leaves the folder or its file exists already.</exception>
    /// <exception cref="InvalidDataException">The file isn't a zip archive.</exception>
    public static void Extract(string package, string folder)
    {
        if (OperatingSystem.IsWindows() || !UsesWindowsPaths(package))
        {
            ZipFile.ExtractToDirectory(package, folder);
            return;
        }

        using var archive = ZipFile.OpenRead(package);
        var root = Path.GetFullPath(Directory.CreateDirectory(folder).FullName + Path.DirectorySeparatorChar);
        foreach (var entry in archive.Entries)
        {
            var path = PathOf(entry);
            var target = Path.GetFullPath(Path.Combine(root, path));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                throw new IOException($"'{entry.FullName}' would be unpacked outside the plugin's folder.");
            }

            if (path.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
    }

    private static bool UsesWindowsPaths(string package)
    {
        using var archive = ZipFile.OpenRead(package);
        return archive.Entries.Any(static entry => entry.FullName.Contains('\\'));
    }
}
