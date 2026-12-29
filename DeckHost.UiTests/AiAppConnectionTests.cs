using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using DeckHost.App.Assistant;
using DeckHost.App.Mcp;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Core.Api;
using ModelContextProtocol.Server;

namespace DeckHost.UiTests;

/// <summary>Opening the app of the user's plan, with a stand-in for it.</summary>
public sealed class AiAppConnectionTests
{
    private const string Program = "/home/me/.local/bin/codex";
    private static readonly AiApp Codex = AiApp.All.Single(static app => app.Command == "codex");

    private sealed class FakeApp(string? program = Program) : IAiApps
    {
        public List<string> Commands { get; } = [];

        public bool Opened { get; private set; }

        public string? AddProblem { get; init; }

        public string? Find(AiApp app) => program;

        public void Run(string program, IReadOnlyList<string> arguments)
        {
            Commands.Add(string.Join(' ', arguments));
            if (arguments[1] == "remove")
            {
                throw new InvalidOperationException("No user-scoped MCP server found with name: deckhost");
            }

            if (AddProblem is not null)
            {
                throw new InvalidOperationException(AddProblem);
            }
        }

        public List<string> Questions { get; } = [];

        public void Open(AiApp app, string program, string question)
        {
            Opened = true;
            Questions.Add(question);
        }
    }

