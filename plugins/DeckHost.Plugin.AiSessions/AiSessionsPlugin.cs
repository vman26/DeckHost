using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DeckHost.Contracts;
using DeckHost.Contracts.Interfaces;

namespace DeckHost.Plugin.AiSessions;

/// <summary>Entry point DeckHost loads from the package (public, parameterless constructor).</summary>
public sealed class AiSessionsPlugin : IApplicationPlugin, IDisposable
{
    private readonly AgentHub _hub;

    public AiSessionsPlugin()
        : this(new AgentHub(DataFolder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
    {
    }

    internal AiSessionsPlugin(AgentHub hub)
    {
        _hub = hub;
        Actions =
        [
            new SessionAction(hub),
            new NeedsYouAction(hub),
            new AnswerAction(hub, allow: true),
            new AnswerAction(hub, allow: false),
            new NewSessionAction(hub),
            new ConnectAction(hub),
        ];
    }

    public string Id => "deckhost.plugin.ai-sessions";

    public string Name => "AI Sessions";

    public string Version => "1.0.0";

    public string? Author => "DeckHost";

    public string? Description => "Shows what your AI coding agents are doing, and answers what Claude Code and Codex ask for.";

    public IReadOnlyCollection<IDeckAction> Actions { get; }

    public void Dispose() => _hub.Dispose();

    private static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "DeckHost", "ai-sessions");
}

/// <summary>What the actions share: the sessions, the hooks' server, and which keys are on a device.</summary>
internal sealed class AgentHub : IDisposable
{
    /// <summary>How long an agent that hides its own prompt meanwhile (Codex) waits for the deck.</summary>
    public const int DefaultWaitSeconds = 20;

    /// <summary>Names of the variables workflows can use.</summary>
    public const string WaitingVariable = "ai waiting";
    public const string WorkingVariable = "ai working";
    public const string FinishedVariable = "ai finished";

    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(5);

    private readonly HookServer _server;
    private readonly string _hookKey = HookServer.NewKey();
    private readonly string _pageKey = HookServer.NewKey();
    private readonly Timer _sweep;
    private IVariableStore? _variables;
    private (int Waiting, int Working, int Finished)? _published;

