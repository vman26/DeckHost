using System.Net;
using System.Net.Sockets;
using Avalonia.Headless.NUnit;
using DeckHost.App.Assistant;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Core.Api;

namespace DeckHost.UiTests;

/// <summary>"Open in Claude", with a stand-in for the user's Claude Code.</summary>
public sealed class ClaudeCodeConnectionTests
{
    private const string Program = "/home/me/.local/bin/claude";

    private sealed class FakeClaude(string? program = Program) : IClaudeCode
    {
        public List<string> Commands { get; } = [];

        public bool Opened { get; private set; }

        public string? AddProblem { get; init; }

        public string? Find() => program;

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

        public void Open(string program, string question) => Opened = true;
    }

    private static LocalApiService Service(TestEditor editor, LocalApiSettings? settings = null)
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var path = Path.Combine(editor.Root, LocalApiSettings.FileName);
        ((settings ?? new LocalApiSettings()) with { Port = ((IPEndPoint)free.LocalEndpoint).Port }).Save(path);
        return new LocalApiService(editor.Host, editor.Main, path, "1.0.0");
    }

    private static async Task<AssistantViewModel> OpenInClaude(TestEditor editor, LocalApiService service, IClaudeCode claude)
    {
        var panel = new AssistantViewModel(editor.Host, editor.Main, Path.Combine(editor.Root, AssistantSettings.FileName), claudeCode: new ClaudeCodeConnection(service, claude));
        await panel.OpenInClaudeCommand.ExecuteAsync(null);
        return panel;
    }

    [AvaloniaTest]
    public async Task OpenInClaude_FirstTime_GivesAccessConnectsAndOpens()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var claude = new FakeClaude();

        // Act
        await OpenInClaude(editor, service, claude);

        // Assert
        var app = service.Settings.Apps.Single();
        Assert.That((app.Name, app.Access), Is.EqualTo((ClaudeCodeConnection.AppName, ApiAccess.Change)));
        Assert.That(service.IsRunning, Is.True);
        Assert.That(claude.Commands[^1], Does.StartWith("mcp add --scope user deckhost -- ").And.EndWith($" --mcp {app.Id}"));
        Assert.That(claude.Opened, Is.True);
    }

    [AvaloniaTest]
    public async Task OpenInClaude_UserLimitedItBefore_KeepsThatAndAddsNoSecondApp()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var limited = ApiApp.Create(ClaudeCodeConnection.AppName, ApiAccess.Use);
        await using var service = Service(editor, new LocalApiSettings { Apps = [limited] });

        // Act
        await OpenInClaude(editor, service, new FakeClaude());

        // Assert
        Assert.That(service.Settings.Apps, Is.EqualTo(new[] { limited }));
    }

    [AvaloniaTest]
    public async Task OpenInClaude_NotInstalled_SaysSoAndGivesNoAccess()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);

        // Act
        var panel = await OpenInClaude(editor, service, new FakeClaude(program: null));

        // Assert
        Assert.That(panel.ClaudeCodeStatus, Does.Contain("isn't installed"));
        Assert.That(service.Settings.Enabled, Is.False);
        Assert.That(service.Settings.Apps, Is.Empty);
    }

    [AvaloniaTest]
    public async Task OpenInClaude_ConnectingFails_ShowsClaudesReasonAndOpensNothing()
    {
        // Arrange
        const string Reason = "MCP servers are managed by your organization";
        await using var editor = await TestEditor.OpenAsync();
        await using var service = Service(editor);
        var claude = new FakeClaude { AddProblem = Reason };

        // Act
        var panel = await OpenInClaude(editor, service, claude);

        // Assert
        Assert.That(panel.ClaudeCodeStatus, Does.Contain(Reason));
        Assert.That(claude.Opened, Is.False);
    }

    [Test]
    public void Candidates_DesktopPathWithoutClaude_AlsoLooksWhereItsInstallersPutIt()
    {
        // Act
        var found = ClaudeCode.Candidates(windows: false, "/usr/bin", "/home/me", string.Empty, string.Empty);

        // Assert
        Assert.That(found, Does.Contain(Path.Combine("/home/me", ".local", "bin", "claude")).And.Contain(Path.Combine("/opt/homebrew/bin", "claude")));
    }

    [Test]
    public void Link_QuestionWithSpecialCharacters_IsEscaped()
    {
        // Act
        var link = ClaudeCode.Link("What's on key 1 & 2?");

        // Assert
        Assert.That(link, Is.EqualTo("claude-cli://open?q=What%27s%20on%20key%201%20%26%202%3F"));
    }
}
