using DeckHost.Core.Sharing;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.Sharing;

/// <summary>
/// The USB devices people shared: <c>devices.json</c> on the pages of the <c>deckhost-plugins</c> repository. The whole list is
/// read and looked through here, so nothing about this computer's devices is sent.
/// </summary>
public sealed class SharedDeviceCatalog(HttpClient http)
{
    public const string CatalogUrl = "https://vman26.github.io/deckhost-plugins/devices.json";

    /// <summary>The form's file name in the repository.</summary>
    public const string ShareForm = "share-device.yml";

    private const long LargestCatalog = 20 * 1024 * 1024;

    /// <summary>Every shared device; empty when there is no list yet.</summary>
    public async Task<IReadOnlyList<SharedDevice>> LoadAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(CatalogUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return [];
        }

        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > LargestCatalog)
        {
            throw new SharedDeviceException(T("The list of shared devices can't be read."));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return SharedDevice.ReadList(stream);
    }

    /// <summary>The address of the form with everything filled in; without the code when that makes it too long, and then the user pastes it.</summary>
    public static (string Address, bool HasCode) ShareAddress(SharedDevice device, string code)
    {
        ArgumentNullException.ThrowIfNull(device);
        var address = $"{SharedLayoutCatalog.ShareUrl}?template={ShareForm}&title={Uri.EscapeDataString("Share device: " + device.FullName)}&maker={Uri.EscapeDataString(device.Maker)}"
            + $"&model={Uri.EscapeDataString(device.Model)}&author={Uri.EscapeDataString(device.Author ?? string.Empty)}&notes={Uri.EscapeDataString(device.Notes ?? string.Empty)}";
        var whole = $"{address}&device={Uri.EscapeDataString(code)}";
        return whole.Length <= SharedLayoutCatalog.LongestAddress ? (whole, true) : (address, false);
    }
}
