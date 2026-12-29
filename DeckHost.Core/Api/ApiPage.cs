namespace DeckHost.Core.Api;

/// <summary>
/// The page that shows the local API (<c>/docs</c>), with Swagger UI from DeckHost itself, so it works offline. It asks
/// for an app's key; the description and every request it makes need that key like any other app's.
/// </summary>
internal static class ApiPage
{
    public const string Folder = "docs";

    private const string Page = "page.html";

    /// <summary>Nothing from elsewhere, no other page around it. Swagger UI sets styles in its elements and has its pictures inside its style sheet.</summary>
    private const string Policy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        [Page] = "text/html; charset=utf-8",
        ["page.css"] = "text/css; charset=utf-8",
        ["page.js"] = "text/javascript; charset=utf-8",
        ["swagger-ui.css"] = "text/css; charset=utf-8",
        ["swagger-ui-bundle.js"] = "text/javascript; charset=utf-8",
        ["LICENSE"] = "text/plain; charset=utf-8",
        ["NOTICE"] = "text/plain; charset=utf-8",
        ["swagger-ui-bundle.js.LICENSE.txt"] = "text/plain; charset=utf-8",
    };

    public static ApiResponse Answer(ApiRequest request)
    {
        var name = request.Path.Length switch
        {
            1 => Page,
            2 => request.Path[1],
            _ => string.Empty,
        };
        if (request.Method != "GET" || !Types.TryGetValue(name, out var type))
        {
            throw new ApiException(404, "The page of the local API is at /docs.");
        }

        using var file = typeof(ApiPage).Assembly.GetManifestResourceStream("DeckHost.ApiPage." + name) ?? throw new ApiException(404, $"{name} is missing from this DeckHost.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return new ApiResponse(200, type, bytes) { ContentPolicy = Policy };
    }
}
