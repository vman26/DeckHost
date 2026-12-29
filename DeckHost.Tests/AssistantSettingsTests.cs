using System.Net;
using DeckHost.App.Assistant;

namespace DeckHost.Tests;

/// <summary>What the Ask DeckHost panel remembers, and how it finds a local model.</summary>
public sealed class AssistantSettingsTests : IDisposable
{
    private const string ApiKey = "sk-ant-secret";
    private const string LocalAddress = "http://localhost:11434";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "deckhost-assistant-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, AssistantSettings.FileName);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class Answers(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    [Test]
    public void Load_AfterSave_HasTheSameConnection()
    {
        // Arrange
        var saved = new AssistantSettings { Source = AssistantSource.Claude }.WithApiKey(ApiKey);

        // Act
        saved.Save(FilePath);
        var loaded = AssistantSettings.Load(FilePath);

        // Assert
        Assert.That(loaded, Is.EqualTo(saved));
        Assert.That(loaded.ApiKey, Is.EqualTo(ApiKey));
        Assert.That(loaded.IsReady, Is.True);
    }

    [Test]
    [Platform(Exclude = "Win")]
    public void Save_OnLinuxAndMac_OnlyTheUserCanReadTheFile()
    {
        // Act
        new AssistantSettings().WithApiKey(ApiKey).Save(FilePath);

        // Assert
#pragma warning disable CA1416 // not run on Windows
        Assert.That(File.GetUnixFileMode(FilePath), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
#pragma warning restore CA1416
    }

    [Test]
    [Platform("Win")]
    public void Save_OnWindows_TheKeyIsNotReadableInTheFile()
    {
        // Act
        new AssistantSettings().WithApiKey(ApiKey).Save(FilePath);

        // Assert
        Assert.That(File.ReadAllText(FilePath), Does.Not.Contain(ApiKey));
    }

    [Test]
    public void Load_DamagedFile_StartsFresh()
    {
        // Arrange
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, "{ not json");

        // Act
        var loaded = AssistantSettings.Load(FilePath);

        // Assert
        Assert.That(loaded, Is.EqualTo(new AssistantSettings()));
    }

    [TestCase(AssistantSource.Claude, null, ExpectedResult = false)]
    [TestCase(AssistantSource.Local, null, ExpectedResult = false)]
    [TestCase(AssistantSource.Local, "llama", ExpectedResult = true)]
    [TestCase(null, "llama", ExpectedResult = false)]
    public bool IsReady_WithoutAKey_NeedsALocalModel(string? source, string? localModel) => new AssistantSettings { Source = source, LocalModel = localModel }.IsReady;

    [Test]
    public async Task ListAsync_ServerWithModels_ReturnsTheirNamesInOrder()
    {
        // Arrange
        var server = new Answers(HttpStatusCode.OK, """{"data":[{"id":"qwen3"},{"id":"gemma"}]}""");

        // Act
        var names = await LocalModels.ListAsync(LocalAddress, server);

        // Assert
        Assert.That(names, Is.EqualTo(new[] { "gemma", "qwen3" }));
    }

    [TestCase(HttpStatusCode.OK, """{"data":[]}""", "no models")]
    [TestCase(HttpStatusCode.OK, "<html>", "No model server")]
    [TestCase(HttpStatusCode.NotFound, "", "No model server")]
    public void ListAsync_NothingUsable_SaysWhatToDo(HttpStatusCode status, string body, string expected)
    {
        // Act
        var problem = Assert.ThrowsAsync<AssistantException>(() => LocalModels.ListAsync(LocalAddress, new Answers(status, body)));

        // Assert
        Assert.That(problem!.Message, Does.Contain(expected));
    }
}
