using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins.Isolation;
using DeckHost.Core.State;
using DeckHost.Plugin.AiSessions;

namespace DeckHost.Tests;

/// <summary>The AI Sessions plugin: what the agents' hooks report, the settings files they go in, and the keys.</summary>
public sealed class AiSessionsTests : IDisposable
{
    private const string Device = "dev";
    private const string Profile = "profile";
    private const string Folder = "/work/shop";
    private const string Session = "s1";
    private const string Command = "npm test";
    private const string AllowReply = "\"behavior\":\"allow\"";
    private const string DenyReply = "\"behavior\":\"deny\"";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly string _home = Directory.CreateTempSubdirectory("deckhost ai's ").FullName;
    private readonly ManualClock _clock = new();
    private readonly VariableStore _variables = new();
    private readonly SilentHost _host = new();
    private readonly List<string> _opened = [];
    private readonly AgentHub _hub;
    private readonly AiSessionsPlugin _plugin;

    public AiSessionsTests()
    {
        _hub = new AgentHub(Path.Combine(_home, "data"), _home, _clock, static () => null) { Open = _opened.Add };
        _plugin = new AiSessionsPlugin(_hub);
    }

    public void Dispose()
    {
        _plugin.Dispose();
        _variables.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    // ---------------------------------------------------------------- what the hooks report

    [TestCase("claude", "SessionStart", """{"session_id":"s1","cwd":"/work/shop"}""", nameof(SessionState.Idle))]
    [TestCase("claude", "UserPromptSubmit", """{"session_id":"s1","cwd":"/work/shop"}""", nameof(SessionState.Working))]
    [TestCase("claude", "Notification", """{"session_id":"s1","cwd":"/work/shop","notification_type":"permission_prompt"}""", nameof(SessionState.Waiting))]
    [TestCase("claude", "PermissionRequest", """{"session_id":"s1","cwd":"/work/shop","tool_name":"AskUserQuestion","tool_input":{}}""", nameof(SessionState.Waiting))]
    [TestCase("claude", "StopFailure", """{"session_id":"s1","cwd":"/work/shop"}""", nameof(SessionState.Failed))]
    [TestCase("codex", "Stop", """{"session_id":"s1","cwd":"/work/shop"}""", nameof(SessionState.Finished))]
    [TestCase("codex", "Interrupt", """{"session_id":"s1","cwd":"/work/shop"}""", nameof(SessionState.Idle))]
    [TestCase("copilot", "userPromptSubmitted", """{"sessionId":"s1","cwd":"/work/shop"}""", nameof(SessionState.Working))]
    [TestCase("copilot", "agentStop", """{"sessionId":"s1","cwd":"/work/shop"}""", nameof(SessionState.Finished))]
    [TestCase("copilot", "notification", """{"sessionId":"s1","cwd":"/work/shop","notification_type":"permission_prompt"}""", nameof(SessionState.Waiting))]
    [TestCase("cursor", "beforeSubmitPrompt", """{"conversation_id":"s1","workspace_roots":["/work/shop"]}""", nameof(SessionState.Working))]
    [TestCase("cursor", "stop", """{"conversation_id":"s1","workspace_roots":["/work/shop"],"status":"error"}""", nameof(SessionState.Failed))]
    [TestCase("cursor", "stop", """{"conversation_id":"s1","workspace_roots":["/work/shop"],"status":"completed"}""", nameof(SessionState.Finished))]
    [TestCase("antigravity", "PreInvocation", """{"conversationId":"s1","workspacePaths":["/work/shop"]}""", nameof(SessionState.Working))]
    [TestCase("antigravity", "Stop", """{"conversationId":"s1","workspacePaths":["/work/shop"],"fullyIdle":true}""", nameof(SessionState.Finished))]
    public void Apply_AnAppsReport_ShowsTheSessionsStateAndProject(string app, string eventName, string input, string expected)
    {
        // Act
        Report(app, eventName, input);

        // Assert
        var session = Expect.Single(_hub.Board.Sessions);
        Assert.That(session.State.ToString(), Is.EqualTo(expected));
        Assert.That(session.Project, Is.EqualTo("shop"));
    }

    [TestCase("claude", "Notification", """{"session_id":"s1","notification_type":"auth_success"}""")]
    [TestCase("claude", "SomethingNew", """{"session_id":"s1"}""")]
    [TestCase("claude", "Stop", """{"session_id":"s1","cursor_version":"3.0"}""")]
    [TestCase("codex", "Stop", """{"cwd":"/work/shop"}""")]
    [TestCase("codex", "Stop", "[]")]
    public void Translate_AReportThatSaysNothingAboutASession_IsIgnored(string app, string eventName, string input)
    {
        // Act
        var report = Translate(app, eventName, input);

        // Assert
        Assert.That(report, Is.Null);
    }

    [Test]
    public void Apply_AToolReportThatArrivesAfterTheTurnEnded_LeavesTheSessionFinished()
    {
        // Arrange
        Report("claude", "Stop", """{"session_id":"s1"}""");

        // Act
        Report("claude", "PostToolUse", """{"session_id":"s1","tool_name":"Bash","tool_input":{"command":"ls"}}""");

        // Assert
        Assert.That(Expect.Single(_hub.Board.Sessions).State, Is.EqualTo(SessionState.Finished));
    }

    [Test]
    public void Apply_ToolFinishedAfterTheAnswerInTheTerminal_ClosesItsRequestOnly()
    {
        // Arrange
        var answered = Ask("claude", Command);
        var open = Ask("claude", "npm run build");

        // Act
        Report("claude", "PostToolUse", ToolInput(Command));

        // Assert
        Assert.That(answered.Answer.IsCompleted, Is.True);
        Assert.That(_hub.Board.CurrentRequest, Is.SameAs(open));
        Assert.That(Expect.Single(_hub.Board.Sessions).State, Is.EqualTo(SessionState.Waiting));
    }

    [Test]
    public void Sweep_ASessionThatStoppedReporting_IsDropped()
    {
        // Arrange
        Report("claude", "UserPromptSubmit", """{"session_id":"s1"}""");
        _clock.Advance(SessionBoard.ForgetAfter + TimeSpan.FromMinutes(1));

        // Act
        _hub.Board.Sweep();

        // Assert
        Assert.That(_hub.Board.Sessions, Is.Empty);
    }

    [TestCase("a\nb", "a ⏎ b")]
    [TestCase("safe\u202Etxt", "safe\uFFFDtxt")]
    [TestCase("ls\u001b[2K", "ls\uFFFD[2K")]
    public void Describe_ACommandWithHiddenCharacters_MakesThemVisible(string command, string expected)
    {
        // Arrange
        using var input = JsonDocument.Parse(new JsonObject { ["command"] = command }.ToJsonString());

        // Act
        var text = HookTranslator.Describe("Bash", input.RootElement);

        // Assert
        Assert.That(text, Is.EqualTo(expected));
    }

    // ---------------------------------------------------------------- the settings files

    [TestCase("claude")]
    [TestCase("codex")]
    [TestCase("copilot")]
    [TestCase("cursor")]
    [TestCase("antigravity")]
    public void Connect_AnAppWithoutSettings_ConnectsAndDisconnects(string id)
    {
        // Arrange
        var app = AgentApp.Find(id)!;

        // Act
        _hub.Installer.Connect(app);
        var connected = _hub.Installer.IsConnected(app);
        _hub.Installer.Disconnect(app);

        // Assert
        Assert.That(connected, Is.True);
        Assert.That(_hub.Installer.IsConnected(app), Is.False);
    }

    [Test]
    public void Disconnect_SettingsWithHooksOfTheUsersOwn_BringsBackWhatWasThere()
    {
        // Arrange
        const string Own = """{"model":"opus","hooks":{"Stop":[{"hooks":[{"type":"command","command":"say done"}]}]},"env":{"PRICE":1.50}}""";
        var file = WriteSettings(AgentApp.Claude, Own);
        _hub.Installer.Connect(AgentApp.Claude);

        // Act
        _hub.Installer.Disconnect(AgentApp.Claude);

        // Assert
        Assert.That(JsonNode.Parse(File.ReadAllText(file))!.ToJsonString(), Is.EqualTo(Own));
    }

    [Test]
    public void Connect_Twice_AddsEachHookOnce()
    {
        // Arrange
        _hub.Installer.Connect(AgentApp.Codex);
        var once = File.ReadAllText(_hub.Installer.FileOf(AgentApp.Codex));

        // Act
        _hub.Installer.Connect(AgentApp.Codex);

        // Assert
        Assert.That(File.ReadAllText(_hub.Installer.FileOf(AgentApp.Codex)), Is.EqualTo(once));
    }

    [Test]
    public void Connect_ExistingSettings_KeepsACopy()
    {
        // Arrange
        const string Before = """{"model":"opus"}""";
        WriteSettings(AgentApp.Claude, Before);

        // Act
        _hub.Installer.Connect(AgentApp.Claude);

        // Assert
        var copy = Expect.Single(Directory.GetFiles(Path.Combine(_home, "data", "backups")));
        Assert.That(File.ReadAllText(copy), Is.EqualTo(Before));
    }

    [TestCase("{ not json")]
    [TestCase("[]")]
    [TestCase("""{"hooks":[]}""")]
    [TestCase("""{"a":1,"a":2}""")]
    public void Connect_SettingsItDoesNotUnderstand_LeavesThemAlone(string content)
    {
        // Arrange
        var file = WriteSettings(AgentApp.Claude, content);

        // Act
        TestDelegate connect = () => _hub.Installer.Connect(AgentApp.Claude);

        // Assert
        Assert.That(connect, Throws.TypeOf<ConnectException>());
        Assert.That(File.ReadAllText(file), Is.EqualTo(content));
    }

    [TestCase("2.1.334", false)]
    [TestCase("2.1.335", true)]
    public void Connect_ClaudeCode_OnlyAddsTheInterruptEventWhereItIsKnown(string version, bool expected)
    {
        // Arrange
        var installer = new HookInstaller(_hub.Relay, _home, static _ => null, () => Version.Parse(version));

        // Act
        var preview = JsonNode.Parse(installer.Preview(AgentApp.Claude))!;

        // Assert
        Assert.That(preview["hooks"]!["Interrupt"] is not null, Is.EqualTo(expected));
    }

    // ---------------------------------------------------------------- the hook script, run the way the apps run it

    [Test]
    public async Task HookCommand_WhileDeckHostRuns_ReportsTheSession()
    {
        // Arrange
        AssumeCurl();

        // Act
        await RunHookAsync(AgentApp.Codex, "UserPromptSubmit", """{"session_id":"s1","cwd":"/work/shop","prompt":"Größe prüfen"}""");

        // Assert
        Assert.That(Expect.Single(_hub.Board.Sessions).State, Is.EqualTo(SessionState.Working));
    }

    [TestCase("codex", "PermissionRequest", "{}")]
    [TestCase("cursor", "beforeSubmitPrompt", """{"continue":true}""")]
    [TestCase("antigravity", "Stop", """{"decision":"stop"}""")]
    public async Task HookCommand_WithoutDeckHost_ChangesNothingAndSucceeds(string app, string eventName, string expected)
    {
        // Arrange
        _hub.Dispose();

        // Act
        var (exitCode, output) = await RunHookAsync(AgentApp.Find(app)!, eventName, """{"session_id":"s1"}""");

        // Assert
        Assert.That((exitCode, output.Trim()), Is.EqualTo((0, expected)));
    }

    [TestCase(true, AllowReply)]
    [TestCase(false, DenyReply)]
    public async Task HookCommand_ForAPermission_PrintsTheAnswerFromTheDeck(bool allow, string expected)
    {
        // Arrange
        AssumeCurl();
        var hook = RunHookAsync(AgentApp.Claude, "PermissionRequest", ToolInput(Command));
        var request = await RequestAsync();

        // Act
        _hub.Board.Decide(request.Number, allow);
        var (_, output) = await hook;

        // Assert
        Assert.That(output, Does.Contain(expected));
    }

    [Test]
    public async Task HookCommand_ForCodexWithoutAnAnswerKeyInView_DoesNotWait()
    {
        // Arrange
        AssumeCurl();

        // Act
        var (_, output) = await RunHookAsync(AgentApp.Codex, "PermissionRequest", ToolInput(Command));

        // Assert
        Assert.That(output.Trim(), Is.EqualTo(HookReply.None));
        Assert.That(_hub.Board.CurrentRequest, Is.Null);
        Assert.That(Expect.Single(_hub.Board.Sessions).State, Is.EqualTo(SessionState.Waiting));
    }

    // ---------------------------------------------------------------- the local server

    [TestCase("/hook")]
    [TestCase("/connect?app=claude")]
    [TestCase("/disconnect?app=claude")]
    public async Task Server_ARequestWithoutTheKey_IsRefused(string path)
    {
        // Arrange
        using var client = new HttpClient();

        // Act
        using var reply = await client.PostAsync(new Uri($"http://127.0.0.1:{_hub.Port}{path}"), new StringContent("{}"));

        // Assert
        Assert.That((int)reply.StatusCode, Is.EqualTo(403));
        Assert.That(_hub.AnyConnected, Is.False);
    }

    [Test]
    public async Task Server_ThePageUnderAnotherHostName_IsRefused()
    {
        // Arrange
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, _hub.ConnectPage) { Headers = { Host = $"evil.example:{_hub.Port}" } };

        // Act
        using var reply = await client.SendAsync(request);

        // Assert
        Assert.That((int)reply.StatusCode, Is.EqualTo(403));
    }

