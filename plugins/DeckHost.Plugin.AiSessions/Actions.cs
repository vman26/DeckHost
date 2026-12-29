using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.Plugin.AiSessions;

/// <summary>What the plugin's actions have in common: being counted as in view, colors, and their simple drawings.</summary>
internal abstract class HubAction(AgentHub hub, string id, string name, string description, string icon) : IDeckAction
{
    protected const uint Amber = 0xFFFBBF24;
    protected const uint Green = 0xFF4ADE80;
    protected const uint Blue = 0xFF60A5FA;
    protected const uint Red = 0xFFF87171;
    protected const uint Gray = 0xFF94A3B8;
    protected const uint White = 0xFFFFFFFF;

    /// <summary>Wider than this is a touch zone.</summary>
    private const double WideAspect = 1.3;

    protected AgentHub Hub { get; } = hub;

    public string Id { get; } = id;

    public string Name { get; } = name;

    public string? Description { get; } = description;

    public string? ListIcon { get; } = icon;

    public InputCapabilities RequiredInputs => InputCapabilities.Press;

    public OutputCapabilities RequiredOutputs => OutputCapabilities.None;

    public virtual IReadOnlyList<ActionSettingDefinition> Settings => [];

    public virtual bool HasSettingsPage => false;

    public virtual Uri? GetSettingsPageUri(ActionContext context) => null;

    /// <summary>These answer to what their key shows, which a step in a sequence doesn't have.</summary>
    public virtual bool CanBeMultiActionStep => false;

    public void OnAppear(ActionContext context)
    {
        Hub.Use(context.Variables);
        Hub.Keys.Appear(Id, context);
        // The keys that were there may move up a place.
        context.Host.RequestRender(context.DeviceId);
    }

    public void OnDisappear(ActionContext context)
    {
        Hub.Keys.Disappear(Id, context);
        Gone(KeyPlace.Of(context));
    }

    public void Execute(ActionContext context)
    {
        if (context.EventType == InputCapabilities.LongPress)
        {
            Held(context);
        }
        else if (context.EventType == InputCapabilities.Press)
        {
            Pressed(context);
        }
    }

    public void Render(IRenderContext context)
    {
        Hub.Keys.Update(KeyPlace.Of(context), context.Settings);
        Draw(context);
    }

    protected abstract void Pressed(ActionContext context);

    protected virtual void Held(ActionContext context)
    {
    }

    /// <summary>The key went out of view.</summary>
    protected virtual void Gone(KeyPlace place)
    {
    }

    protected abstract void Draw(IRenderContext context);

    protected static bool IsWide(IRenderContext context) => context.Width > context.Height * WideAspect;

    /// <summary>Opens an address in the background and shows on the key when that fails.</summary>
    protected void Open(ActionContext context, string address, string whatFailed) => _ = Task.Run(() =>
    {
        var error = "";
        try
        {
            Hub.Open(address);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            error = whatFailed;
        }

        context.Variables.Publish(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), error);
        context.Host.RequestRender(context.DeviceId);
    });

    protected void OpenConnectPage(ActionContext context) => Open(context, Hub.ConnectPage.ToString(), "No browser");

    /// <summary>Three lines: small, large, small, with the state's color as a bar along the bottom.</summary>
    protected static void DrawCard(IRenderContext context, string top, uint topColor, string main, string bottom, uint color, bool standsOut)
    {
        double width = context.Width, height = context.Height;
        if (context.IsCompact)
        {
            context.DrawCenteredText(string.Join(" · ", new[] { main, bottom }.Where(static part => part.Length > 0)), width / 2, height / 2, (float)Math.Max(10, height * 0.46), color);
            return;
        }

        if (standsOut)
        {
            context.FillRoundedRect(0, 0, width, height, height * 0.1, (color & 0x00FFFFFF) | 0x47000000);
        }

        context.DrawCenteredText(top, width / 2, height * 0.2, (float)Math.Max(10, height * 0.14), topColor);
        context.DrawCenteredText(Shorten(main, IsWide(context) ? 26 : 16), width / 2, height * 0.48, (float)Math.Max(12, height * 0.2), context.TextColorOr(White));
        context.DrawCenteredText(bottom, width / 2, height * 0.75, (float)Math.Max(10, height * 0.15), color);
        context.FillRoundedRect(width * 0.12, height * 0.9, width * 0.76, Math.Max(3, height * 0.05), height * 0.025, color);
    }

    protected static string Shorten(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    protected static void DrawIconAndText(IRenderContext context, string icon, uint color, string text)
    {
        var failed = context.Variables.TryGetValue<string>(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), out var error) && !string.IsNullOrEmpty(error);
        context.DrawTile(icon, 0, 0, failed ? error : text, failed ? Red : color);
    }

    protected static string Describe(SessionState state) => state switch
    {
        SessionState.Waiting => "Needs you",
        SessionState.Failed => "Stopped: error",
        SessionState.Finished => "Finished",
        SessionState.Working => "Working",
        _ => "Ready",
    };

    protected static uint ColorOf(SessionState state) => state switch
    {
        SessionState.Waiting => Amber,
        SessionState.Failed => Red,
        SessionState.Finished => Green,
        SessionState.Working => Blue,
        _ => Gray,
    };
}