    private static LocalApiService Service(TestEditor editor, LocalApiSettings? settings = null)
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var path = Path.Combine(editor.Root, LocalApiSettings.FileName);
        ((settings ?? new LocalApiSettings()) with { Port = ((IPEndPoint)free.LocalEndpoint).Port }).Save(path);
        return new LocalApiService(editor.Host, editor.Main, path, "1.0.0");
    }

    private static async Task<AiAppSetupViewModel> OpenApp(LocalApiService service, IAiApps app, AiApp? picked = null)
    {
        var setup = new AiAppSetupViewModel(new AiAppConnection(service, app)) { AppTitle = (picked ?? Codex).Title };
        await setup.ConnectCommand.ExecuteAsync(null);
        return setup;
    }

    [AvaloniaTest]
    public async Task OpenApp_FirstTime_GivesAccessConnectsAndOpens()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();

        // Act
        await OpenApp(service, fake);

        // Assert
        var app = service.Settings.Apps.Single();
        Assert.That((app.Name, app.Access), Is.EqualTo((Codex.Name, ApiAccess.Change)));
        Assert.That(service.IsRunning, Is.True);
        Assert.That(fake.Commands[^1], Does.StartWith("mcp add deckhost -- ").And.EndWith($" --mcp {app.Id}"));
        Assert.That(fake.Opened, Is.True);
    }

    [AvaloniaTest]
    public async Task OpenApp_UserLimitedItBefore_KeepsThatAndAddsNoSecondApp()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var limited = ApiApp.Create(Codex.Name, ApiAccess.Use);
        await using var service = Service(editor, new LocalApiSettings { Apps = [limited] });

        // Act
        await OpenApp(service, new FakeApp());

        // Assert
        Assert.That(service.Settings.Apps, Is.EqualTo(new[] { limited }));
    }

    [AvaloniaTest]
    public async Task OpenApp_NotInstalled_SaysSoAndGivesNoAccess()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);

        // Act
        var panel = await OpenApp(service, new FakeApp(program: null));

        // Assert
        Assert.That(panel.Status, Does.Contain("isn't installed").And.Contain("a different program from the ChatGPT desktop app"));
        Assert.That(service.Settings.Enabled, Is.False);
        Assert.That(service.Settings.Apps, Is.Empty);
    }

    [AvaloniaTest]
    public async Task OpenApp_ConnectingFails_ShowsItsReasonAndOpensNothing()
    {
        // Arrange
        const string Reason = "MCP servers are managed by your organization";
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp { AddProblem = Reason };

        // Act
        var panel = await OpenApp(service, fake);

        // Assert
        Assert.That(panel.Status, Does.Contain(Reason));
        Assert.That(fake.Opened, Is.False);
    }

    [AvaloniaTest]
    public async Task OpenApp_ClaudeDesktopFirstTime_ShowsHowToChooseTheExtensionInItsSettings()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();
        var copied = string.Empty;
        var setup = new AiAppSetupViewModel(new AiAppConnection(service, fake)) { AppTitle = AiApp.ClaudeDesktop.Title };
        setup.CopyRequested += text => copied = text;

        // Act
        await setup.ConnectCommand.ExecuteAsync(null);

        // Assert
        var extension = Path.Combine(editor.Root, ClaudeExtension.FileName);
        Assert.That(File.Exists(extension), Is.True);
        Assert.That(copied, Is.EqualTo(extension));
        Assert.That(setup.Steps.Select(static step => step.Copy), Does.Contain(extension));
        Assert.That(fake.Questions, Is.EqualTo(new[] { string.Empty }), "a question makes no sense before DeckHost is installed there");
        Assert.That(setup.IsWaiting, Is.True);
    }

    [AvaloniaTest]
    public async Task OpenApp_ClaudeDesktopStartsDeckHost_SaysThatItWorks()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var setup = await OpenApp(service, new FakeApp(), AiApp.ClaudeDesktop);

        // Act
        await ConnectAsTheExtensionDoes(editor, service);
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That((setup.IsDone, setup.IsConnected, setup.IsWaiting), Is.EqualTo((true, true, false)));
    }

    [AvaloniaTest]
    public async Task OpenApp_ClaudeDesktopHasConnectedBefore_OpensAChat()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();
        await OpenApp(service, fake, AiApp.ClaudeDesktop);
        await ConnectAsTheExtensionDoes(editor, service);

        // Act
        var setup = await OpenApp(service, fake, AiApp.ClaudeDesktop);

        // Assert
        Assert.That(fake.Questions[^1], Is.EqualTo(AiAppConnection.FirstQuestion));
        Assert.That((setup.Steps.Count, setup.CanSetUpAgain), Is.EqualTo((0, true)));
    }

    [AvaloniaTest]
    public async Task SetUpAgain_ClaudeDesktopHasConnectedBefore_ShowsTheSteps()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();
        await OpenApp(service, fake, AiApp.ClaudeDesktop);
        await ConnectAsTheExtensionDoes(editor, service);
        var setup = await OpenApp(service, fake, AiApp.ClaudeDesktop);

        // Act
        await setup.SetUpAgainCommand.ExecuteAsync(null);

        // Assert
        Assert.That(setup.HasSteps, Is.True);
    }

    [AvaloniaTest]
    public async Task OpenApp_AnotherAiApp_ShowsWhatToAddWithItsId()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);

        // Act
        var setup = await OpenApp(service, new FakeApp(program: string.Empty), AiApp.Other);

        // Assert
        var id = service.Settings.Apps.Single().Id;
        Assert.That(setup.Steps.Count(step => step.Copy?.Contains(id, StringComparison.Ordinal) == true), Is.EqualTo(2), "the file's text, and the command with its arguments");
    }

    [AvaloniaTest]
    public async Task OpenApp_Cursor_AddsDeckHostToItsFile()
    {
        // Arrange
        var cursor = AiApp.All.Single(static app => app.ConfigFile is not null);
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var file = Path.Combine(editor.Root, "mcp.json");

        // Act
        await OpenApp(service, new FakeApp(file), cursor);

        // Assert
        Assert.That(await File.ReadAllTextAsync(file), Does.Contain(service.Settings.Apps.Single().Id));
    }

    [AvaloniaTest]
    public async Task OpenApp_CursorFileHasComments_LeavesItAloneAndShowsWhatToAdd()
    {
        // Arrange
        const string Commented = "{ // mine\n \"mcpServers\": {} }";
        var cursor = AiApp.All.Single(static app => app.ConfigFile is not null);
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var file = Path.Combine(editor.Root, "mcp.json");
        await File.WriteAllTextAsync(file, Commented);

        // Act
        var setup = await OpenApp(service, new FakeApp(file), cursor);

        // Assert
        Assert.That(await File.ReadAllTextAsync(file), Is.EqualTo(Commented));
        Assert.That(setup.Steps[0].Copy, Does.Contain("mcpServers"));
    }

    [Test]
    public void AddToFile_OtherServersAndSettings_KeepsThemAndABackup()
    {
        // Arrange
        const string Before = """{"mcpServers":{"github":{"url":"https://example.com"},"deckhost":{"command":"old"}},"theme":"dark"}""";
        var path = Path.Combine(Directory.CreateTempSubdirectory("deckhost-mcp-").FullName, "mcp.json");
        File.WriteAllText(path, Before);

        // Act
        McpServersFile.Add(path, Program, "a1");

        // Assert
        var after = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.That((string?)after["mcpServers"]!["github"]!["url"], Is.EqualTo("https://example.com"));
        Assert.That((string?)after["mcpServers"]!["deckhost"]!["command"], Is.EqualTo(Program));
        Assert.That((string?)after["theme"], Is.EqualTo("dark"));
        Assert.That(File.ReadAllText(path + McpServersFile.BackupEnd), Is.EqualTo(Before));
    }

    /// <summary>Starts DeckHost's MCP server, as Claude does right after Install, and waits until DeckHost has noticed.</summary>
    private static async Task ConnectAsTheExtensionDoes(TestEditor editor, LocalApiService service)
    {
        var used = new TaskCompletionSource();
        service.Used += () => used.TrySetResult();
        using var stop = new CancellationTokenSource();
        await using var transport = new StreamServerTransport(new Pipe().Reader.AsStream(), Stream.Null, "test");
        var serving = McpHost.RunAsync(transport, Path.Combine(editor.Root, LocalApiSettings.FileName), service.Settings.Apps.Single().Id, stop.Token);
        await used.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await stop.CancelAsync();
        await serving.ContinueWith(static _ => { }, TaskScheduler.Default);
    }

    [AvaloniaTest]
    public async Task OpenApp_ClaudeCodeMissing_PointsToClaudeDesktop()
    {
        // Arrange
        var claudeCode = AiApp.All.Single(static app => app.Command == "claude");
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);

        // Act
        var panel = await OpenApp(service, new FakeApp(program: null), claudeCode);

        // Assert
        Assert.That(panel.Status, Does.Contain("a different program from").And.Contain(AiApp.ClaudeDesktop.Name));
    }

    [AvaloniaTest]
    public void WriteExtension_DeckHostMoved_KeepsTheExtensionAndNotesTheNewPlace()
    {
        // Arrange
        var path = Path.Combine(Directory.CreateTempSubdirectory("deckhost-extension-").FullName, ClaudeExtension.FileName);
        var moved = Program + "-moved";
        ClaudeExtension.Write(path, Program, "a1", DateTimeOffset.UtcNow);

        // Act
        var changed = ClaudeExtension.Write(path, moved, "a1", DateTimeOffset.UtcNow);

        // Assert
        Assert.That(changed, Is.False, "the user would have to install it again");
        Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, ClaudeExtension.ProgramFile)), Is.EqualTo(moved));
    }

    [Test]
    public void NoteProgram_NoExtension_WritesNothing()
    {
        // Arrange
        var folder = Directory.CreateTempSubdirectory("deckhost-extension-").FullName;

        // Act
        ClaudeExtension.NoteProgram(folder, Program);

        // Assert
        Assert.That(Directory.GetFiles(folder), Is.Empty);
    }

    [AvaloniaTest]
    public void WriteExtension_Always_StartsDeckHostWithTheAppsIdAndIsNotCompressed()
    {
        // Arrange
        var path = Path.Combine(Directory.CreateTempSubdirectory("deckhost-extension-").FullName, ClaudeExtension.FileName);

        // Act
        ClaudeExtension.Write(path, Program, "a1", DateTimeOffset.UtcNow);

        // Assert
        using var zip = ZipFile.OpenRead(path);
        using var server = new StreamReader(zip.GetEntry(ClaudeExtension.ServerEntry)!.Open());
        Assert.That(server.ReadToEnd(), Does.Contain(@"spawn(program, [""--mcp"", ""a1""]"));
        Assert.That(zip.GetEntry(ClaudeExtension.ManifestEntry), Is.Not.Null);
        Assert.That(zip.Entries, Has.All.Matches<ZipArchiveEntry>(static entry => entry.CompressedLength == entry.Length), "Claude can hang on compressed files");
    }

    [Test]
    public async Task Extension_ClaudeAsksNothing_ClosesDeckHostAndStartsItForTheNextQuestion()
    {
        // Arrange
        const string Greeting = """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"Claude","version":"1"}}}""";
        const string ListTools = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
        var folder = Directory.CreateTempSubdirectory("deckhost-extension-").FullName;
        var program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "DeckHost.App.exe" : "DeckHost.App");
        var programFile = Path.Combine(folder, ClaudeExtension.ProgramFile);
        await File.WriteAllTextAsync(programFile, program);
        var script = Path.Combine(folder, "index.js");
        await File.WriteAllTextAsync(script, ClaudeExtension.Server(programFile, "a1", quiet: TimeSpan.FromMilliseconds(1)));
        using var claude = Process.Start(new ProcessStartInfo("node", [script]) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await claude.StandardInput.WriteLineAsync(Greeting);
        var greeted = await claude.StandardOutput.ReadLineAsync(patience.Token);
        await claude.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

        // Act: with a program that isn't there it can only answer by starting DeckHost again, from where it is noted.
        await File.WriteAllTextAsync(programFile, program + "-gone");
        string? refused;
        do
        {
            await claude.StandardInput.WriteLineAsync(ListTools);
            refused = await claude.StandardOutput.ReadLineAsync(patience.Token);
        }
        while (JsonNode.Parse(refused!)!["error"] is null);
        await File.WriteAllTextAsync(programFile, program);
        await claude.StandardInput.WriteLineAsync(ListTools);
        var answered = await claude.StandardOutput.ReadLineAsync(patience.Token);
        claude.StandardInput.Close();
        await claude.WaitForExitAsync(patience.Token);

        // Assert
        Assert.That((string?)JsonNode.Parse(greeted!)!["result"]!["serverInfo"]!["name"], Is.EqualTo("DeckHost"));
        Assert.That((string?)JsonNode.Parse(refused!)!["error"]!["message"], Does.Contain("couldn't be started"));
        Assert.That(JsonNode.Parse(answered!)!["result"]!["tools"]!.AsArray(), Is.Not.Empty);
    }

    [Test]
    public void OpensLinks_SchemeNoAppHas_IsFalse()
    {
        // Act
        var opens = AiApps.OpensLinks("deckhost-no-such-scheme");

        // Assert
        Assert.That(opens, Is.False);
    }

    [Test]
    [Platform(Exclude = "Linux", Reason = "Claude Desktop has no extensions there, so DeckHost doesn't look")]
    public void OpensLinks_SchemeOfTheBrowser_IsTrue()
    {
        // Act
        var opens = AiApps.OpensLinks("https");

        // Assert
        Assert.That(opens, Is.True);
    }

    [Test]
    public void DesktopLinkTo_Question_FillsItInANewChat()
    {
        // Act
        var link = AiApps.DesktopLinkTo("claude", "Keys 1 & 2?");

        // Assert
        Assert.That(link, Is.EqualTo("claude://claude.ai/new?q=Keys%201%20%26%202%3F"));
    }

    [Test]
    public void Candidates_DesktopPathWithoutIt_AlsoLooksWhereItsInstallersPutIt()
    {
        // Act
        var found = AiApps.Candidates("codex", windows: false, "/usr/bin", "/home/me", string.Empty, string.Empty);

        // Assert
        Assert.That(found, Does.Contain(Path.Combine("/home/me", ".local", "bin", "codex")).And.Contain(Path.Combine("/opt/homebrew/bin", "codex")));
    }

    [Test]
    public void LinkTo_QuestionWithSpecialCharacters_IsEscaped()
    {
        // Act
        var link = AiApps.LinkTo("claude-cli", "What's on key 1 & 2?");

        // Assert
        Assert.That(link, Is.EqualTo("claude-cli://open?q=What%27s%20on%20key%201%20%26%202%3F"));
    }

    [TestCase("codex", "mcp add deckhost -- /opt/DeckHost --mcp a1")]
    [TestCase("claude", "mcp add --scope user deckhost -- /opt/DeckHost --mcp a1")]
    [TestCase("copilot", "mcp add deckhost -- /opt/DeckHost --mcp a1")]
    [TestCase("agy", "mcp add deckhost -- /opt/DeckHost --mcp a1")]
    public void AddArguments_EachApp_AreTheOnesItsManualGives(string command, string expected)
    {
        // Act
        var arguments = AiApp.All.Single(app => app.Command == command).AddArguments("/opt/DeckHost", "a1");

        // Assert
        Assert.That(string.Join(' ', arguments), Is.EqualTo(expected));
    }
}