    // ---------------------------------------------------------------- the keys

    [Test]
    public void AiSessionKeys_WithoutAFolder_ShareOutTheSessionsThatNeedTheUserFirst()
    {
        // Arrange
        ConnectAnApp();
        Report("claude", "UserPromptSubmit", """{"session_id":"s1","cwd":"/work/shop"}""");
        Report("claude", "Notification", """{"session_id":"s2","cwd":"/work/blog","notification_type":"permission_prompt"}""");
        Show(SessionAction.ActionId, "key.10");
        Show(SessionAction.ActionId, "key.9");

        // Act
        var first = Draw(SessionAction.ActionId, "key.9");
        var second = Draw(SessionAction.ActionId, "key.10");

        // Assert
        Assert.That(first, Does.Contain("blog").And.Contain("Needs you"));
        Assert.That(second, Does.Contain("shop").And.Contain("Working"));
    }

    [Test]
    public void AiSessionKey_WithAFolder_StaysOnThatProject()
    {
        // Arrange
        ConnectAnApp();
        Report("claude", "UserPromptSubmit", """{"session_id":"s1","cwd":"/work/shop"}""");
        Report("claude", "UserPromptSubmit", """{"session_id":"s2","cwd":"/work/blog"}""");
        var settings = ActionSettings.Empty.With(SessionAction.FolderKey, "blog");
        Show(SessionAction.ActionId, "key.0", settings);

        // Act
        var drawn = Draw(SessionAction.ActionId, "key.0", settings);

        // Assert
        Assert.That(drawn, Does.Contain("blog"));
    }