/// <summary>One session: its app, project folder and state.</summary>
internal sealed class SessionAction(AgentHub hub) : HubAction(hub, ActionId, "AI Session",
    "Shows an AI coding session: working, needs you or finished. Several of these keys share out your sessions, the ones that need you first.", Icons.Chip)
{
    public const string ActionId = "ai.session";
    public const string AppKey = "app";
    public const string FolderKey = "folder";
    public const string AnyApp = "any";

    public override IReadOnlyList<ActionSettingDefinition> Settings { get; } =
    [
        new(AppKey, "App", ActionSettingKind.Choice, AnyApp, Options: [new(AnyApp, "Any app"), .. AgentApp.All.Select(static app => new ActionSettingOption(app.Id, app.Name))]),
        new(FolderKey, "Project folder", Placeholder: "Automatic", Description: "The folder's name or full path, to keep this key on one project. Empty: the sessions that need you come first."),
    ];

    protected override void Pressed(ActionContext context)
    {
        if (!Hub.AnyConnected)
        {
            OpenConnectPage(context);
            return;
        }

        if (Find(KeyPlace.Of(context), context.Settings) is not { } session)
        {
            return;
        }

        Hub.Board.Select(session);
        Hub.Board.MarkSeen(session);
        if (session.App == AgentApp.Codex)
        {
            Open(context, $"codex://threads/{Uri.EscapeDataString(session.Id)}", "Can't open");
        }
    }

    protected override void Held(ActionContext context)
    {
        if (Find(KeyPlace.Of(context), context.Settings) is { } session)
        {
            Hub.Board.Forget(session);
        }
    }

    protected override void Draw(IRenderContext context)
    {
        if (!Hub.AnyConnected)
        {
            DrawIconAndText(context, Icons.Chip, Gray, "Connect");
        }
        else if (Find(KeyPlace.Of(context), context.Settings) is { } session)
        {
            DrawCard(context, session.App.ShortName, session.App.Color, session.Project, Describe(session.State), ColorOf(session.State), session.State is SessionState.Waiting or SessionState.Finished or SessionState.Failed);
        }
        else
        {
            var folder = AgentSession.ProjectName(context.Settings.Get(FolderKey));
            DrawIconAndText(context, Icons.Chip, 0xFF475569, folder.Length > 0 ? folder : "No session");
        }
    }

    private AgentSession? Find(KeyPlace place, ActionSettings settings)
    {
        var app = settings.Get(AppKey, AnyApp);
        var sessions = Hub.Board.Sessions.Where(session => app == AnyApp || session.App.Id == app);
        return settings.Get(FolderKey).Trim() is { Length: > 0 } folder
            ? sessions.FirstOrDefault(session => IsIn(session, folder))
            : sessions.ElementAtOrDefault(Hub.Keys.SlotOf(place, app));
    }

    private static bool IsIn(AgentSession session, string folder)
    {
        var ignoreCase = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var wanted = folder.TrimEnd('/', '\\');
        return string.Equals(wanted.IndexOfAny(['/', '\\']) >= 0 ? session.Folder.TrimEnd('/', '\\').Replace('\\', '/') : session.Project, wanted.Replace('\\', '/'), ignoreCase);
    }
}

