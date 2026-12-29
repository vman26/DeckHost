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
    private readonly ApiApp _user = ApiApp.Create("Script", ApiAccess.Use);
    private readonly ApiApp _changer = ApiApp.Create("Claude", ApiAccess.Change);
    private readonly ApiApp _hooks = ApiApp.Create("Doorbell", ApiAccess.Webhooks);
    private LocalApiSettings _settings;
    private LocalApiServer? _server;

    public LocalApiTests()
    {
        _host = new DeviceHostService([new FakeDevicePlugin()], [new TestApplicationPlugin("p", _action)], _store);
        _settings = new LocalApiSettings(Enabled: true) { Apps = [_user, _changer, _hooks] };
    }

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

        public List<ApiSharedWorkflow> Shared { get; } = [];

        public Task<ApiLayout> ChangeLayoutAsync(string layoutId, ApiLayoutChange change) => Task.FromResult(new ApiLayout(layoutId, change.Name ?? "Layout", Device, "profile", null, false));

        public Task<ApiLayout> CopyLayoutAsync(string layoutId, string? name) => Task.FromResult(new ApiLayout("copy", name ?? "Layout 2", Device, "profile", null, false));

        public Task<ApiLayout> DeleteLayoutAsync(string layoutId) => Task.FromResult(new ApiLayout(layoutId, "Layout", Device, "profile", null, false));

        public Task<ApiMoveResult> MoveControlAsync(string layoutId, string controlId, ApiMove move) => Task.FromResult(new ApiMoveResult(null, null, false));

        public Task<ApiChangeResult> EditWorkflowAsync(string layoutId, string controlId, ApiWorkflowEdit edit) => Task.FromResult(new ApiChangeResult(null, null));

        public Task<IReadOnlyList<ApiSharedWorkflow>> GetSharedWorkflowsAsync() => Task.FromResult<IReadOnlyList<ApiSharedWorkflow>>(Shared);

        public Task<ApiUndoResult> UndoAsync(bool redo) => Task.FromResult(new ApiUndoResult(redo ? "redo" : "undo", false));

        public Task<IReadOnlyList<ApiBackup>> GetBackupsAsync() => Task.FromResult<IReadOnlyList<ApiBackup>>([]);

        public Task<ApiBackup> BackUpAsync() => Task.FromResult(new ApiBackup("now", DateTimeOffset.UtcNow));

        public Task<ApiBackup> RestoreBackupAsync(string name) => Task.FromResult(new ApiBackup(name, DateTimeOffset.UtcNow));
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
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? _user.Key);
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
        var (status, _) = await Send(HttpMethod.Get, "devices", key: _hooks.Key);

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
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
    public async Task Request_AppRemoved_IsUnauthorized()
    {
        // Arrange
        await Start();
        _settings = _settings with { Apps = [_changer] };

        // Act
        var (status, _) = await Send(HttpMethod.Get, "devices");

        // Assert
        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private ApiRequest FromNetwork(params string[] path) =>
        new("POST", ["api", "v1", .. path], new Dictionary<string, string> { ["key"] = _hooks.Key }, new Dictionary<string, string> { ["Host"] = "192.168.1.2:9124" }, string.Empty, FromThisComputer: false);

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
        var request = FromNetwork("devices") with { Headers = new Dictionary<string, string> { ["Host"] = "127.0.0.1", ["Authorization"] = "Bearer " + _user.Key } };

        // Act
        var response = await Api.HandleAsync(request);

        // Assert
        Assert.That(response.Status, Is.EqualTo((int)HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task HandleAsync_WebhookFromTheNetworkWithAKeyThatOpensMore_IsForbidden()
    {
        // Arrange
        await Start();
        _settings = _settings with { WebhooksOnNetwork = true };

        // Act
        var response = await Api.HandleAsync(FromNetwork("webhooks", "door") with { Query = new Dictionary<string, string> { ["key"] = _changer.Key } });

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

        // Act
        var (status, _) = await Send(HttpMethod.Put, $"layouts/{LayoutId}/controls/{KeyId}", """{"action":"p:volume","settings":{"step":5,"mute":true}}""", _changer.Key);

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
        request.Headers.Add("X-DeckHost-Key", _user.Key);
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

        // Act
        _settings.Save(path);
        _settings.Save(path);

        // Assert
        var loaded = LocalApiSettings.Load(path);
        Assert.That((loaded.Enabled, loaded.Port), Is.EqualTo((_settings.Enabled, _settings.Port)));
        Assert.That(loaded.Apps, Is.EqualTo(_settings.Apps));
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
        Assert.That(settings.Enabled, Is.False);
        Assert.That(settings.Apps, Is.Empty);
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

    private LocalApiService Service() => new(_host, _editor, Path.Combine(_folder, LocalApiSettings.FileName), Version);

    private static async Task<ApiAppViewModel> Add(LocalApiSettingsViewModel card, string name, string access)
    {
        card.NewName = name;
        card.NewAccess = LocalApiSettingsViewModel.TextOf(access);
        await card.AddCommand.ExecuteAsync(null);
        return card.Apps.Single(app => app.Name == name);
    }

    [Test]
    public async Task SettingsCard_AppAdded_ShowsItsKeyAndCanCopyIt()
    {
        // Arrange
        await using var service = Service();
        var card = new LocalApiSettingsViewModel(service);
        var copied = string.Empty;
        card.CopyRequested += text => copied = text;

        // Act
        var row = await Add(card, "Claude", ApiAccess.Change);
        row.CopyKeyCommand.Execute(null);

        // Assert
        var saved = LocalApiSettings.Load(Path.Combine(_folder, LocalApiSettings.FileName)).Apps.Single();
        Assert.That(saved.Access, Is.EqualTo(ApiAccess.Change));
        Assert.That(row.ShownKey, Is.EqualTo(saved.Key));
        Assert.That(copied, Is.EqualTo(saved.Key));
    }

    [Test]
    public async Task SettingsCard_KeyHidden_DoesNotShowTheKey()
    {
        // Arrange
        await using var service = Service();
        var row = await Add(new LocalApiSettingsViewModel(service), "Claude", ApiAccess.Use);

        // Act
        row.ToggleKeyCommand.Execute(null);

        // Assert
        Assert.That(row.ShownKey, Does.Not.Contain(service.Settings.Apps.Single().Key));
    }

    [TestCase(ApiAccess.Use, "/api/v1/devices")]
    [TestCase(ApiAccess.Webhooks, "/api/v1/webhooks/my-hook?key=")]
    public async Task SettingsCard_AppAdded_GivesAnExampleForWhatItMayDo(string access, string expected)
    {
        // Arrange
        await using var service = Service();

        // Act
        var row = await Add(new LocalApiSettingsViewModel(service), "Doorbell", access);

        // Assert
        Assert.That(row.Example, Does.Contain(expected).And.Contain(service.Settings.Apps.Single().Key));
    }

    [Test]
    public async Task SettingsCard_NameAlreadyInTheList_AddsNothing()
    {
        // Arrange
        await using var service = Service();
        var card = new LocalApiSettingsViewModel(service);
        await Add(card, "Claude", ApiAccess.Use);

        // Act
        card.NewName = "claude";
        await card.AddCommand.ExecuteAsync(null);

        // Assert
        Assert.That(service.Settings.Apps, Has.Count.EqualTo(1));
    }

    private async Task<LocalApiService> RunningService()
    {
        int free;
        await using (var probe = new LocalApiServer(0, false, Api.HandleAsync))
        {
            free = probe.Port;
        }

        var service = Service();
        await service.UpdateAsync(new LocalApiSettings(Enabled: true) { Port = free });
        return service;
    }

    [Test]
    public async Task SettingsCard_OpenPage_OpensTheAddressThatAnswers()
    {
        // Arrange
        await using var service = await RunningService();
        var opened = string.Empty;
        var card = new LocalApiSettingsViewModel(service) { OpenInBrowser = address => (opened = address).Length > 0 };

        // Act
        card.OpenPageCommand.Execute(null);

        // Assert
        Assert.That((await _http.GetAsync(opened)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(card.Notice, Does.Contain(opened));
    }

    [Test]
    public async Task SettingsCard_OpenPageWithoutABrowser_CopiesAndShowsTheAddress()
    {
        // Arrange
        await using var service = await RunningService();
        var card = new LocalApiSettingsViewModel(service) { OpenInBrowser = static _ => false };
        var copied = string.Empty;
        card.CopyRequested += text => copied = text;

        // Act
        card.OpenPageCommand.Execute(null);

        // Assert
        Assert.That(copied, Is.EqualTo(card.PageAddress));
        Assert.That(card.Notice, Does.Contain(card.PageAddress));
    }

    [Test]
    public async Task SettingsCard_OpenPageWhileTheApiIsOff_SaysSoAndOpensNothing()
    {
        // Arrange
        await using var service = Service();
        var opened = false;
        var card = new LocalApiSettingsViewModel(service) { OpenInBrowser = _ => opened = true };

        // Act
        card.OpenPageCommand.Execute(null);

        // Assert
        Assert.That(opened, Is.False);
        Assert.That(card.Notice, Does.Contain(card.PageAddress));
    }

    [Test]
    public async Task SettingsCard_AppRemoved_KeepsTheOthers()
    {
        // Arrange
        await using var service = Service();
        var card = new LocalApiSettingsViewModel(service);
        var gone = await Add(card, "Claude", ApiAccess.Use);
        await Add(card, "Doorbell", ApiAccess.Webhooks);

        // Act
        await gone.RemoveCommand.ExecuteAsync(null);

        // Assert
        Assert.That(service.Settings.Apps.Select(static app => app.Name), Is.EqualTo(new[] { "Doorbell" }));
        Assert.That(card.Apps, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Service_AppUsedIt_RemembersWhenAfterARestart()
    {
        // Arrange
        int free;
        await using (var probe = new LocalApiServer(0, false, Api.HandleAsync))
        {
            free = probe.Port;
        }

        await using (var service = Service())
        {
            await service.UpdateAsync(_settings with { Port = free });
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{free}/api/v1");
            request.Headers.Add("X-DeckHost-Key", _user.Key);
            using var response = await _http.SendAsync(request);
        }

        // Act
        await using var restarted = Service();

        // Assert
        Assert.That(restarted.LastUsed(_user.Id), Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(1)));
        Assert.That(restarted.LastUsed(_changer.Id), Is.Null);
    }

    [Test]
    public void McpConfig_WindowsPath_IsValidJsonWithThePath()
    {
        // Arrange
        const string Program = @"C:\Users\me\AppData\Local\DeckHost\current\DeckHost.App.exe";

        // Act
        var server = JsonDocument.Parse(DeckHost.App.Assistant.McpServersFile.Example(Program, _changer.Id)).RootElement.GetProperty("mcpServers").GetProperty("deckhost");

        // Assert
        Assert.That(server.GetProperty("command").GetString(), Is.EqualTo(Program));
        Assert.That(server.GetProperty("args").EnumerateArray().Select(static argument => argument.GetString()), Is.EqualTo(new[] { McpHost.Argument, _changer.Id }));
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
        var serving = McpHost.RunAsync(transport, path, _changer.Id, stop.Token);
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
    public async Task Mcp_AppRemoved_SaysToAskForAccess()
    {
        // Arrange
        await Start();
        _settings = _settings with { Apps = [_user] };
        CallToolResult? result = null;

        // Act
        await WithMcp(async client => result = await client.CallToolAsync("list_devices"));

        // Assert
        Assert.That(result!.IsError, Is.True);
        Assert.That(TextOf(result), Does.Contain("access"));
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

    [TestCase(ApiAccess.Use, HttpStatusCode.OK)]
    [TestCase(ApiAccess.Webhooks, HttpStatusCode.Forbidden)]
    public async Task HandleAsync_FromDeckHostItselfWhileTheApiIsOff_GoesByWhatItMayDo(string access, HttpStatusCode expected)
    {
        // Arrange
        await Start();
        _settings = _settings with { Enabled = false };
        var request = new ApiRequest("GET", ["api", "v1", "devices"], new Dictionary<string, string>(), new Dictionary<string, string>(), string.Empty, FromThisComputer: true);

        // Act
        var response = await Api.HandleAsync(request, ApiApp.Create("DeckHost", access));

        // Assert
        Assert.That(response.Status, Is.EqualTo((int)expected));
    }
}