    [Test]
    public void AiSessionKey_PressedOnACodexSession_OpensItsChat()
    {
        // Arrange
        ConnectAnApp();
        Report("codex", "Stop", """{"session_id":"s1","cwd":"/work/shop"}""");
        Show(SessionAction.ActionId, "key.0");

        // Act
        Press(SessionAction.ActionId, "key.0");

        // Assert
        Assert.That(() => _opened.ToArray(), Is.EqualTo(new[] { "codex://threads/s1" }).After(5000, 20));
    }

    [Test]
    public void AllowKey_PressedBeforeTheRequestCouldBeRead_DoesNothing()
    {
        // Arrange
        var request = AskWithKeyInView(AnswerAction.AllowId, Command);

        // Act
        Press(AnswerAction.AllowId, "key.0");

        // Assert
        Assert.That(request.Answer.IsCompleted, Is.False);
    }

    [Test]
    public async Task AllowKey_PressedAfterTheRequestWasShown_AllowsIt()
    {
        // Arrange
        var request = AskWithKeyInView(AnswerAction.AllowId, Command);
        _clock.Advance(AnswerAction.PageTime);

        // Act
        Press(AnswerAction.AllowId, "key.0");

        // Assert
        Assert.That(await request.Answer.WaitAsync(Patience), Is.True);
        Assert.That(Expect.Single(_hub.Board.Sessions).State, Is.EqualTo(SessionState.Working));
    }

