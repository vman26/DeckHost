using System.Collections.Concurrent;
using DeckHost.Core.Icons;

namespace DeckHost.Core.Api;

/// <summary>
/// Icons for the local API, by a name that is no file path: an installed one as <c>pack/icons/file.svg</c>, one from
/// Iconify as <c>set:name</c>. An online one is downloaded, with its license, when it is put on a control.
/// </summary>
public sealed class ApiIcons(IconLibrary library, IconifyClient online)
{
    private const int MostPerSource = 30;

    /// <summary>Found before, so using one needs no second search. Its license is only in the search's answer.</summary>
    private readonly ConcurrentDictionary<string, IconifyIcon> _found = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<ApiIcon>> SearchAsync(string words)
    {
        var installed = library.Search(words, MostPerSource).Select(icon => new ApiIcon(NameOf(icon.FilePath, library.RootDirectory), icon.Name, icon.PackName));
        IReadOnlyList<IconifyIcon> found;
        try
        {
            found = await online.SearchAsync(words, MostPerSource).ConfigureAwait(false);
        }
        catch (IconPackException) when (installed.Any())
        {
            found = [];
        }
        catch (IconPackException ex)
        {
            throw new ApiException(502, ex.Message);
        }

        foreach (var icon in found)
        {
            _found[icon.Id] = icon;
        }

        return [.. installed, .. found.Take(MostPerSource).Select(static icon => new ApiIcon(icon.Id, icon.Name, icon.SetName, icon.License))];
    }

    /// <summary>The file of an icon, downloaded when it has to be.</summary>
    public async Task<string> FileOfAsync(string icon)
    {
        var name = icon.Trim();
        var root = Path.GetFullPath(library.RootDirectory) + Path.DirectorySeparatorChar;
        if (!name.Contains(':'))
        {
            var path = Path.GetFullPath(Path.Combine(root, name));
            return path.StartsWith(root, StringComparison.Ordinal) && File.Exists(path) ? path : throw Unknown(icon);
        }

        if (!_found.TryGetValue(name, out var known))
        {
            await SearchAsync(name[(name.IndexOf(':') + 1)..].Replace('-', ' ')).ConfigureAwait(false);
            known = _found.GetValueOrDefault(name) ?? throw Unknown(icon);
        }

        try
        {
            var drawings = await online.GetSvgsAsync([known]).ConfigureAwait(false);
            return drawings.TryGetValue(known.Id, out var svg) ? library.SaveDownloaded(known, svg) : throw Unknown(icon);
        }
        catch (IconPackException ex)
        {
            throw new ApiException(502, ex.Message);
        }
    }

    /// <summary>An icon file as the API names it: without the folder when it is in the library.</summary>
    public static string NameOf(string path, string? root = null)
    {
        var folder = Path.GetFullPath(root ?? IconLibrary.DefaultRootDirectory) + Path.DirectorySeparatorChar;
        return path.StartsWith(folder, StringComparison.Ordinal) ? path[folder.Length..].Replace('\\', '/') : path;
    }

    private static ApiException Unknown(string icon) => new(404, $"There is no icon '{icon}'. Find one with GET /api/v1/icons?search=….");
}