    public AgentHub(string dataFolder, string home, TimeProvider? clock = null, Func<Version?>? claudeVersion = null)
    {
        Clock = clock ?? TimeProvider.System;
        Board = new SessionBoard(Clock);
        Relay = new HookRelay(dataFolder);
        Installer = new HookInstaller(Relay, home, claudeVersion: claudeVersion);
        _server = new HookServer(HandleAsync);
        try
        {
            Relay.WriteScript();
            Relay.WriteConnection(_server.Port, _hookKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The keys still work and the connect page says what's wrong.
            Console.Error.WriteLine($"Could not prepare the hook script: {ex.Message}");
        }

        RefreshConnected();
        Board.Changed += OnBoardChanged;
        _sweep = new Timer(_ => Board.Sweep(), null, SweepInterval, SweepInterval);
    }

    public TimeProvider Clock { get; }

    public SessionBoard Board { get; }

    public HookRelay Relay { get; }

    public HookInstaller Installer { get; }

    public KeyRegistry Keys { get; } = new();

    /// <summary>Opens an address or an app's link; tests replace it.</summary>
    public Action<string> Open { get; init; } = OpenWithSystem;

    /// <summary>Whether any app has DeckHost's hooks: without one, the keys say to connect first.</summary>
    public bool AnyConnected { get; private set; }

    public Uri ConnectPage => new($"http://127.0.0.1:{_server.Port}/?key={_pageKey}");

    public int Port => _server.Port;

    /// <summary>Remembers where to publish the counts; every call from DeckHost brings the same store.</summary>
    public void Use(IVariableStore variables)
    {
        _variables = variables;
        Publish();
    }

    public void Dispose()
    {
        Relay.RemoveConnection();
        Board.Changed -= OnBoardChanged;
        Board.WithdrawAll();
        _sweep.Dispose();
        _server.Dispose();
    }

    private void OnBoardChanged()
    {
        Publish();
        Keys.RequestRender();
    }

    private void Publish()
    {
        if (_variables is not { } variables)
        {
            return;
        }

        var sessions = Board.Sessions;
        var counts = (sessions.Count(static session => session.State == SessionState.Waiting), sessions.Count(static session => session.State == SessionState.Working), sessions.Count(static session => session.State == SessionState.Finished));
        if (_published == counts)
        {
            return;
        }

        _published = counts;
        variables.Publish(VariableKeys.UserVariable(WaitingVariable), Text(counts.Item1));
        variables.Publish(VariableKeys.UserVariable(WorkingVariable), Text(counts.Item2));
        variables.Publish(VariableKeys.UserVariable(FinishedVariable), Text(counts.Item3));

        static string Text(int count) => count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void RefreshConnected() => AnyConnected = AgentApp.All.Any(Installer.IsConnected);

    private async Task<LocalReply> HandleAsync(LocalRequest request, CancellationToken cancellationToken)
    {
        if (request is { Method: "POST", Path: "/hook" })
        {
            return HookServer.KeysMatch(request.Headers.GetValueOrDefault("Authorization"), "Bearer " + _hookKey)
                ? LocalReply.Json(await ReportAsync(request, cancellationToken).ConfigureAwait(false))
                : LocalReply.Refused;
        }

        if (request is { Method: "GET", Path: "/" })
        {
            return HookServer.KeysMatch(request.Query.GetValueOrDefault("key"), _pageKey) ? new LocalReply(200, "text/html", PageHtml.Value) : LocalReply.Refused;
        }

        if (!HookServer.KeysMatch(request.Headers.GetValueOrDefault("X-Key"), _pageKey))
        {
            return LocalReply.Refused;
        }

        return (request.Method, request.Path) switch
        {
            ("GET", "/apps") => Apps(null),
            ("POST", "/connect") when AgentApp.Find(request.Query.GetValueOrDefault("app")) is { } app => Change(app, connect: true),
            ("POST", "/disconnect") when AgentApp.Find(request.Query.GetValueOrDefault("app")) is { } app => Change(app, connect: false),
            _ => LocalReply.NotFound,
        };
    }

    /// <summary>Takes in a hook's report; for a permission request, the reply waits for the deck.</summary>
    private async Task<string> ReportAsync(LocalRequest request, CancellationToken cancellationToken)
    {
        var appId = request.Headers.GetValueOrDefault("X-Agent", "");
        var eventName = request.Headers.GetValueOrDefault("X-Event", "");
        var neutral = HookReply.Neutral(appId, eventName);
        HookEvent? report = null;
        try
        {
            using var input = JsonDocument.Parse(request.Body);
            report = AgentApp.Find(appId) is { } app ? HookTranslator.Translate(app, eventName, input.RootElement) : null;
        }
        catch (JsonException)
        {
            // Not something an agent sent.
        }

        if (report is null || Board.Apply(report) is not { } asked)
        {
            return neutral;
        }

        try
        {
            // Claude Code shows its own prompt next to the hook, so the deck can wait along with it. Codex,
            // and Claude Code when nobody watches it, only go on when the hook is done.
            var asksItself = asked.App == AgentApp.Claude && request.Headers.GetValueOrDefault("X-Attended") != "0";
            var wait = asksItself ? TimeSpan.FromSeconds(HookRelay.PermissionTimeoutSeconds - 20) : Keys.AnswerWait;
            if (wait > TimeSpan.Zero && await asked.Answer.WaitAsync(wait, Clock, cancellationToken).ConfigureAwait(false) is { } allowed)
            {
                return allowed ? HookReply.Allow : HookReply.Deny;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
        }

        Board.Withdraw(asked);
        return neutral;
    }

    private LocalReply Change(AgentApp app, bool connect)
    {
        string? error = null;
        try
        {
            if (connect)
            {
                if (!HasCurl())
                {
                    throw new ConnectException("The hooks need curl, and it isn't installed. Install curl and try again.");
                }

                Relay.WriteScript();
                Installer.Connect(app);
            }
            else
            {
                Installer.Disconnect(app);
            }
        }
        catch (Exception ex) when (ex is ConnectException or IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
        }

        RefreshConnected();
        Keys.RequestRender();
        return Apps(error);
    }

    private LocalReply Apps(string? error) => LocalReply.Json(JsonSerializer.Serialize(new
    {
        error,
        apps = AgentApp.All.Select(app => new
        {
            id = app.Id,
            name = app.Name,
            connected = Installer.IsConnected(app),
            file = Installer.FileOf(app),
            preview = Installer.Preview(app),
            note = app.Id switch
            {
                "claude" => "Status, and Allow and Deny keys. Works in the terminal, the IDE extensions and the desktop app.",
                "codex" => "Status, and Allow and Deny keys. Codex asks you to review the new hooks the next time it starts; choose to trust them.",
                "copilot" => "Status only: Copilot CLI runs its permission hook for every tool, also when it wouldn't ask you.",
                "cursor" => "Status only: working and finished.",
                _ => "Status only: working and finished.",
            },
            next = app == AgentApp.Codex
                ? "Next: start Codex again and choose to trust the new hooks. Then ask it something, and look at an AI Session key on your deck."
                : $"Next: start a new {app.Name} session and ask it something. Then look at an AI Session key on your deck.",
        }),
    }));

    private static readonly Lazy<string> PageHtml = new(static () =>
    {
        using var reader = new StreamReader(typeof(AgentHub).Assembly.GetManifestResourceStream("connect.html")!, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    private static bool HasCurl() => OperatingSystem.IsWindows()
        ? File.Exists(Path.Combine(Environment.SystemDirectory, "curl.exe"))
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Append("/usr/bin").Any(static folder => File.Exists(Path.Combine(folder, "curl")));

    private static void OpenWithSystem(string address)
    {
        if (OperatingSystem.IsWindows())
        {
            using var started = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            return;
        }

        using var process = Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { address }, RedirectStandardError = true });
        if (process is not null && process.WaitForExit(TimeSpan.FromSeconds(5)) && process.ExitCode != 0)
        {
            throw new InvalidOperationException("No app opens this.");
        }
    }
}
