using DeckHost.Core.StreamDeck;

namespace DeckHost.Tests;

/// <summary>The last pictures of Stream Deck keys on disk.</summary>
public sealed class KeyPictureCacheTests : IDisposable
{
    private const string Context = "device|profile|key.0|com.example.action";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"deckhost-pictures-{Guid.NewGuid():N}");
    private readonly KeyPictureCache _cache;

    public KeyPictureCacheTests() => _cache = new KeyPictureCache(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Test]
    public void Load_AfterSaving_ReturnsThePicture()
    {
        // Arrange
        byte[] image = [1, 2, 3];
        _cache.Save(Context, new KeyPicture("Title", image, new DialFeedback("Volume", "40 %", 0.4), State: 1));

        // Act
        var picture = _cache.Load(Context)!;

        // Assert
        Assert.That((picture.Title, picture.Feedback, picture.State), Is.EqualTo(("Title", new DialFeedback("Volume", "40 %", 0.4), 1)));
        Assert.That(picture.Image, Is.EqualTo(image));
    }

    [Test]
    public void Load_AContextThatWasNeverSaved_IsNull()
    {
        // Act
        var picture = _cache.Load(Context);

        // Assert
        Assert.That(picture, Is.Null);
    }

    [Test]
    public void Load_ADamagedFile_IsNull()
    {
        // Arrange
        _cache.Save(Context, new KeyPicture("Title", null, null, 0));
        File.WriteAllText(Directory.EnumerateFiles(_root).Single(), "{ not json");

        // Act
        var picture = _cache.Load(Context);

        // Assert
        Assert.That(picture, Is.Null);
    }

    [Test]
    public void Save_APictureThatIsTooBig_KeepsOnlyTheRest()
    {
        // Act
        _cache.Save(Context, new KeyPicture("Title", new byte[KeyPictureCache.MaxImageBytes + 1], null, 0));
        var picture = _cache.Load(Context)!;

        // Assert
        Assert.That((picture.Title, picture.Image), Is.EqualTo(("Title", (byte[]?)null)));
    }

    [Test]
    public void Prune_PicturesNotShownForLong_RemovesThem()
    {
        // Arrange
        _cache.Save(Context, new KeyPicture("Title", null, null, 0));

        // Act
        _cache.Prune(DateTime.UtcNow + KeyPictureCache.KeptFor + TimeSpan.FromDays(1));

        // Assert
        Assert.That(Directory.EnumerateFiles(_root), Is.Empty);
    }
}