/// <summary>How many sessions wait for the user; each press shows the next of them.</summary>
internal sealed class NeedsYouAction(AgentHub hub) : HubAction(hub, "ai.needs-you", "Needs You",
    "Counts the AI sessions that wait for you. Press to step through their requests on the Allow and Deny keys.", Icons.Bolt)
{
    private int _next;

    protected override void Pressed(ActionContext context)
    {
        if (!Hub.AnyConnected)
        {
            OpenConnectPage(context);
            return;
        }

        var waiting = Waiting();
        if (waiting.Count > 0)
        {
            _next = (_next + 1) % waiting.Count;
            Hub.Board.Select(waiting[_next]);
        }
    }

    protected override void Draw(IRenderContext context)
    {
        if (!Hub.AnyConnected)
        {
            DrawIconAndText(context, Icons.Bolt, Gray, "Connect");
            return;
        }

        var waiting = Waiting();
        if (waiting.Count == 0)
        {
            DrawIconAndText(context, Icons.Bolt, 0xFF475569, "All clear");
            return;
        }

        var current = Hub.Board.CurrentRequest;
        var shown = waiting.Find(session => session.App == current?.App && session.Id == current.SessionId) ?? waiting[_next % waiting.Count];
        DrawCard(context, waiting.Count == 1 ? "1 needs you" : $"{waiting.Count} need you", Amber, shown.Project, shown.App.ShortName, Amber, standsOut: true);
    }

    /// <summary>In a steady order, so stepping reaches each of them.</summary>
    private List<AgentSession> Waiting() => [.. Hub.Board.Sessions.Where(static session => session.State == SessionState.Waiting).OrderBy(static session => session.Since).ThenBy(static session => session.Id, StringComparer.Ordinal)];
}

