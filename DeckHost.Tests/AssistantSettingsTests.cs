using System.Net;
using DeckHost.App.Assistant;

namespace DeckHost.Tests;

/// <summary>What the Ask DeckHost panel remembers, and how it finds a local model.</summary>
public sealed class AssistantSettingsTests : IDisposable
{
    private const string ApiKey = "sk-secret";
    private const string OpenAi = AiService.OpenAiId;
    private const string Model = "some-model";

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
        var saved = new AssistantSettings().With(OpenAi, ApiKey, Model);

        // Act
        saved.Save(FilePath);
        var loaded = AssistantSettings.Load(FilePath);

        // Assert
        Assert.That((loaded.Source, loaded.ApiKey, loaded.Model), Is.EqualTo((OpenAi, ApiKey, Model)));
        Assert.That(loaded.IsReady, Is.True);
    }

    [Test]
    [Platform(Exclude = "Win")]
    public void Save_OnLinuxAndMac_OnlyTheUserCanReadTheFile()
    {
        // Act
        new AssistantSettings().With(OpenAi, ApiKey).Save(FilePath);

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
        new AssistantSettings().With(OpenAi, ApiKey).Save(FilePath);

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
        Assert.That(loaded.IsReady, Is.False);
    }

    [TestCase(OpenAi, null, Model, ExpectedResult = false)]
    [TestCase(OpenAi, ApiKey, Model, ExpectedResult = true)]
    [TestCase(OpenAi, ApiKey, null, ExpectedResult = false)]
    [TestCase(AiService.LocalId, null, Model, ExpectedResult = true)]
    [TestCase("a service of a later version", ApiKey, Model, ExpectedResult = false)]
    public bool IsReady_NeedsAModelAndTheKeyTheServiceWants(string service, string? key, string? model) => new AssistantSettings().With(service, key, model).IsReady;

    [Test]
    public void With_AnotherService_KeepsTheKeyOfTheFirst()
    {
        // Act
        var settings = new AssistantSettings().With(OpenAi, ApiKey, Model).With("gemini", "other-key", Model);

        // Assert
        Assert.That(settings.ApiKey, Is.EqualTo("other-key"));
        Assert.That(settings.KeyOf(OpenAi), Is.EqualTo(ApiKey));
    }

    [Test]
    public void With_AnotherAddressAndNoNewKey_ForgetsTheKeyOfTheOldServer()
    {
        // Arrange
        var settings = new AssistantSettings().With(AiService.OtherId, ApiKey, Model, "https://one.example/v1");

        // Act
        var moved = settings.With(AiService.OtherId, null, Model, "https://two.example/v1");

        // Assert
        Assert.That(moved.ApiKey, Is.Null);
    }

    private static Task<IReadOnlyList<string>> ListModels(string service, HttpStatusCode status, string body, string? address = null)
    {
        var http = new AiHttp(new AssistantSettings().With(service, ApiKey, null, address), new Answers(status, body));
        return http.ListModelsAsync(CancellationToken.None);
    }

    [TestCase(AiService.LocalId, """{"data":[{"id":"qwen3"},{"id":"gemma"}]}""", ExpectedResult = "gemma,qwen3")]
    [TestCase(OpenAi, """{"data":[{"id":"gpt-6-luna","created":1},{"id":"gpt-6-audio","created":3},{"id":"text-embedding-3","created":4},{"id":"gpt-6.2-sol","created":2}]}""", ExpectedResult = "gpt-6.2-sol,gpt-6-luna")]
    [TestCase("gemini", """{"data":[{"id":"models/gemini-4-carbon"},{"id":"models/imagen-4"}]}""", ExpectedResult = "gemini-4-carbon")]
    [TestCase("mistral", """{"data":[{"id":"mistral-large-latest","capabilities":{"function_calling":true}},{"id":"old","capabilities":{"function_calling":false}}]}""", ExpectedResult = "mistral-large-latest")]
    [TestCase("openrouter", """{"data":[{"id":"a/b","supported_parameters":["tools"]},{"id":"c/d","supported_parameters":["stop"]}]}""", ExpectedResult = "a/b")]
    public async Task<string> ListModelsAsync_EachService_HasOnlyModelsThatChatWithTools(string service, string body) => string.Join(',', await ListModels(service, HttpStatusCode.OK, body));

    [TestCase(AiService.LocalId, HttpStatusCode.OK, """{"data":[]}""", "no models")]
    [TestCase(AiService.LocalId, HttpStatusCode.OK, "<html>", "couldn't be read")]
    [TestCase(OpenAi, HttpStatusCode.Unauthorized, """{"error":{"message":"Incorrect API key provided"}}""", "OpenAI doesn't accept this API key")]
    [TestCase("gemini", HttpStatusCode.BadRequest, """[{"error":{"code":400,"message":"API key not valid. Please pass a valid API key."}}]""", "Google Gemini doesn't accept this API key")]
    [TestCase("deepseek", HttpStatusCode.PaymentRequired, """{"error":{"message":"Insufficient Balance"}}""", "no credit")]
    [TestCase(OpenAi, HttpStatusCode.TooManyRequests, """{"error":{"message":"You exceeded your current quota","code":"insufficient_quota"}}""", "no credit")]
    public void ListModelsAsync_ItFails_SaysWhatToDo(string service, HttpStatusCode status, string body, string expected)
    {
        // Act
        var problem = Assert.ThrowsAsync<AssistantException>(() => ListModels(service, status, body));

        // Assert
        Assert.That(problem!.Message, Does.Contain(expected));
    }

    [Test]
    public void Suggest_PreferredModelMissing_TakesTheNextOneThatIsThere()
    {
        // Act
        var model = AiService.Find(OpenAi)!.Suggest(["gpt-7-new", "gpt-6.3-astra-2026-11-01"]);

        // Assert
        Assert.That(model, Is.EqualTo("gpt-6.3-astra-2026-11-01"));
    }
}
