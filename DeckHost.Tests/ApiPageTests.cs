using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DeckHost.Core.Api;
using DeckHost.Core.Devices;
using DeckHost.Core.State;

namespace DeckHost.Tests;

/// <summary>The local API's description and the page that shows it.</summary>
public sealed class ApiPageTests : IAsyncDisposable
{
    private const string Version = "1.2.3";

    private static readonly Dictionary<string, string> Here = new(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1:9124" };

    private readonly VariableStore _store = new();
    private readonly DeviceHostService _host;
    private readonly ApiApp _user = ApiApp.Create("Script", ApiAccess.Use);
    private readonly LocalApi _api;

    public ApiPageTests()
    {
        _host = new DeviceHostService([new FakeDevicePlugin()], [], _store);
        _api = new LocalApi(_host, null!, () => new LocalApiSettings(Enabled: true) { Apps = [_user] }, Version);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _store.Dispose();
    }

    private Task<ApiResponse> Get(string path, string? key = null, string host = "127.0.0.1:9124", bool fromThisComputer = true)
    {
        var headers = new Dictionary<string, string>(Here, StringComparer.OrdinalIgnoreCase) { ["Host"] = host };
        if (key is not null)
        {
            headers["Authorization"] = "Bearer " + key;
        }

        return _api.HandleAsync(new ApiRequest("GET", path.Split('/', StringSplitOptions.RemoveEmptyEntries), new Dictionary<string, string>(), headers, string.Empty, fromThisComputer));
    }

    private async Task<JsonNode> DescriptionAsync() => JsonNode.Parse((await Get("api/v1/openapi.json", _user.Key)).Body)!;

    [Test]
    public async Task Description_WithoutAKey_IsRefused()
    {
        // Act
        var answer = await Get("api/v1/openapi.json");

        // Assert
        Assert.That(answer.Status, Is.EqualTo((int)HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Description_EveryRoute_IsInItOnce()
    {
        // Act
        var paths = (await DescriptionAsync())["paths"]!.AsObject();

        // Assert
        var described = paths.SelectMany(static path => path.Value!.AsObject().Select(method => $"{method.Key.ToUpperInvariant()} {path.Key[1..]}"));
        Assert.That(described, Is.EquivalentTo(_api.Routes.Append(LocalApi.WebhookRoute).Select(static route => $"{route.Method} {route.Path}")));
    }

    [Test]
    public async Task Description_References_AllLeadToAType()
    {
        // Act
        var description = await DescriptionAsync();

        // Assert
        var schemas = description["components"]!["schemas"]!.AsObject().Select(static schema => schema.Key).ToHashSet();
        var references = Regex.Matches(description.ToJsonString(), "\"#/components/schemas/([^\"]+)\"").Select(static match => match.Groups[1].Value).Distinct();
        Assert.That(references, Is.Not.Empty.And.SubsetOf(schemas));
    }

    [Test]
    public async Task Description_RequestsThatDoSomething_SaySo()
    {
        // Act
        var paths = (await DescriptionAsync())["paths"]!;

        // Assert
        foreach (var route in _api.Routes.Where(static route => route.Effect != ApiEffect.None))
        {
            Assert.That((string?)paths["/" + route.Path]![route.Method.ToLowerInvariant()]!["description"], Does.StartWith("**Trying this really"), route.Path);
        }
    }

    [Test]
    public void Routes_ThatAreNotGet_SayWhatTheyDo()
    {
        // Act: the dry run is the one that only looks.
        var harmless = _api.Routes.Where(static route => route.Method != "GET" && route.Effect == ApiEffect.None);

        // Assert
        Assert.That(harmless.Select(static route => route.Path), Is.EqualTo(new[] { "layouts/{layout}/controls/{control}/test" }));
    }

    [Test]
    public void Routes_Examples_OnlyHaveFieldsTheRequestTakes()
    {
        // Arrange
        var strict = new JsonSerializerOptions(LocalApi.Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

        // Assert
        foreach (var route in _api.Routes.Where(static route => route.Body is not null))
        {
            Assert.That(() => JsonSerializer.Deserialize(route.Example!, route.Body!, strict), Throws.Nothing, route.Path);
        }
    }

    [Test]
    public async Task Routes_ThatChangeControls_AreRefusedForAnAppThatMayOnlyUse()
    {
        foreach (var route in _api.Routes.Where(static route => route.ChangesControls))
        {
            // Act
            var answer = await _api.HandleAsync(new ApiRequest(route.Method, ["api", "v1", .. route.Path.Split('/')], new Dictionary<string, string>(), Here, "{}", true), _user);

            // Assert
            Assert.That(answer.Status, Is.EqualTo((int)HttpStatusCode.Forbidden), route.Path);
        }
    }

    [Test]
    public void Routes_InTheDocumentation_AreAllListed()
    {
        // Arrange
        var folder = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "DeckHost.slnx")))
        {
            folder = folder.Parent;
        }

        // Act
        var page = File.ReadAllText(Path.Combine(folder.FullName, "docs", "api.md"));

        // Assert
        var missing = _api.Routes.Append(LocalApi.WebhookRoute).Where(route => !Regex.IsMatch(page, $@"`{route.Method} /{Regex.Escape(route.Path)}[`?]"));
        Assert.That(missing.Select(static route => $"{route.Method} /{route.Path}"), Is.Empty);
    }

    [Test]
    public async Task Page_WithoutAKey_OpensAndTakesNothingFromElsewhere()
    {
        // Act
        var page = await Get("docs");

        // Assert
        var html = Encoding.UTF8.GetString(page.Body);
        Assert.That(page.Status, Is.EqualTo((int)HttpStatusCode.OK));
        Assert.That(page.ContentPolicy, Does.Contain("default-src 'none'"));
        Assert.That(html, Does.Not.Contain("http://").And.Not.Contain("https://"));
        foreach (Match file in Regex.Matches(html, "(?:src|href)=\"/(docs/[^\"]+)\""))
        {
            Assert.That((await Get(file.Groups[1].Value)).Status, Is.EqualTo((int)HttpStatusCode.OK), file.Value);
        }
    }

    [Test]
    public async Task Page_RequestsItFillsInOrOpens_Exist()
    {
        // Act
        var script = Encoding.UTF8.GetString((await Get("docs/page.js")).Body);

        // Assert
        var paths = Regex.Matches(script, "'/((?:layouts|devices)/{[^']+)'").Select(static match => match.Groups[1].Value).Distinct();
        Assert.That(paths, Is.Not.Empty.And.SubsetOf(_api.Routes.Select(static route => route.Path)));
    }

    [TestCase("docs", "deckhost.example", true, HttpStatusCode.Forbidden)]
    [TestCase("docs", "127.0.0.1:9124", false, HttpStatusCode.Forbidden)]
    [TestCase("docs/page.html/x", "127.0.0.1:9124", true, HttpStatusCode.NotFound)]
    [TestCase("docs/../secret", "127.0.0.1:9124", true, HttpStatusCode.NotFound)]
    public async Task Page_FromElsewhereOrAnotherFile_IsRefused(string path, string host, bool fromThisComputer, HttpStatusCode expected)
    {
        // Act
        var answer = await Get(path, host: host, fromThisComputer: fromThisComputer);

        // Assert
        Assert.That(answer.Status, Is.EqualTo((int)expected));
    }
}