/// <summary>
/// Allows or denies the current permission request. The answer is for exactly the request the key showed:
/// Allow works only after the whole request was in view, so a press meant for something else, or for the
/// request before, can't run a command nobody read.
/// </summary>
internal sealed class AnswerAction(AgentHub hub, bool allow) : HubAction(hub, allow ? AllowId : DenyId, allow ? "Allow" : "Deny",
    allow ? "Allows what Claude Code or Codex asks for, once. Lights up when there is a request and you could read all of it."
          : "Denies what Claude Code or Codex asks for.",
    allow ? CheckIcon : CrossIcon)
{
    public const string AllowId = "ai.allow";
    public const string DenyId = "ai.deny";
    public const string WaitKey = "wait";

    /// <summary>How long each part of a request is shown.</summary>
    public static readonly TimeSpan PageTime = TimeSpan.FromSeconds(1.5);

    private const string CheckIcon = "M20.3 5.3L22 7L9.5 19.5L2.5 12.5L4.2 10.8L9.5 16.1Z";
    private const string CrossIcon = "M5.6 4L12 10.4L18.4 4L20 5.6L13.6 12L20 18.4L18.4 20L12 13.6L5.6 20L4 18.4L10.4 12L4 5.6Z";

    private readonly Lock _sync = new();
    private readonly Dictionary<KeyPlace, Shown> _shown = [];

    public override IReadOnlyList<ActionSettingDefinition> Settings { get; } =
    [
        new(WaitKey, "Codex waits for the deck", ActionSettingKind.Number, AgentHub.DefaultWaitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "Codex shows its own question only after this time. Claude Code shows it right away and takes whichever answer comes first.")
        {
            Range = new NumberRange(0, 120, 5) { Unit = "s" },
        },
    ];

    protected override void Pressed(ActionContext context)
    {
        Shown? shown;
        lock (_sync)
        {
            shown = _shown.GetValueOrDefault(KeyPlace.Of(context));
        }

        if (shown is not null && Hub.Board.CurrentRequest?.Number == shown.Request && (!allow || IsRead(shown)))
        {
            Hub.Board.Decide(shown.Request, allow);
        }
    }

    protected override void Gone(KeyPlace place)
    {
        lock (_sync)
        {
            _shown.Remove(place);
        }
    }

    protected override void Draw(IRenderContext context)
    {
        var place = KeyPlace.Of(context);
        if (Hub.Board.CurrentRequest is not { } request)
        {
            lock (_sync)
            {
                _shown.Remove(place);
            }

            DrawIconAndText(context, ListIcon!, 0xFF475569, Name);
            return;
        }

        var complete = request.Text.Length <= HookTranslator.MaxText;
        var pages = Paginate(context, $"{request.Tool}: {request.Text}");
        Shown shown;
        lock (_sync)
        {
            if (!_shown.TryGetValue(place, out var known) || known.Request != request.Number || known.Pages != pages.Count)
            {
                known = new Shown(request.Number, pages.Count, complete, Hub.Clock.GetUtcNow());
                _shown[place] = known;
            }

            shown = known;
        }

        var ready = !allow || IsRead(shown);
        var page = (int)((Hub.Clock.GetUtcNow() - shown.Since) / PageTime) % pages.Count;
        var color = allow ? Green : Red;
        DrawRequest(context, request, pages[page], pages.Count > 1 ? $"{page + 1}/{pages.Count}" : "", ready ? color : Gray, allow && !complete ? "Too long" : Name, ready);
        if (!ready && complete || pages.Count > 1)
        {
            DrawAgain(context, shown, page);
        }
    }

    /// <summary>The next part of the request, or the key lighting up.</summary>
    private void DrawAgain(IRenderContext context, Shown shown, int page)
    {
        var (device, place) = (context.DeviceId, KeyPlace.Of(context));
        lock (_sync)
        {
            if (shown.Scheduled == page + 1)
            {
                return;
            }

            _shown[place] = shown with { Scheduled = page + 1 };
        }

        var next = shown.Since + (PageTime * (Math.Floor((Hub.Clock.GetUtcNow() - shown.Since) / PageTime) + 1));
        _ = Task.Delay(next - Hub.Clock.GetUtcNow() + TimeSpan.FromMilliseconds(20), Hub.Clock).ContinueWith(_ =>
        {
            lock (_sync)
            {
                if (_shown.TryGetValue(place, out var current) && current.Request == shown.Request)
                {
                    _shown[place] = current with { Scheduled = 0 };
                }
            }

            Hub.Keys.RequestRender(device);
        }, TaskScheduler.Default);
    }

    /// <summary>Whether every part of the request was in view on this key.</summary>
    private bool IsRead(Shown shown) => shown.Complete && Hub.Clock.GetUtcNow() - shown.Since >= PageTime * shown.Pages;

    private static void DrawRequest(IRenderContext context, PermissionRequest request, IReadOnlyList<string> lines, string pageNumber, uint color, string word, bool ready)
    {
        double width = context.Width, height = context.Height;
        if (context.IsCompact)
        {
            context.DrawCenteredText($"{word} {lines[0]}", width / 2, height / 2, (float)Math.Max(10, height * 0.42), color);
            return;
        }

        var pad = width * 0.06;
        var size = TextSize(context);
        context.DrawText(Shorten(AgentSession.ProjectName(request.Folder), IsWide(context) ? 24 : 12), pad, height * 0.14, size, request.App.Color);
        if (pageNumber.Length > 0)
        {
            context.DrawRightAlignedText(pageNumber, width - pad, height * 0.14, size, Gray);
        }

        for (var index = 0; index < lines.Count; index++)
        {
            context.DrawText(lines[index], pad, (height * 0.29) + (index * size * 1.2), size, White);
        }

        context.FillRoundedRect(0, height * 0.78, width, height * 0.22, height * 0.05, ready ? color : 0xFF334155);
        context.DrawCenteredText(word, width / 2, height * 0.89, (float)Math.Max(11, height * 0.15), ready ? 0xFF0F172A : 0xFFCBD5E1);
    }

    private static float TextSize(IRenderContext context) => (float)Math.Max(10, context.Height * 0.115);

    /// <summary>The request in lines that fit the key, as many parts as it takes.</summary>
    private static List<string[]> Paginate(IRenderContext context, string text)
    {
        var size = TextSize(context);
        var room = context.Width * (context.IsCompact ? 0.6 : 0.88) / size;
        var rows = context.IsCompact ? 1 : Math.Max(1, (int)(context.Height * 0.5 / (size * 1.2)));
        var lines = new List<string>();
        var rest = text;
        while (rest.Length > 0)
        {
            var end = 0;
            for (var used = 0d; end < rest.Length && (used += WidthOf(rest[end])) <= room; end++)
            {
            }

            if (end < rest.Length)
            {
                var space = rest.LastIndexOf(' ', end);
                end = space > end / 2 ? space : Math.Max(1, end);
            }

            lines.Add(rest[..end]);
            rest = rest[end..].TrimStart(' ');
        }

        return [.. lines.Chunk(rows)];
    }

    /// <summary>A letter's width as a part of the text size, on the generous side: text past the key's edge would go unread.</summary>
    private static double WidthOf(char letter) => letter switch
    {
        >= '\u1100' => 1.1,
        'W' or 'M' or '@' or '%' or 'm' or 'w' => 0.95,
        >= 'A' and <= 'Z' => 0.75,
        _ => 0.6,
    };

    /// <param name="Pages">How many parts the request takes on this key.</param>
    /// <param name="Complete">False when the request is too long to show at all.</param>
    /// <param name="Scheduled">The part after which a new drawing is on its way (from 1), 0 for none.</param>
    private sealed record Shown(long Request, int Pages, bool Complete, DateTimeOffset Since, int Scheduled = 0);
}

