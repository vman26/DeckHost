namespace DeckHost.Core.Sharing;

/// <summary>
/// The layouts people shared: <c>layouts.json</c> on the pages of the <c>deckhost-plugins</c> repository, which its workflows make
/// from <c>layouts/*.json</c>. All of them are in that one file, since a layout is only a few kilobytes.
/// </summary>
public sealed class SharedLayoutCatalog(HttpClient http)
{
    public const string CatalogUrl = "https://vman26.github.io/deckhost-plugins/layouts.json";

    /// <summary>The form that asks for a layout to be added.</summary>
    public const string ShareUrl = "https://github.com/vman26/deckhost-plugins/issues/new";

    /// <summary>The form's file name in the repository.</summary>
    public const string ShareForm = "share-layout.yml";

    /// <summary>
    /// The longest address every system passes on to a browser: Windows stops at 2083 characters. Longer layouts are pasted.
    /// </summary>
    public const int LongestAddress = 2000;

    private const long LargestCatalog = 20 * 1024 * 1024;

    /// <summary>Everything that was shared; empty when there is no list yet.</summary>
    public async Task<IReadOnlyList<SharedLayout>> LoadAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(CatalogUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return [];
        }

        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > LargestCatalog)
        {
            throw new SharedLayoutException(T("The list of shared layouts can't be read."));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return SharedLayoutReader.ReadCatalog(stream);
    }

    /// <summary>The address of the form with everything filled in; without the code when that makes it too long, and then the user pastes it.</summary>
    public static (string Address, bool HasCode) ShareAddress(SharedLayout layout, string code)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var address = $"{ShareUrl}?template={ShareForm}&title={Uri.EscapeDataString("Share layout: " + layout.Name)}&name={Uri.EscapeDataString(layout.Name)}"
            + $"&author={Uri.EscapeDataString(layout.Author)}&description={Uri.EscapeDataString(layout.Description)}";
        var whole = $"{address}&layout={Uri.EscapeDataString(code)}";
        return whole.Length <= LongestAddress ? (whole, true) : (address, false);
    }
}
