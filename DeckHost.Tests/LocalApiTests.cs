using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DeckHost.App.Mcp;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using DeckHost.Core.Devices;
using DeckHost.Core.State;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DeckHost.Tests;

/// <summary>The local API over real HTTP on a free port, and the MCP server on top of it.</summary>
public sealed class LocalApiTests : IAsyncDisposable
{
    private const string Device = FakeDevicePlugin.DeviceId;
    private const string LayoutId = "profile";
    private const string OtherLayoutId = "other";
    private const string KeyId = "key.0";
    private const string Version = "1.2.3";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "deckhost-api-" + Guid.NewGuid().ToString("N"));
    private readonly VariableStore _store = new();
    private readonly RecordingAction _action = new("a");
    private readonly DeviceHostService _host;
    private readonly FakeEditor _editor = new();
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false });
    private LocalApiSettings _settings = new LocalApiSettings(Enabled: true).WithKeys();
    private LocalApiServer? _server;

    public LocalApiTests() => _host = new DeviceHostService([new FakeDevicePlugin()], [new TestApplicationPlugin("p", _action)], _store);

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        await _host.DisposeAsync();
        _store.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class FakeEditor : IDeckEditor
    {
        public List<(string Layout, string Control, ApiControlChange Change)> Changes { get; } = [];

        public Task<IReadOnlyList<ApiAction>> GetActionsAsync() => Task.FromResult<IReadOnlyList<ApiAction>>(
            [new("p:volume", "Volume", "System", "Changes the volume", [], false, false, []), new("p:clock", "Clock", "System", "Shows the time", [], true, false, [])]);

        public Task<ApiLayout> GetLayoutAsync(string layoutId) => Task.FromResult(new ApiLayout(layoutId, "Layout", Device, "profile", null, true, []));

        public Task<ApiChangeResult> SetControlAsync(string layoutId, string controlId, ApiControlChange change)
        {
            Changes.Add((layoutId, controlId, change));
            return Task.FromResult(new ApiChangeResult(new ApiAssignment(controlId, "action", change.Action ?? string.Empty, "Volume"), null));
        }

        public Task<ApiChangeResult> ClearControlAsync(string layoutId, string controlId) => Task.FromResult(new ApiChangeResult(null, null));

        public Task<ApiLayout> CreateProfileAsync(string deviceId, string name) => Task.FromResult(new ApiLayout("new", name, deviceId, "profile", null, false));

        public Task<ApiLayout> AddPageAsync(string layoutId, string? name) => Task.FromResult(new ApiLayout("page", name ?? "Page 2", Device, "page", layoutId, false));
    }

    private LocalApi Api => new(_host, _editor, () => _settings, Version);

    private async Task Start()
    {
        _host.SetProfiles([new DeviceProfile(LayoutId, "Profile", Device, [Bindings.Single(KeyId, "p", "a")]), new DeviceProfile(OtherLayoutId, "Other", Device, [])]);
        await _host.StartAsync(CancellationToken.None);
        await _host.WhenIdleAsync();
        _server = new LocalApiServer(0, onNetwork: false, Api.HandleAsync);
        _settings = _settings with { Port = _server.Port };
    }

    private async Task<(HttpStatusCode Status, string Text)> Send(HttpMethod method, string path, string? body = null, string? key = null, string? host = null)
    {
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{_server!.Port}/api/v1/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? _settings.Key);
        request.Headers.Host = host;
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using var response = await _http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    // ---------------------------------------------------------------- who may call it

    [Test]
    public async Task Request_WrongKey_IsUnauthorized()
    {
        // Arrange
        await Start();

        // Act
        var (status, _) = await Send(HttpMethod.Get, "devices", key: "wrong");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Request_WebhookKey_OpensNothingButWebhooks()
    {
        // Arrange
        await Start();

        // Act
        var (status, _) = await Send(HttpMethod.Get, "devices", key: _settings.WebhookKey);

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Request_ThroughAnotherHostName_IsForbidden()
    {
        // Arrange
        await Start();

        // Act
        var (status, _) = await Send(HttpMethod.Get, "devices", host: "evil.example");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Request_NoKeyMade_IsUnauthorized()
    {
        // Arrange
        await Start();
        _settings = _settings with { Key = string.Empty };

        // Act
        var (status, _) = await Send(HttpMethod.Get, "devices", key: string.Empty);

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private ApiRequest FromNetwork(params string[] path) =>
        new("POST", ["api", "v1", .. path], new Dictionary<string, string> { ["key"] = _settings.WebhookKey }, new Dictionary<string, string> { ["Host"] = "192.168.1.2:9124" }, string.Empty, FromThisComputer: false);

    [TestCase(false, 403)]
    [TestCase(true, 404)]
    public async Task HandleAsync_WebhookFromTheNetwork_IsOnlyTakenWhenTurnedOn(bool onNetwork, int expected)
    {
        // Arrange (404: it got as far as looking for the workflow)
        await Start();
        _settings = _settings with { WebhooksOnNetwork = onNetwork };

        // Act
        var response = await Api.HandleAsync(FromNetwork("webhooks", "door"));

        // Assert
        Assert.That(response.Status, Is.EqualTo(expected));
    }

    [Test]
    public async Task HandleAsync_AnythingButAWebhookFromTheNetwork_IsForbidden()
    {
        // Arrange
        await Start();
        _settings = _settings with { WebhooksOnNetwork = true };
        var request = FromNetwork("devices") with { Headers = new Dictionary<string, string> { ["Host"] = "127.0.0.1", ["Authorization"] = "Bearer " + _settings.Key } };

        // Act
        var response = await Api.HandleAsync(request);

        // Assert
        Assert.That(response.Status, Is.EqualTo((int)HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task SetControl_ChangesNotAllowed_IsForbiddenAndChangesNothing()
    {
        // Arrange
        await Start();

        // Act
        var (status, _) = await Send(HttpMethod.Put, $"layouts/{LayoutId}/controls/{KeyId}", """{"action":"p:volume"}""");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(_editor.Changes, Is.Empty);
    }

    // ---------------------------------------------------------------- what it does

    [Test]
    public async Task SetControl_ChangesAllowed_TakesNumbersAndTrueAsSettings()
    {
        // Arrange
        await Start();
        _settings = _settings with { AllowChanges = true };

        // Act
        var (status, _) = await Send(HttpMethod.Put, $"layouts/{LayoutId}/controls/{KeyId}", """{"action":"p:volume","settings":{"step":5,"mute":true}}""");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(_editor.Changes.Single().Change.Settings, Is.EqualTo(new Dictionary<string, string> { ["step"] = "5", ["mute"] = "true" }));
    }

    [Test]
    public async Task Devices_Started_SaysWhatIsShownAndWhatControlsCanDo()
    {
        // Arrange
        await Start();

        // Act
        var (_, text) = await Send(HttpMethod.Get, "devices");

        // Assert
        var device = JsonDocument.Parse(text).RootElement[0];
        Assert.That(device.GetProperty("shown").GetString(), Is.EqualTo(LayoutId));
        Assert.That(device.GetProperty("controls")[2].GetProperty("inputs").EnumerateArray().Select(static input => input.GetString()),
            Is.EqualTo(new[] { ApiInputs.Press, ApiInputs.TurnLeft, ApiInputs.TurnRight }));
    }

    [Test]
    public async Task Input_PressTwice_RunsTheActionTwice()
    {
        // Arrange
        const int Times = 2;
        var presses = 0;
        _action.OnExecute = context => presses += context.EventType == InputCapabilities.Press ? 1 : 0;
        await Start();

        // Act
        await Send(HttpMethod.Post, $"devices/{Device}/controls/{KeyId}/input", $$"""{"times":{{Times}}}""");
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(presses, Is.EqualTo(Times));
    }

    [Test]
    public async Task Input_TurnOnAKey_IsRefusedWithWhatItCanDo()
    {
        // Arrange
        await Start();

        // Act
        var (status, text) = await Send(HttpMethod.Post, $"devices/{Device}/controls/{KeyId}/input", """{"input":"turn-left"}""");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(text, Does.Contain(ApiInputs.Press));
    }

    [Test]
    public async Task Show_ProfileByName_SwitchesTheDevice()
    {
        // Arrange
        await Start();

        // Act
        await Send(HttpMethod.Post, $"devices/{Device}/show", """{"layout":"other"}""");

        // Assert
        Assert.That((await _host.GetShownLayoutsAsync())[Device], Is.EqualTo(OtherLayoutId));
    }

    [Test]
    public async Task Picture_DrawnKey_IsAPng()
    {
        // Arrange
        await Start();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_server!.Port}/api/v1/devices/{Device}/controls/{KeyId}/picture");
        request.Headers.Add("X-DeckHost-Key", _settings.Key);
        using var response = await _http.SendAsync(request);
        using var picture = SkiaSharp.SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync());

        // Assert
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("image/png"));
        Assert.That(picture.Width, Is.EqualTo(8));
    }

    [Test]
    public async Task Variables_SetThenRemoved_FollowsTheStore()
    {
        // Arrange
        await Start();

        // Act
        var (set, text) = await Send(HttpMethod.Put, "variables/my%20mode", """{"value":7}""");
        await Send(HttpMethod.Delete, "variables/my%20mode");
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(set, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(JsonDocument.Parse(text).RootElement.GetProperty("value").GetString(), Is.EqualTo("7"));
        Assert.That(_host.Variables().Select(static info => info.Key), Has.None.EqualTo(VariableKeys.UserVariable("my mode")));
    }

    [Test]
    public async Task Request_BodyThatIsNotJson_IsABadRequest()
    {
        // Arrange
        await Start();

        // Act
        var (status, _) = await Send(HttpMethod.Put, "variables/mode", "{nope");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public void Split_EscapedAddress_DecodesPartsAndQuery()
    {
        // Act
        var (path, query) = LocalApiServer.Split("/api/v1/webhooks/front%20door?key=a%2Bb&text=hello+there");

        // Assert
        Assert.That(path, Is.EqualTo(new[] { "api", "v1", "webhooks", "front door" }));
        Assert.That(query["key"], Is.EqualTo("a+b"));
        Assert.That(query["text"], Is.EqualTo("hello there"));
    }

    // ---------------------------------------------------------------- settings and the service

    [Test]
    public void Settings_SavedAndLoaded_AreTheSameAndPrivate()
    {
        // Arrange
        var path = Path.Combine(_folder, LocalApiSettings.FileName);
        var settings = _settings with { AllowChanges = true };

        // Act
        settings.Save(path);
        settings.Save(path);

        // Assert
        Assert.That(LocalApiSettings.Load(path), Is.EqualTo(settings));
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }
    }

    [Test]
    public void Settings_NoFile_AreOff()
    {
        // Act
        var settings = LocalApiSettings.Load(Path.Combine(_folder, LocalApiSettings.FileName));

        // Assert
        Assert.That(settings, Is.EqualTo(new LocalApiSettings()));
        Assert.That(settings.Enabled, Is.False);
    }

    [Test]
    public async Task Service_PortTakenThenChanged_SaysSoAndThenRuns()
    {
        // Arrange
        await Start();
        await using var service = new LocalApiService(_host, _editor, Path.Combine(_folder, LocalApiSettings.FileName), Version);
        await service.UpdateAsync(_settings);
        var problem = service.Problem;
        int free;
        await using (var probe = new LocalApiServer(0, false, Api.HandleAsync))
        {
            free = probe.Port;
        }

        // Act
        await service.UpdateAsync(_settings with { Port = free });

        // Assert
        Assert.That(problem, Does.Contain(_server!.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(service.IsRunning, Is.True);
        Assert.That(service.Problem, Is.Null);
    }

    [Test]
    public async Task SettingsCard_NeverTurnedOnThenTurnedOn_ShowsTheWebhookWithoutItsKey()
    {
        // Arrange
        int free;
        await using (var probe = new LocalApiServer(0, false, Api.HandleAsync))
        {
            free = probe.Port;
        }

        await using var service = new LocalApiService(_host, _editor, Path.Combine(_folder, LocalApiSettings.FileName), Version);
        var card = new LocalApiSettingsViewModel(service);
        var before = card.WebhookShown;

        // Act
        await card.ApplyAsync(service.Settings with { Enabled = true, Port = free }, null);

        // Assert
        Assert.That(before, Does.EndWith("key=…"));
        Assert.That(card.WebhookAddress, Does.EndWith(service.Settings.WebhookKey));
        Assert.That(card.WebhookShown, Does.Not.Contain(service.Settings.WebhookKey));
    }

    [Test]
    public void McpConfig_WindowsPath_IsValidJsonWithThePath()
    {
        // Arrange
        const string Program = @"C:\Users\me\AppData\Local\DeckHost\current\DeckHost.App.exe";

        // Act
        var server = JsonDocument.Parse(LocalApiSettingsViewModel.McpConfig(Program)).RootElement.GetProperty("mcpServers").GetProperty("deckhost");

        // Assert
        Assert.That(server.GetProperty("command").GetString(), Is.EqualTo(Program));
        Assert.That(server.GetProperty("args")[0].GetString(), Is.EqualTo(McpHost.Argument));
    }

    // ---------------------------------------------------------------- AI control

    private async Task WithMcp(Func<McpClient, Task> use)
    {
        var path = Path.Combine(_folder, LocalApiSettings.FileName);
        _settings.Save(path);
        var toServer = new Pipe();
        var toClient = new Pipe();
        using var stop = new CancellationTokenSource();
        await using var transport = new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "test");
        var serving = McpHost.RunAsync(transport, path, stop.Token);
        await using (var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream())))
        {
            await use(client);
        }

        await stop.CancelAsync();
        await serving.ContinueWith(static _ => { }, TaskScheduler.Default);
    }

    private static string TextOf(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    [Test]
    public async Task Mcp_ListTools_MarksLookingAsReadOnlyAndChangingAsDestructive()
    {
        // Arrange
        await Start();
        IList<McpClientTool> tools = [];

        // Act
        await WithMcp(async client => tools = await client.ListToolsAsync());

        // Assert
        Assert.That(tools.Single(static tool => tool.Name == "get_layout").ProtocolTool.Annotations!.ReadOnlyHint, Is.True);
        Assert.That(tools.Single(static tool => tool.Name == "set_control").ProtocolTool.Annotations!.DestructiveHint, Is.True);
        Assert.That(tools.Select(static tool => tool.Description), Has.All.Not.Empty);
    }

    [Test]
    public async Task Mcp_ListTools_AsksOnlyForWhatIsNeeded()
    {
        // Arrange
        await Start();
        IList<McpClientTool> tools = [];

        // Act
        await WithMcp(async client => tools = await client.ListToolsAsync());

        // Assert
        var required = tools.Single(static tool => tool.Name == "set_control").JsonSchema.GetProperty("required").EnumerateArray().Select(static name => name.GetString());
        Assert.That(required, Is.EqualTo(new[] { "layout", "control" }));
    }

    [Test]
    public async Task Mcp_FindActions_ReturnsTheApisAnswer()
    {
        // Arrange
        await Start();
        var text = string.Empty;

        // Act
        await WithMcp(async client => text = TextOf(await client.CallToolAsync("find_actions", new Dictionary<string, object?> { ["search"] = "volume" })));

        // Assert
        Assert.That(text, Does.Contain("p:volume").And.Not.Contain("p:clock"));
    }

    [Test]
    public async Task Mcp_SetControlWithAWorkflow_SendsItToTheEditor()
    {
        // Arrange
        await Start();
        _settings = _settings with { AllowChanges = true };
        var workflow = JsonSerializer.SerializeToElement(new
        {
            nodes = new object[] { new { id = "n1", kind = "trigger", settings = new { on = "timer", every = 60 } }, new { id = "n2", kind = "action", action = "p:volume" } },
            links = new[] { new { from = "n1", to = "n2" } },
        });

        // Act
        CallToolResult? result = null;
        await WithMcp(async client => result = await client.CallToolAsync("set_control", new Dictionary<string, object?> { ["layout"] = LayoutId, ["control"] = KeyId, ["workflow"] = workflow }));

        // Assert
        Assert.That(result!.IsError, Is.Not.True, () => TextOf(result));
        var sent = _editor.Changes.Single().Change.Workflow!;
        Assert.That(sent.Nodes![0].Settings!["every"], Is.EqualTo("60"));
        Assert.That(sent.Links!.Single().To, Is.EqualTo("n2"));
    }

    [Test]
    public async Task Mcp_ApiTurnedOff_SaysHowToTurnItOn()
    {
        // Arrange
        await Start();
        _settings = _settings with { Enabled = false };
        CallToolResult? result = null;

        // Act
        await WithMcp(async client => result = await client.CallToolAsync("list_devices"));

        // Assert
        Assert.That(result!.IsError, Is.True);
        Assert.That(TextOf(result), Does.Contain("Local API and AI"));
    }

    [Test]
    public async Task Mcp_SeeControl_ReturnsAPicture()
    {
        // Arrange
        await Start();
        CallToolResult? result = null;

        // Act
        await WithMcp(async client => result = await client.CallToolAsync("see_control", new Dictionary<string, object?> { ["device"] = Device, ["control"] = KeyId }));

        // Assert
        Assert.That(result!.Content.Single(), Is.InstanceOf<ImageContentBlock>());
    }
}
