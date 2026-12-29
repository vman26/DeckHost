namespace DeckHost.Plugin.AiSessions;

/// <summary>What a session is doing. In the order the keys show them: what needs you first.</summary>
internal enum SessionState
{
    Waiting,
    Failed,
    Finished,
    Working,
    Idle,
}

internal enum HookKind
{
    /// <summary>The session opened; nothing was asked yet.</summary>
    Started,

    /// <summary>The user sent a prompt.</summary>
    Prompted,

    /// <summary>A tool finished, so whatever the session waited for was answered.</summary>
    Progressed,

    /// <summary>It asks for a permission that the deck can answer.</summary>
    AskedPermission,

    /// <summary>It waits for something that only the app itself can take (a question, a plan, a sign-in).</summary>
    NeedsUser,
    Finished,
    Failed,
    Interrupted,
    Ended,
}

/// <summary>One report from an agent, in the plugin's own words (<see cref="HookTranslator"/>).</summary>
internal sealed record HookEvent(HookKind Kind, AgentApp App, string SessionId, string Folder = "")
{
    /// <summary>For a permission request and a finished tool: the tool's name.</summary>
    public string Tool { get; init; } = "";

    /// <summary>What the tool would do: the command, the file, the address.</summary>
    public string Text { get; init; } = "";

    /// <summary>The tool's whole input: tells which request a finished tool belongs to.</summary>
    public string ToolInput { get; init; } = "";
}

internal sealed record AgentSession(AgentApp App, string Id, string Folder, SessionState State, DateTimeOffset Since, DateTimeOffset LastSeen)
{
    /// <summary>The project folder's name, what a key shows.</summary>
    public string Project => ProjectName(Folder);

    public static string ProjectName(string folder)
    {
        var trimmed = folder.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }
}

/// <summary>A permission request the deck can still answer.</summary>
internal sealed record PermissionRequest(long Number, AgentApp App, string SessionId, string Folder, string Tool, string Text, string ToolInput)
{
    private readonly TaskCompletionSource<bool?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>True: allowed on the deck. False: denied on the deck. Null: answered elsewhere, or no longer asked.</summary>
    public Task<bool?> Answer => _answer.Task;

    public void Complete(bool? allowed) => _answer.TrySetResult(allowed);
}

/// <summary>
/// The sessions the agents reported and the permission requests that are open, in memory only.
/// Thread-safe; <see cref="Changed"/> is raised outside the lock.
/// </summary>
internal sealed class SessionBoard(TimeProvider? clock = null)
{
    /// <summary>A session that says nothing for this long is gone: its program was closed without telling.</summary>
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(12);

    /// <summary>The same for a session that has nothing left to do.</summary>
    public static readonly TimeSpan ForgetDoneAfter = TimeSpan.FromHours(2);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _sync = new();
    private readonly Dictionary<(string App, string Id), AgentSession> _sessions = [];
    private readonly List<PermissionRequest> _requests = [];
    private long _lastNumber;
    private long _selected;

    public event Action? Changed;

