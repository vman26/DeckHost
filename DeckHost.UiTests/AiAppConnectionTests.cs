using System.Net;
using System.Net.Sockets;
using Avalonia.Headless.NUnit;
using DeckHost.App.Assistant;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Core.Api;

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

        public void Open(AiApp app, string program, string question) => Opened = true;
    }

    private static LocalApiService Service(TestEditor editor, LocalApiSettings? settings = null)
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var path = Path.Combine(editor.Root, LocalApiSettings.FileName);
        ((settings ?? new LocalApiSettings()) with { Port = ((IPEndPoint)free.LocalEndpoint).Port }).Save(path);
        return new LocalApiService(editor.Host, editor.Main, path, "1.0.0");
    }

    private static async Task<AssistantViewModel> OpenApp(TestEditor editor, LocalApiService service, IAiApps app)
    {
        var panel = new AssistantViewModel(editor.Host, editor.Main, Path.Combine(editor.Root, AssistantSettings.FileName), apps: new AiAppConnection(service, app)) { AppTitle = Codex.Title };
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
        Assert.That(panel.AppStatus, Does.Contain("isn't installed"));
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
