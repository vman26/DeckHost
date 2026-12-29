using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using DeckHost.App.Mcp;

namespace DeckHost.UiTests;

/// <summary>What AI apps start when DeckHost is built from source, with the real DeckHost behind it.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class McpBridgeTests : IDisposable
{
    private const string Greeting = """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"AI app","version":"1"}}}""";
    private const string Initialized = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";
    private const string ListTools = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
    private const string Ping = """{"jsonrpc":"2.0","id":2,"method":"ping"}""";
    private static readonly TimeSpan AtOnce = TimeSpan.FromMilliseconds(1);
    private static readonly string DeckHost = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "DeckHost.App.exe" : "DeckHost.App");

    private readonly CancellationTokenSource _patience = new(TimeSpan.FromSeconds(60));
    private readonly string _folder = Directory.CreateTempSubdirectory("deckhost-bridge-").FullName;

    public void Dispose() => _patience.Dispose();

    /// <summary>An AI app connected to a bridge in this process.</summary>
    private sealed class App : IAsyncDisposable
    {
        private readonly AnonymousPipeServerStream _questions = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _answers = new(PipeDirection.In);
        private readonly StreamWriter _ask;
        private readonly StreamReader _hear;
        private readonly Task _serving;

        public App(string note, string[]? arguments = null)
        {
            _ask = new StreamWriter(_questions) { AutoFlush = true };
            _hear = new StreamReader(_answers);
            var input = new StreamReader(new AnonymousPipeClientStream(PipeDirection.In, _questions.ClientSafePipeHandle));
            var output = new StreamWriter(new AnonymousPipeClientStream(PipeDirection.Out, _answers.ClientSafePipeHandle));
            Bridge = new McpBridge(note, arguments ?? [McpHost.Argument, "a1"], AtOnce, input, output);
            _serving = Task.Run(Bridge.Serve);
        }

        public McpBridge Bridge { get; }

        public Task SayAsync(string line) => _ask.WriteLineAsync(line);

        public async Task<JsonNode> AskAsync(string line, CancellationToken cancellation)
        {
            await SayAsync(line);
            return await HearAsync(cancellation);
        }

        public async Task<JsonNode> HearAsync(CancellationToken cancellation) => JsonNode.Parse((await _hear.ReadLineAsync(cancellation))!)!;

        public async ValueTask DisposeAsync()
        {
            await _ask.DisposeAsync();
            await _serving;
        }
    }

    private string Note(string program)
    {
        var note = Path.Combine(_folder, McpBridge.NoteName);
        File.WriteAllText(note, program);
        return note;
    }

    private async Task<App> GreetedAsync(string note)
    {
        var app = new App(note);
        await app.AskAsync(Greeting, _patience.Token);
        await app.SayAsync(Initialized);
        return app;
    }

    /// <summary>Asks until DeckHost had to be started for it, which fails while the note leads nowhere.</summary>
    private async Task<JsonNode> AskWhenClosedAsync(App app)
    {
        Note(DeckHost + "-gone");
        JsonNode answer;
        do
        {
            answer = await app.AskAsync(ListTools, _patience.Token);
        }
        while (answer["error"] is null);
        return answer;
    }

    [Test]
    public async Task Serve_NothingAskedForAWhile_ClosesDeckHost()
    {
        // Arrange
        await using var app = await GreetedAsync(Note(DeckHost));

        // Act
        var answer = await AskWhenClosedAsync(app);

        // Assert
        Assert.That((string?)answer["error"]!["message"], Does.StartWith("DeckHost couldn't be started."));
    }

    [Test]
    public async Task Serve_NothingAskedForAWhile_EndsTheProcess()
    {
        // Arrange
        await using var app = await GreetedAsync(Note(DeckHost));

        // Act
        await app.Bridge.LastStarted!.WaitForExitAsync(_patience.Token);

        // Assert
        Assert.That(app.Bridge.LastStarted.ExitCode, Is.Zero, "it had to be killed");
    }

    [Test]
    public async Task Serve_QuestionCancelled_StillEndsTheProcess()
    {
        // Arrange: it takes the question and never answers.
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("There is no program here that reads and stays silent.");
        }

        await using var app = new App(Note("/bin/sh"), ["-c", "cat > /dev/null"]);
        await app.SayAsync(ListTools);

        // Act
        await app.SayAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}""");
        await app.SayAsync(Ping);
        await app.HearAsync(_patience.Token);
        await app.Bridge.LastStarted!.WaitForExitAsync(_patience.Token);

        // Assert
        Assert.That(app.Bridge.LastStarted.HasExited, Is.True);
    }

    [Test]
    public async Task Serve_AskedAfterDeckHostClosed_StartsItAgain()
    {
        // Arrange
        await using var app = await GreetedAsync(Note(DeckHost));
        await AskWhenClosedAsync(app);
        Note(DeckHost);

        // Act
        var answer = await app.AskAsync(ListTools, _patience.Token);

        // Assert
        Assert.That(answer["result"]!["tools"]!.AsArray(), Is.Not.Empty);
    }

    [Test]
    public async Task Serve_Ping_AnswersWithoutDeckHost()
    {
        // Arrange
        await using var app = new App(Note(DeckHost + "-gone"));

        // Act
        var answer = await app.AskAsync(Ping, _patience.Token);

        // Assert
        Assert.That(answer["result"], Is.Not.Null);
    }

    [Test]
    public async Task Write_TheCopy_RunsWithoutTheLibrariesAndAnswers()
    {
        // Arrange
        var copy = McpBridge.Write(Path.Combine(_folder, McpBridge.FolderName), DeckHost);
        using var process = Process.Start(new ProcessStartInfo(copy, [McpHost.Argument, "a1"]) { RedirectStandardInput = true, RedirectStandardOutput = true })!;

        // Act
        await process.StandardInput.WriteLineAsync(Greeting);
        var answer = JsonNode.Parse((await process.StandardOutput.ReadLineAsync(_patience.Token))!)!;
        process.StandardInput.Close();
        await process.WaitForExitAsync(_patience.Token);

        // Assert
        Assert.That((string?)answer["result"]!["serverInfo"]!["name"], Is.EqualTo("DeckHost"));
        Assert.That(process.ExitCode, Is.Zero);
    }

    [Test]
    public void NoteProgram_NoAppHasTheCopy_WritesNothing()
    {
        // Act
        McpBridge.NoteProgram(_folder, DeckHost);

        // Assert
        Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
    }

    [Test]
    public void NoteProgram_AnotherDeckHost_IsTheOneTheCopyStarts()
    {
        // Arrange
        const string Other = "/another/build/DeckHost.App";
        McpBridge.Write(Path.Combine(_folder, McpBridge.FolderName), DeckHost);

        // Act
        McpBridge.NoteProgram(_folder, Other);

        // Assert
        Assert.That(File.ReadAllText(Path.Combine(_folder, McpBridge.FolderName, McpBridge.NoteName)), Is.EqualTo(Other));
    }
}
