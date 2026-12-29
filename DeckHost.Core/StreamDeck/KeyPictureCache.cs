using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeckHost.Core.StreamDeck;

/// <summary>What a key showed last: the plugin's title, picture, dial readout and state.</summary>
internal sealed record KeyPicture(string? Title, byte[]? Image, DialFeedback? Feedback, int State);

/// <summary>
/// The last picture of every Stream Deck key on disk (one small file per context), so after DeckHost
/// starts again a key shows what it showed before, dimmed, until its plugin answers. Losing a file only
/// means that the key starts with the action's own icon.
/// </summary>
internal sealed class KeyPictureCache(string directory)
{
    /// <summary>A bigger picture (an animated GIF) isn't kept.</summary>
    internal const int MaxImageBytes = 512 * 1024;

    /// <summary>Pictures of keys that weren't shown for this long are removed.</summary>
    internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(60);

    private readonly Lock _lock = new();

    public KeyPicture? Load(string context)
    {
        lock (_lock)
        {
            var path = PathOf(context);
            try
            {
                if (!File.Exists(path) || JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(path)) is not { } entry || entry.Context != context)
                {
                    return null;
                }

                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                return new KeyPicture(entry.Title, entry.Image, entry.Feedback, entry.State);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    public void Save(string context, KeyPicture picture)
    {
        var entry = new Entry(context, picture.Title, picture.Image is { Length: <= MaxImageBytes } image ? image : null, picture.Feedback?.WithoutLongValues(MaxImageBytes), picture.State);
        lock (_lock)
        {
            var path = PathOf(context);
            var temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(entry));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only a picture: the key starts with the action's icon next time.
            }
        }
    }

    public void Remove(string context)
    {
        lock (_lock)
        {
            Delete(PathOf(context));
        }
    }

    /// <summary>Removes the pictures of keys that weren't shown for <see cref="KeptFor"/>.</summary>
    public void Prune(DateTime utcNow)
    {
        lock (_lock)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var path in Directory.EnumerateFiles(directory).Where(path => utcNow - File.GetLastWriteTimeUtc(path) > KeptFor).ToList())
            {
                Delete(path);
            }
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Contexts hold ids of any length with characters a file name can't have.
    private string PathOf(string context) =>
        Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(context))) + ".json");

    private sealed record Entry(string Context, string? Title, byte[]? Image, DialFeedback? Feedback, int State);
}