/// <summary>Starts a session in Claude Code's or Codex's desktop app, with a folder and a prompt filled in.</summary>
internal sealed class NewSessionAction(AgentHub hub) : HubAction(hub, "ai.new", "New AI Session",
    "Opens a new Claude Code or Codex session in its desktop app, with your folder and prompt filled in. You send it yourself.", Icons.OpenLink)
{
    private const string AppKey = "app";
    private const string FolderKey = "folder";
    private const string PromptKey = "prompt";

    public override IReadOnlyList<ActionSettingDefinition> Settings { get; } =
    [
        new(AppKey, "App", ActionSettingKind.Choice, AgentApp.Claude.Id, Options: [new(AgentApp.Claude.Id, "Claude Code (Claude desktop app)"), new(AgentApp.Codex.Id, "Codex (ChatGPT desktop app)")]),
        new(FolderKey, "Project folder", Placeholder: "Full path"),
        new(PromptKey, "Prompt", Placeholder: "Review my latest changes"),
    ];

    public override bool CanBeMultiActionStep => true;

    protected override void Pressed(ActionContext context) => Open(context, LinkFor(context.Settings), "App not found");

    protected override void Draw(IRenderContext context) =>
        DrawIconAndText(context, Icons.OpenLink, AppOf(context.Settings).Color, AgentSession.ProjectName(context.Settings.Get(FolderKey)) is { Length: > 0 } project ? project : $"New {AppOf(context.Settings).ShortName}");

    private static AgentApp AppOf(ActionSettings settings) => settings.Get(AppKey) == AgentApp.Codex.Id ? AgentApp.Codex : AgentApp.Claude;

    internal static string LinkFor(ActionSettings settings)
    {
        var codex = AppOf(settings) == AgentApp.Codex;
        var values = new[] { (codex ? "path" : "folder", settings.Get(FolderKey).Trim()), (codex ? "prompt" : "q", settings.Get(PromptKey).Trim()) }
            .Where(static pair => pair.Item2.Length > 0)
            .Select(static pair => $"{pair.Item1}={Uri.EscapeDataString(pair.Item2)}")
            .ToList();
        return (codex ? "codex://threads/new" : "claude://code/new") + (values.Count > 0 ? "?" + string.Join('&', values) : "");
    }
}

/// <summary>Opens the page that adds DeckHost's hooks to the apps; the editor shows the same page.</summary>
internal sealed class ConnectAction(AgentHub hub) : HubAction(hub, "ai.connect", "Connect AI Apps",
    "Choose which AI apps report their sessions to DeckHost. Press the key to open the page in your browser.", Icons.Toggle)
{
    public override bool HasSettingsPage => true;

    public override Uri? GetSettingsPageUri(ActionContext context) => Hub.ConnectPage;

    protected override void Pressed(ActionContext context) => OpenConnectPage(context);

    protected override void Draw(IRenderContext context) => DrawIconAndText(context, Icons.Toggle, Hub.AnyConnected ? Green : Gray, "AI apps");
}
