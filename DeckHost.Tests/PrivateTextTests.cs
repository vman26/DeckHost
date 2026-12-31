using DeckHost.Core.Sharing;

namespace DeckHost.Tests;

public sealed class PrivateTextTests
{
    private const string UserName = "Jolanda";

    private static PrivateText Text() => new([UserName, "admin", "ab"]);

    [Test]
    [TestCase(@"D:\Projects\stream.obs")]
    [TestCase(@"start C:\Users\someone\notes.txt")]
    [TestCase("/home/someone/bin/run.sh")]
    [TestCase("cat ~/notes.txt")]
    [TestCase(@"\\nas\share\show.bat")]
    [TestCase("file:///srv/x.html")]
    [TestCase("mail me at someone@example.org")]
    [TestCase("http://192.168.1.20:8080/on")]
    [TestCase("http://printer.local/status")]
    [TestCase("https://discord.com/api/webhooks/1234567890/aB3dE5fG7hI9jK1lM3nO5pQ7rS9t")]
    [TestCase("https://example.org/?token=abc123")]
    [TestCase("Hello from jolanda!")]
    public void IsIn_SomethingPrivate_IsTrue(string text) =>
        Assert.That(Text().IsIn(text), Is.True);

    [Test]
    [TestCase("")]
    [TestCase("Next slide")]
    [TestCase("https://www.youtube.com/watch")]
    [TestCase("https://github.com/home")]
    [TestCase(@"C:\Program Files\obs-studio\bin\64bit\obs64.exe")]
    [TestCase("admin")]
    [TestCase("Jolandas")]
    [TestCase("{cpu} % · 12:30")]
    [TestCase("notepad.exe")]
    public void IsIn_NothingPrivate_IsFalse(string text) =>
        Assert.That(Text().IsIn(text), Is.False);

    [Test]
    [TestCase("notepad.exe", false)]
    [TestCase("/usr/bin/obs", false)]
    [TestCase("/Applications/Safari.app", false)]
    [TestCase("/srv/tools/run", true)]
    [TestCase(@"D:\Games\game.exe", true)]
    public void IsOwnFile_Path_OnlyKeepsWhatEveryComputerHas(string path, bool isOwn) =>
        Assert.That(Text().IsOwnFile(path), Is.EqualTo(isOwn));
}
