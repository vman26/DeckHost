using System.IO.Compression;
using System.Text.Json;

namespace DeckHost.Core.Sharing;

/// <summary>Something to share as one line of text for a form on a web page: JSON, zlib and base64url after a prefix that says what it is.</summary>
public static class SharedCode
{
    public static string Pack<T>(string prefix, T value, JsonSerializerOptions options)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(zlib, value, options);
        }

        return prefix + System.Buffers.Text.Base64Url.EncodeToString(packed.ToArray());
    }
}