    [Test]
    public void AllowKey_OnALongCommand_NeedsAllItsPartsShownFirst()
    {
        // Arrange
        var request = AskWithKeyInView(AnswerAction.AllowId, string.Join(' ', Enumerable.Repeat("argument", 40)));
        _clock.Advance(AnswerAction.PageTime * 2);

        // Act
        Press(AnswerAction.AllowId, "key.0");

        // Assert
        Assert.That(request.Answer.IsCompleted, Is.False);
    }

    [Test]
    public void AllowKey_OnACommandTooLongToShow_NeverAllowsIt()
    {
        // Arrange
        var request = AskWithKeyInView(AnswerAction.AllowId, new string('x', HookTranslator.MaxText + 50));
        _clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        Press(AnswerAction.AllowId, "key.0");

        // Assert
        Assert.That(request.Answer.IsCompleted, Is.False);
        Assert.That(Draw(AnswerAction.AllowId, "key.0"), Does.Contain("Too long"));
    }

    [Test]
    public void AllowKey_PressedForARequestThatWasJustReplaced_LeavesTheNewOneOpen()
    {
        // Arrange
        var first = AskWithKeyInView(AnswerAction.AllowId, Command);
        var second = Ask("codex", "rm -rf build");
        _clock.Advance(AnswerAction.PageTime);
        _hub.Board.Withdraw(first);

        // Act
        Press(AnswerAction.AllowId, "key.0");

        // Assert
        Assert.That(second.Answer.IsCompleted, Is.False);
    }

