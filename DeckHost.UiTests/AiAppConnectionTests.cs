using System.IO.Compression;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using Avalonia.Headless.NUnit;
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

        public List<string> Files { get; } = [];

        public void Open(AiApp app, string program, string question) => Opened = true;

        public void OpenFile(string path) => Files.Add(path);
    }

    private static LocalApiService Service(TestEditor editor, LocalApiSettings? settings = null)
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var path = Path.Combine(editor.Root, LocalApiSettings.FileName);
        ((settings ?? new LocalApiSettings()) with { Port = ((IPEndPoint)free.LocalEndpoint).Port }).Save(path);
        return new LocalApiService(editor.Host, editor.Main, path, "1.0.0");
    }

    private static async Task<AssistantViewModel> OpenApp(TestEditor editor, LocalApiService service, IAiApps app, AiApp? picked = null)
    {
        var panel = new AssistantViewModel(editor.Host, editor.Main, Path.Combine(editor.Root, AssistantSettings.FileName), apps: new AiAppConnection(service, app)) { AppTitle = (picked ?? Codex).Title };
        await panel.OpenAppCommand.ExecuteAsync(null);
        return panel;
    }

    [AvaloniaTest]
    public async Task OpenApp_FirstTime_GivesAccessConnectsAndOpens()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();

        // Act
        await OpenApp(editor, service, fake);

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
        await OpenApp(editor, service, new FakeApp());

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
        var panel = await OpenApp(editor, service, new FakeApp(program: null));

        // Assert
        Assert.That(panel.AppStatus, Does.Contain("isn't installed").And.Contain("a different program from the ChatGPT desktop app"));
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
        var panel = await OpenApp(editor, service, fake);

        // Assert
        Assert.That(panel.AppStatus, Does.Contain(Reason));
        Assert.That(fake.Opened, Is.False);
    }

    [AvaloniaTest]
    public async Task OpenApp_ClaudeDesktopFirstTime_OpensTheExtensionToInstall()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();

        // Act
        var panel = await OpenApp(editor, service, fake, AiApp.ClaudeDesktop);

        // Assert
        Assert.That(fake.Files, Is.EqualTo(new[] { Path.Combine(editor.Root, ClaudeExtension.FileName) }));
        Assert.That((fake.Opened, fake.Commands.Count), Is.EqualTo((false, 0)));
        Assert.That(panel.AppStatus, Does.Contain("Click Install"));
    }

    [AvaloniaTest]
    public async Task OpenApp_ClaudeDesktopHasStartedDeckHost_OpensAChatInsteadOfInstallingAgain()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var fake = new FakeApp();
        await OpenApp(editor, service, fake, AiApp.ClaudeDesktop);
        await ConnectAsTheExtensionDoes(editor, service);

        // Act
        await OpenApp(editor, service, fake, AiApp.ClaudeDesktop);

        // Assert
        Assert.That((fake.Files.Count, fake.Opened), Is.EqualTo((1, true)));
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
        var panel = await OpenApp(editor, service, new FakeApp(program: null), claudeCode);

        // Assert
        Assert.That(panel.AppStatus, Does.Contain("a different program from").And.Contain(AiApp.ClaudeDesktop.Name));
    }

    [AvaloniaTest]
    public void WriteExtension_SameDeckHostAgain_LeavesTheFileAlone()
    {
        // Arrange
        var path = Path.Combine(Directory.CreateTempSubdirectory("deckhost-extension-").FullName, ClaudeExtension.FileName);
        ClaudeExtension.Write(path, Program, "a1", DateTimeOffset.UtcNow);

        // Act
        var again = ClaudeExtension.Write(path, Program, "a1", DateTimeOffset.UtcNow);
        var moved = ClaudeExtension.Write(path, Program + "-moved", "a1", DateTimeOffset.UtcNow);

        // Assert
        Assert.That((again, moved), Is.EqualTo((false, true)));
    }

    [AvaloniaTest]
    public void WriteExtension_WindowsPath_StartsThatProgramWithTheAppsId()
    {
        // Arrange
        var path = Path.Combine(Directory.CreateTempSubdirectory("deckhost-extension-").FullName, ClaudeExtension.FileName);

        // Act
        ClaudeExtension.Write(path, @"C:\Users\Zoë\DeckHost.App.exe", "a1", DateTimeOffset.UtcNow);

        // Assert
        using var zip = ZipFile.OpenRead(path);
        using var server = new StreamReader(zip.GetEntry(ClaudeExtension.ServerEntry)!.Open());
        Assert.That(server.ReadToEnd(), Does.Contain(@"spawn(""C:\\Users\\Zo\u00EB\\DeckHost.App.exe"", [""--mcp"", ""a1""]"));
        Assert.That(zip.GetEntry(ClaudeExtension.ManifestEntry), Is.Not.Null);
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

    [TestCase("codex", "codex mcp add deckhost -- \"/opt/Deck Host\" --mcp a1")]
    [TestCase("claude", "claude mcp add --scope user deckhost -- \"/opt/Deck Host\" --mcp a1")]
    [TestCase("copilot", "copilot mcp add deckhost -- \"/opt/Deck Host\" --mcp a1")]
    [TestCase("agy", "agy mcp add deckhost -- \"/opt/Deck Host\" --mcp a1")]
    public void AddCommand_EachApp_IsTheOneItsManualGives(string command, string expected)
    {
        // Act
        var line = AiApp.All.Single(app => app.Command == command).AddCommand("/opt/Deck Host", "a1");

        // Assert
        Assert.That(line, Is.EqualTo(expected));
    }
}