    /// <summary>Every session: the ones that need the user first, then the most recently changed.</summary>
    public IReadOnlyList<AgentSession> Sessions
    {
        get
        {
            lock (_sync)
            {
                return [.. _sessions.Values.OrderBy(static session => session.State).ThenByDescending(static session => session.Since).ThenBy(static session => session.Id, StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>The request the Allow and Deny keys are about: the one the user picked, else the oldest.</summary>
    public PermissionRequest? CurrentRequest
    {
        get
        {
            lock (_sync)
            {
                return _requests.Find(request => request.Number == _selected) ?? _requests.FirstOrDefault();
            }
        }
    }

    public int RequestCount
    {
        get
        {
            lock (_sync)
            {
                return _requests.Count;
            }
        }
    }

    /// <summary>Takes in a report. Returns the request when it is one the deck can answer.</summary>
    public PermissionRequest? Apply(HookEvent report)
    {
        PermissionRequest? asked = null;
        List<PermissionRequest> closed = [];
        lock (_sync)
        {
            var key = (report.App.Id, report.SessionId);
            var known = _sessions.GetValueOrDefault(key);
            switch (report.Kind)
            {
                case HookKind.Ended:
                    closed = TakeRequests(request => IsOf(request, report));
                    _sessions.Remove(key);
                    break;
                case HookKind.Started:
                    // Also sent when a running session is compacted or resumed: that doesn't change what it does.
                    Set(report, known?.State ?? SessionState.Idle);
                    break;
                case HookKind.Progressed:
                    closed = TakeRequests(request => IsOf(request, report) && request.Tool == report.Tool && request.ToolInput == report.ToolInput);

                    // Reports of tools run in the background and can arrive after the end of the turn: those change nothing.
                    var state = known?.State ?? SessionState.Working;
                    Set(report, state == SessionState.Waiting && !_requests.Exists(request => IsOf(request, report)) ? SessionState.Working : state);
                    break;
                case HookKind.AskedPermission:
                    asked = new PermissionRequest(++_lastNumber, report.App, report.SessionId, FolderOf(report, known), report.Tool, report.Text, report.ToolInput);
                    _requests.Add(asked);
                    Set(report, SessionState.Waiting);
                    break;
                case HookKind.NeedsUser:
                    Set(report, SessionState.Waiting);
                    break;
                default:
                    closed = TakeRequests(request => IsOf(request, report));
                    Set(report, report.Kind switch
                    {
                        HookKind.Prompted => SessionState.Working,
                        HookKind.Finished => SessionState.Finished,
                        HookKind.Failed => SessionState.Failed,
                        _ => SessionState.Idle,
                    });
                    break;
            }
        }

        closed.ForEach(static request => request.Complete(null));
        Changed?.Invoke();
        return asked;
    }

    /// <summary>Answers a request from the deck. False when it is no longer open.</summary>
    public bool Decide(long number, bool allow)
    {
        PermissionRequest? request;
        lock (_sync)
        {
            request = TakeRequests(candidate => candidate.Number == number).FirstOrDefault();
            if (request is null)
            {
                return false;
            }

            var key = (request.App.Id, request.SessionId);
            if (_sessions.TryGetValue(key, out var session) && !_requests.Exists(other => other.App == request.App && other.SessionId == request.SessionId))
            {
                _sessions[key] = session with { State = SessionState.Working, Since = _clock.GetUtcNow() };
            }
        }

        request.Complete(allow);
        Changed?.Invoke();
        return true;
    }

    /// <summary>The deck can no longer answer the request; the session keeps waiting in its own app.</summary>
    public void Withdraw(PermissionRequest request)
    {
        lock (_sync)
        {
            if (!_requests.Remove(request))
            {
                return;
            }
        }

        request.Complete(null);
        Changed?.Invoke();
    }

    /// <summary>Makes a session's request (if it has one) the one the Allow and Deny keys are about.</summary>
    public void Select(AgentSession session)
    {
        lock (_sync)
        {
            if (_requests.Find(request => request.App == session.App && request.SessionId == session.Id) is { } request)
            {
                _selected = request.Number;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>The user has seen that a session finished (or failed): it no longer stands out.</summary>
    public void MarkSeen(AgentSession session)
    {
        lock (_sync)
        {
            var key = (session.App.Id, session.Id);
            if (!_sessions.TryGetValue(key, out var current) || current.State is not (SessionState.Finished or SessionState.Failed))
            {
                return;
            }

            _sessions[key] = current with { State = SessionState.Idle };
        }

        Changed?.Invoke();
    }

    /// <summary>Takes a session off the deck; it returns when it reports something again.</summary>
    public void Forget(AgentSession session) =>
        Apply(new HookEvent(HookKind.Ended, session.App, session.Id));

    /// <summary>Drops sessions that stopped reporting.</summary>
    public void Sweep()
    {
        List<PermissionRequest> closed = [];
        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            var gone = _sessions.Values.Where(session => now - session.LastSeen > (session.State is SessionState.Waiting or SessionState.Working ? ForgetAfter : ForgetDoneAfter)).ToList();
            if (gone.Count == 0)
            {
                return;
            }

            foreach (var session in gone)
            {
                _sessions.Remove((session.App.Id, session.Id));
                closed.AddRange(TakeRequests(request => request.App == session.App && request.SessionId == session.Id));
            }
        }

        closed.ForEach(static request => request.Complete(null));
        Changed?.Invoke();
    }

    /// <summary>Lets every waiting agent go on with its own prompt (the plugin stops).</summary>
    public void WithdrawAll()
    {
        List<PermissionRequest> closed;
        lock (_sync)
        {
            closed = TakeRequests(static _ => true);
        }

        closed.ForEach(static request => request.Complete(null));
    }

    private void Set(HookEvent report, SessionState state)
    {
        var key = (report.App.Id, report.SessionId);
        var now = _clock.GetUtcNow();
        var known = _sessions.GetValueOrDefault(key);
        _sessions[key] = new AgentSession(report.App, report.SessionId, FolderOf(report, known), state, known?.State == state ? known.Since : now, now);
    }

    /// <summary>The folder the session started in: agents move around in it, and the key should keep its name.</summary>
    private static string FolderOf(HookEvent report, AgentSession? known) =>
        known is { Folder.Length: > 0 } ? known.Folder : report.Folder;

    private static bool IsOf(PermissionRequest request, HookEvent report) =>
        request.App == report.App && request.SessionId == report.SessionId;

    private List<PermissionRequest> TakeRequests(Predicate<PermissionRequest> match)
    {
        var taken = _requests.FindAll(match);
        _requests.RemoveAll(match);
        return taken;
    }
}