    [Test]
    public async Task DenyKey_Pressed_DeniesAtOnce()
    {
        // Arrange
        var request = AskWithKeyInView(AnswerAction.DenyId, Command);

        // Act
        Press(AnswerAction.DenyId, "key.0");

        // Assert
        Assert.That(await request.Answer.WaitAsync(Patience), Is.False);
    }

    [Test]
    public void AllowKey_ShowingARequest_DrawsTheWholeCommandOverItsParts()
    {
        // Arrange
        AskWithKeyInView(AnswerAction.AllowId, "echo one two three four five six seven eight nine twelve");
        var firstPart = Draw(AnswerAction.AllowId, "key.0");
        _clock.Advance(AnswerAction.PageTime);

        // Act
        var secondPart = Draw(AnswerAction.AllowId, "key.0");

        // Assert
        Assert.That(firstPart, Does.Contain("one").And.Contain("1/2"));
        Assert.That(secondPart, Does.Contain("twelve").And.Contain("2/2"));
    }

    [Test]
    public void OnAppear_WithSessions_PublishesTheCountsForWorkflows()
    {
        // Arrange
        Ask("claude", Command);

        // Act
        Show("ai.needs-you", "key.0");

        // Assert
        Assert.That(_variables.TryGetValue<string>(VariableKeys.UserVariable(AgentHub.WaitingVariable), out var waiting) ? waiting : null, Is.EqualTo("1"));
    }

    [TestCase("claude", "claude://code/new?folder=C%3A%5Cwork%20a&q=Fix%20it%20%26%20test")]
    [TestCase("codex", "codex://threads/new?path=C%3A%5Cwork%20a&prompt=Fix%20it%20%26%20test")]
    public void LinkFor_AFolderAndAPrompt_EncodesBoth(string app, string expected)
    {
        // Arrange
        var settings = ActionSettings.Empty.With("app", app).With("folder", @"C:\work a").With("prompt", "Fix it & test");

        // Act
        var link = NewSessionAction.LinkFor(settings);

        // Assert
        Assert.That(link, Is.EqualTo(expected));
    }

    // ---------------------------------------------------------------- helpers

    private static string ToolInput(string command) =>
        new JsonObject { ["session_id"] = Session, ["cwd"] = Folder, ["tool_name"] = "Bash", ["tool_input"] = new JsonObject { ["command"] = command } }.ToJsonString();

    private static HookEvent? Translate(string app, string eventName, string input)
    {
        using var document = JsonDocument.Parse(input);
        return HookTranslator.Translate(AgentApp.Find(app)!, eventName, document.RootElement);
    }

    private PermissionRequest? Report(string app, string eventName, string input) => _hub.Board.Apply(Translate(app, eventName, input)!);

    private PermissionRequest Ask(string app, string command) => Report(app, "PermissionRequest", ToolInput(command))!;

    private PermissionRequest AskWithKeyInView(string action, string command)
    {
        var request = Ask("claude", command);
        Show(action, "key.0");
        Draw(action, "key.0");
        return request;
    }

    private void ConnectAnApp()
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"http://127.0.0.1:{_hub.Port}/connect?app=cursor"));
        request.Headers.Add("X-Key", _hub.ConnectPage.Query["?key=".Length..]);
        client.Send(request).Dispose();
        Assume.That(_hub.AnyConnected, Is.True);
    }

    private string WriteSettings(AgentApp app, string content)
    {
        var file = _hub.Installer.FileOf(app);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private IDeckAction Action(string id) => _plugin.Actions.Single(action => action.Id == id);

    private ActionContext Context(string control, ActionSettings? settings, InputCapabilities input = InputCapabilities.None) =>
        new(Device, control, _variables, input, 1) { ProfileId = Profile, Host = _host, Settings = settings ?? ActionSettings.Empty };

    private void Show(string action, string control, ActionSettings? settings = null) => Action(action).OnAppear(Context(control, settings));

    private void Press(string action, string control) => Action(action).Execute(Context(control, null, InputCapabilities.Press));

    /// <summary>All the text the key draws.</summary>
    private string Draw(string action, string control, ActionSettings? settings = null)
    {
        var surface = new RecordingRenderContext(new WireContext(Device, control, Profile, settings ?? ActionSettings.Empty) { Width = 112, Height = 112 }, _variables);
        Action(action).Render(surface);
        return string.Join(" | ", surface.Commands.Select(static command => command.Text));
    }

    private async Task<PermissionRequest> RequestAsync()
    {
        var waited = Stopwatch.StartNew();
        while (_hub.Board.CurrentRequest is null && waited.Elapsed < Patience)
        {
            await Task.Delay(20);
        }

        return _hub.Board.CurrentRequest!;
    }

    private static void AssumeCurl() =>
        Assume.That(OperatingSystem.IsWindows() ? File.Exists(Path.Combine(Environment.SystemDirectory, "curl.exe")) : File.Exists("/usr/bin/curl") || File.Exists("/usr/local/bin/curl"), "curl is installed");

    /// <summary>Runs the command that <see cref="HookInstaller"/> writes, in the shell the app uses for it.</summary>
    private async Task<(int ExitCode, string Output)> RunHookAsync(AgentApp app, string eventName, string input)
    {
        var start = !OperatingSystem.IsWindows()
            ? new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", _hub.Relay.ShellCommand(app, eventName) } }
            : app == AgentApp.Claude || app == AgentApp.Cursor
                ? new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-Command", _hub.Relay.PowerShellCommand(app, eventName) } }
                : new ProcessStartInfo("cmd.exe", $"/C \"{_hub.Relay.ShellCommand(app, eventName)}\"");
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;
        start.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        using var process = Process.Start(start)!;
        try
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Without DeckHost the script doesn't read its input.
        }

        var output = await process.StandardOutput.ReadToEndAsync().WaitAsync(Patience);
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan time) => _now += time;
    }

    private sealed class SilentHost : IActionHost
    {
        public void RequestRender(string deviceId)
        {
        }

        public void ActivateProfile(string deviceId, string profileIdOrName)
        {
        }

        public void ActivateRelativeProfile(string deviceId, int offset)
        {
        }
    }
}
