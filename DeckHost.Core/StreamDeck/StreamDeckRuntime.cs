using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Rendering;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeckHost.Core.StreamDeck;

/// <summary>
/// Runs Elgato Stream Deck SDK plugins the way Stream Deck does: each
/// plugin is started as its own process (native .exe or Node.js) with
/// <c>-port -pluginUUID -registerEvent -info</c> and talks JSON over a local WebSocket. DeckHost
/// translates its controls to Stream Deck "contexts" (keys = Keypad, knobs = Encoder) and draws
/// what the plugin sends with setTitle / setImage. Property inspectors open in the default
/// browser, served from the same local server.
/// </summary>
public sealed class StreamDeckRuntime : IDisposable, Plugins.IPluginStateTransfer
{
    private const string ApplicationVersion = "6.9.0";
    private const int MaxQueuedMessages = 256;

    private readonly string _dataDirectory;
    private readonly Action<string, string> _log;
    private readonly StreamDeckServer _server;
    private readonly ConcurrentDictionary<string, RunningPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, InstanceState> _instances = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Connection> _inspectors = new(StringComparer.Ordinal);
    private readonly Lock _settingsLock = new();
    private readonly JsonObject _instanceSettings;
    private readonly JsonObject _exactNodes;
    private readonly string _logDirectory;
    private readonly KeyPictureCache _pictures;
    private readonly ConcurrentDictionary<string, byte[]?> _svgCache = new(StringComparer.OrdinalIgnoreCase);

    public StreamDeckRuntime(string dataDirectory, string logDirectory, Action<string, string> log)
    {
        _dataDirectory = dataDirectory;
        _logDirectory = logDirectory;
        _log = log;
        Directory.CreateDirectory(Path.Combine(dataDirectory, "settings"));
        _instanceSettings = ReadJson(InstanceSettingsPath) as JsonObject ?? [];
        _exactNodes = ReadJson(ExactNodesPath) as JsonObject ?? [];
        _pictures = new KeyPictureCache(Path.Combine(dataDirectory, "pictures"));
        _ = Task.Run(() => _pictures.Prune(DateTime.UtcNow));
        _server = new StreamDeckServer(HandleWebSocketAsync, HandleGet);
    }

    /// <summary>
    /// Waits before restarting a plugin whose process ended unexpectedly, in order; after the last one
    /// the plugin stays stopped (<see cref="ProblemOf"/>). A process that ran for
    /// <see cref="StableRunTime"/> starts the count again.
    /// </summary>
    public IReadOnlyList<TimeSpan> RestartDelays { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10)];

    public TimeSpan StableRunTime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Raised (on a background thread, with the plugin's UUID) when a plugin stopped, restarted or gave up.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>An OpenAction device plugin (UUID) sent a device message: registerDevice, keyDown, … (the whole message).</summary>
    public event Action<string, string, JsonObject>? DevicePluginMessage;

    /// <summary>A device plugin connected (its devices may register now).</summary>
    public event Action<string>? DevicePluginConnected;

    /// <summary>A device plugin's connection ended: its devices are no longer there.</summary>
    public event Action<string>? DevicePluginDisconnected;

    /// <summary>A device plugin is no longer connected (stopped, ended or closed its socket): its devices are gone.</summary>
    private void NotifyDevicePluginGone(RunningPlugin running)
    {
        if (running.Manifest.IsDevicePlugin)
        {
            DevicePluginDisconnected?.Invoke(running.Manifest.Uuid);
        }
    }

    /// <summary>Sends a message to an OpenAction device plugin (setImage, setBrightness); queued until it connects.</summary>
    public void SendToDevicePlugin(string pluginUuid, JsonObject message) => Send(pluginUuid, message);

    /// <summary>"Runs in its own process (pid 1234)", "Restarting…"; null for a plugin that isn't running.</summary>
    public string? StatusOf(string pluginUuid) => _plugins.TryGetValue(pluginUuid, out var running) ? running.Status : null;

    /// <summary>The name in the plugin's manifest; null for a plugin that isn't started.</summary>
    public string? NameOf(string pluginUuid) => _plugins.TryGetValue(pluginUuid, out var running) ? running.Manifest.Name : null;

    /// <summary>Why the plugin stopped for good; null while it runs (or is being restarted).</summary>
    public string? ProblemOf(string pluginUuid) => _plugins.TryGetValue(pluginUuid, out var running) ? running.Problem : null;

    /// <summary>Devices reported to plugins in the -info argument and deviceDidConnect.</summary>
    public Func<IReadOnlyCollection<DeviceDefinition>> DevicesProvider { get; set; } = static () => [];

    /// <summary>
    /// The Node.js that JavaScript plugins run on, downloaded when there is none; set by the app. Without
    /// it, the "node" on the PATH is used.
    /// </summary>
    public NodeRuntime? Node { get; set; }

    /// <summary>The plugin waits for Node.js, which is being downloaded (<see cref="StatusOf"/> says how far it is).</summary>
    public bool IsGettingNode(string pluginUuid) => _plugins.TryGetValue(pluginUuid, out var running) && running.GettingNode;

    /// <summary>The plugin isn't running because Node.js couldn't be set up; <see cref="ProblemOf"/> says why.</summary>
    public bool LacksNode(string pluginUuid) => _plugins.TryGetValue(pluginUuid, out var running) && running is { LacksNode: true, Problem: not null };

    /// <summary>
    /// The older Node.js a plugin was made for, when it kept stopping on a newer one: it may need just that
    /// version (parts compiled for it). Null when that can't be why. <see cref="UseOfferedNode"/> tries it.
    /// </summary>
    public int? OfferedNodeOf(string pluginUuid) =>
        Node is not null && _plugins.TryGetValue(pluginUuid, out var running)
        && running is { Problem: not null, LacksNode: false, NodeMajor: { } used } && used > MadeForNode(running.Manifest)
            ? MadeForNode(running.Manifest)
            : null;

    /// <summary>
    /// Runs a plugin on the version of <see cref="OfferedNodeOf"/> from now on (also after a restart of
    /// DeckHost), downloading it first when needed. False when nothing is offered.
    /// </summary>
    public bool UseOfferedNode(string pluginUuid)
    {
        if (OfferedNodeOf(pluginUuid) is not { } major)
        {
            return false;
        }

        lock (_settingsLock)
        {
            _exactNodes[pluginUuid] = major;
            WriteJson(ExactNodesPath, _exactNodes);
        }

        return RestartStopped(pluginUuid);
    }

    /// <summary>The Node.js in the manifest; a plugin that names none is from before that could be chosen.</summary>
    private static int MadeForNode(StreamDeckManifest manifest) => manifest.NodeMajor ?? NodeRuntime.MinimumMajor;

    private NodeWish NodeWishOf(StreamDeckManifest manifest)
    {
        lock (_settingsLock)
        {
            // Only while the plugin still asks for that version: an update may have moved to a newer one.
            return _exactNodes[manifest.Uuid] is JsonValue value && value.TryGetValue<int>(out var major) && major == MadeForNode(manifest)
                ? new NodeWish(major, Exact: true)
                : new NodeWish(manifest.NodeMajor);
        }
    }

    private string ExactNodesPath => Path.Combine(_dataDirectory, "settings", "node-versions.json");

    public int Port => _server.Port;

    private string InstanceSettingsPath => Path.Combine(_dataDirectory, "settings", "instances.json");

    public StreamDeckApplicationPlugin CreatePlugin(StreamDeckManifest manifest) => new(this, manifest);

    /// <summary>Starts the plugin's process. Throws when it can't run on this system.</summary>
    public void Start(StreamDeckManifest manifest)
    {
        if (manifest.UnsupportedReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var running = _plugins.GetOrAdd(manifest.Uuid, _ => new RunningPlugin(manifest));
        if (running.Process is { HasExited: false })
        {
            return;
        }

        if (manifest.IsHtml)
        {
            StartHtml(manifest, running);
            return;
        }

        var programPath = Path.GetFullPath(Path.Combine(manifest.Directory, manifest.CodePath!));
        var extension = Path.GetExtension(programPath).ToLowerInvariant();
        var isNode = extension is ".js" or ".mjs" or ".cjs";
        var program = isNode ? "node" : programPath;
        if (isNode && Node is { } node)
        {
            var wish = NodeWishOf(manifest);
            if (node.Find(wish) is not { } found)
            {
                GetNode(running, node, wish);
                return;
            }

            program = found.Path;
            running.NodeMajor = found.Version.Major;
        }

        var startInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = manifest.Directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (isNode)
        {
            startInfo.ArgumentList.Add(programPath);
        }

        var port = Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var arguments = running.PositionalArguments
            ? new[] { port, manifest.Uuid, "registerPlugin", "en" }
            : ["-port", port, "-pluginUUID", manifest.Uuid, "-registerEvent", "registerPlugin", "-info", BuildInfo(manifest).ToJsonString()];
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException(T("The plugin process did not start."));
        }
        catch (System.ComponentModel.Win32Exception ex) when (isNode)
        {
            throw new InvalidOperationException(T("This plugin needs Node.js 20 or newer on the PATH (nodejs.org)."), ex);
        }

        var logPath = Path.Combine(_logDirectory, manifest.Uuid + ".log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        KeepPreviousLog(logPath);
        var logWriter = new StreamWriter(logPath, append: false) { AutoFlush = true };
        WriteProcessLog(logWriter, $"--- {manifest.Name} {manifest.Version} started {DateTime.Now:yyyy-MM-dd HH:mm:ss} (pid {process.Id}{(running.Restarts > 0 ? $", restart {running.Restarts}" : string.Empty)})");
        process.OutputDataReceived += (_, e) => WriteProcessLog(logWriter, e.Data);
        process.ErrorDataReceived += (_, e) => WriteProcessLog(logWriter, e.Data);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            _log(running.Stopping ? "Info" : "Warning", $"Stream Deck plugin {manifest.Name} stopped (exit code {SafeExitCode(process)}). Its log: {logPath}");
            CloseLog(logWriter);
            OnProcessExited(running, process);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        running.Process = process;
        running.Log = logWriter;
        running.Stopping = false;
        running.StartedAt = Environment.TickCount64;
        running.Problem = null;
        running.LacksNode = false;
        running.Status = T($"Runs in its own process (pid {process.Id})") + (running.Restarts > 0 ? T($", restarted {running.Restarts}×") : string.Empty);
        _log("Info", $"Started Stream Deck plugin {manifest.Name} ({(isNode ? $"Node.js, {program}" : Path.GetFileName(programPath))}).");
    }

    /// <summary>
    /// Downloads Node.js in the background and then starts the plugin. Its keys show as loading until
    /// then; when it fails they show as stopped, and <see cref="RestartStopped"/> tries again.
    /// </summary>
    private void GetNode(RunningPlugin running, NodeRuntime node, NodeWish wish)
    {
        if (running.GettingNode)
        {
            return;
        }

        if (running.GotNode)
        {
            // Downloaded for this plugin a moment ago and gone already: don't keep downloading it.
            throw new InvalidOperationException(T("The Node.js that DeckHost downloaded is gone; maybe an antivirus program removed it."));
        }

        var uuid = running.Manifest.Uuid;
        running.GettingNode = true;
        running.Problem = null;
        running.Status = T("Downloading Node.js, which this plugin runs on…");
        _log("Info", $"Stream Deck plugin {running.Manifest.Name} needs Node.js; downloading it.");
        _ = Task.Run(async () =>
        {
            string? problem = null;
            try
            {
                var shown = 0;
                await node.DownloadAsync(wish, percent =>
                {
                    // Every status is a refresh of the Plugins page: not for every percent.
                    if (percent >= shown + NodeProgressStep)
                    {
                        shown = percent;
                        running.Status = T($"Downloading Node.js, which this plugin runs on ({percent} %)…");
                        StatusChanged?.Invoke(uuid);
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Whatever it is: nobody waits for this task, and the plugin must not stay "downloading".
                problem = ex.Message;
            }

            // What waited for the plugin may be long out of date: the keys that are shown now appear when it registers.
            running.Pending.Clear();
            running.Reappear = true;
            running.GotNode = problem is null;
            running.LacksNode = problem is not null;
            running.Problem = problem;
            running.GettingNode = false;
            if (problem is null)
            {
                Restart(running);
                return;
            }

            running.Status = "Stopped";
            _log("Error", $"Stream Deck plugin {running.Manifest.Name} can't start: {problem}");
            RedrawVisible(running);
            StatusChanged?.Invoke(uuid);
        });
    }

    private const int NodeProgressStep = 10;

    /// <summary>
    /// A plugin's process ended. Unless DeckHost stopped it, it's started again after a moment: the
    /// messages meant for the old process are dropped, and once the new one registers it's told again
    /// what's on the devices (willAppear), so its keys come back.
    /// </summary>
    private void OnProcessExited(RunningPlugin running, Process process)
    {
        if (running.Stopping || !ReferenceEquals(running.Process, process) || !_plugins.TryGetValue(running.Manifest.Uuid, out var current) || !ReferenceEquals(current, running))
        {
            return;
        }

        running.Connection = null;
        NotifyDevicePluginGone(running);
        running.Reappear = true;
        if (!running.Registered)
        {
            if (!running.TriedPositional)
            {
                // Ended without ever connecting: maybe it reads its arguments by position (MiraBox's
                // older StreamDock template). One try that way, right away; messages stay queued.
                running.TriedPositional = true;
                running.PositionalArguments = true;
                _log("Info", $"Stream Deck plugin {running.Manifest.Name} ended without connecting; trying the arguments the way older StreamDock plugins read them.");
                _ = Task.Run(() => Restart(running));
                return;
            }

            // That didn't help either: back to Stream Deck's arguments for the usual restarts.
            running.PositionalArguments = false;
        }

        running.Pending.Clear();
        if (Environment.TickCount64 - running.StartedAt >= StableRunTime.TotalMilliseconds)
        {
            running.Restarts = 0;
        }

        ScheduleRestart(running);
    }

    private void ScheduleRestart(RunningPlugin running)
    {
        var name = running.Manifest.Name;
        if (running.Restarts >= RestartDelays.Count)
        {
            running.Problem = T($"{name} stopped {running.Restarts + 1} times in a row, so DeckHost stopped restarting it. Use Restart plugin to try again; its log is in the plugin logs folder.");
            running.Status = "Stopped";
            running.Pending.Clear();
            _log("Error", running.Problem);
            RedrawVisible(running);
            StatusChanged?.Invoke(running.Manifest.Uuid);
            return;
        }

        // Its keys do nothing until it's back: show them loading meanwhile.
        foreach (var instance in VisibleOf(running))
        {
            instance.Loading = true;
            instance.RequestRender();
        }

        var delay = RestartDelays[running.Restarts++];
        running.Status = T($"Stopped unexpectedly; restarting ({running.Restarts} of {RestartDelays.Count})…");
        _log("Warning", $"Restarting Stream Deck plugin {name} in {delay.TotalSeconds:0.#} s.");
        StatusChanged?.Invoke(running.Manifest.Uuid);
        _ = Task.Delay(delay).ContinueWith(_ => Restart(running), TaskScheduler.Default);
    }

    private IEnumerable<InstanceState> VisibleOf(RunningPlugin running) =>
        _instances.Values.Where(instance => instance.Visible && string.Equals(instance.PluginUuid, running.Manifest.Uuid, StringComparison.OrdinalIgnoreCase));

    private void RedrawVisible(RunningPlugin running)
    {
        foreach (var instance in VisibleOf(running))
        {
            instance.RequestRender();
        }
    }

    /// <summary>
    /// Starts a plugin that DeckHost gave up on (<see cref="ProblemOf"/>) again, with a fresh count of
    /// restarts; its visible keys appear again once it registers. False when the plugin hasn't given up.
    /// </summary>
    public bool RestartStopped(string pluginUuid)
    {
        if (!_plugins.TryGetValue(pluginUuid, out var running) || running.Problem is null)
        {
            return false;
        }

        running.Problem = null;
        running.LacksNode = false;
        running.GotNode = false;
        if (!running.Registered)
        {
            // It never got as far as reading its arguments: both ways are open again.
            running.TriedPositional = false;
        }

        running.Restarts = 0;
        running.Reappear = true;
        foreach (var instance in VisibleOf(running))
        {
            instance.Loading = true;
        }

        Restart(running);
        RedrawVisible(running);
        return true;
    }

    private void Restart(RunningPlugin running)
    {
        try
        {
            // Not while it is being stopped: a process started just then would never be ended.
            lock (running.Gate)
            {
                if (running.Stopping || !_plugins.TryGetValue(running.Manifest.Uuid, out var current) || !ReferenceEquals(current, running))
                {
                    return;
                }

                Start(running.Manifest);
            }

            StatusChanged?.Invoke(running.Manifest.Uuid);
        }
        catch (InvalidOperationException ex)
        {
            _log("Error", $"Could not restart Stream Deck plugin {running.Manifest.Name}: {ex.Message}");
            ScheduleRestart(running);
        }
    }

    /// <summary>Runs an HTML plugin in the app's hidden browser, the way the Stream Deck app does.</summary>
    private void StartHtml(StreamDeckManifest manifest, RunningPlugin running)
    {
        if (running.Html is not null)
        {
            return;
        }

        if (HtmlPluginHost is not { } host)
        {
            throw new InvalidOperationException(OperatingSystem.IsWindows()
                ? T("HTML-based plugins need the Microsoft Edge WebView2 runtime, which isn't available here.")
                : T("This plugin is a web page (an HTML plugin); DeckHost runs those only on Windows for now."));
        }

        var page = new Uri($"http://127.0.0.1:{Port}/plugins/{Uri.EscapeDataString(manifest.Uuid)}/{manifest.CodePath!.Replace(Path.DirectorySeparatorChar, '/').TrimStart('/')}");
        var info = System.Text.Json.JsonSerializer.Serialize(BuildInfo(manifest).ToJsonString());
        var uuid = System.Text.Json.JsonSerializer.Serialize(manifest.Uuid);
        var script = $$"""
            (function () {
              if (window.__deckhostConnected) { return; }
              var connect = window.connectElgatoStreamDeckSocket || window.connectSocket;
              if (typeof connect !== 'function') { console.error('DeckHost: the plugin page has no connectElgatoStreamDeckSocket function.'); return; }
              window.__deckhostConnected = true;
              connect({{Port}}, {{uuid}}, 'registerPlugin', {{info}});
            })();
            """;
        running.Html = host.Start(manifest.Uuid, page, script, _log);
        running.Stopping = false;
        running.Status = T("Runs in DeckHost's browser (its own browser process)");
        _log("Info", $"Started Stream Deck plugin {manifest.Name} (HTML, in DeckHost's browser).");
    }

    /// <summary>Runs HTML-based plugins; set by the app (WebView2). Without it those plugins can't start.</summary>
    public IHtmlPluginHost? HtmlPluginHost { get; set; }

    public void Stop(string pluginUuid)
    {
        if (!_plugins.TryGetValue(pluginUuid, out var running))
        {
            return;
        }

        lock (running.Gate)
        {
            running.Stopping = true;
            if (!_plugins.TryRemove(new KeyValuePair<string, RunningPlugin>(pluginUuid, running)))
            {
                return;
            }
        }

        if (running.Html is { } html)
        {
            running.Html = null;
            try
            {
                html.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }

            _log("Info", $"Stream Deck plugin {running.Manifest.Name} stopped.");
        }

        try
        {
            if (running.Process is { HasExited: false } process)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        // The process's Exited event closes it too, but that may come after this returns: until then
        // the file can't be moved for the next run or deleted on Windows.
        if (running.Log is { } log)
        {
            CloseLog(log);
        }

        running.Connection?.Close();
        running.Connection = null;
        NotifyDevicePluginGone(running);
        FlushPictures(pluginUuid);
        foreach (var layout in _layouts.Keys.Where(key => string.Equals(key.Plugin, pluginUuid, StringComparison.OrdinalIgnoreCase)))
        {
            // Another version of the plugin may bring other layouts.
            _layouts.TryRemove(layout, out _);
        }

        foreach (var key in _instances.Where(pair => string.Equals(pair.Value.PluginUuid, pluginUuid, StringComparison.OrdinalIgnoreCase)).Select(static pair => pair.Key).ToList())
        {
            _instances.TryRemove(key, out _);
        }
    }

    public void Dispose()
    {
        // All at once: stopping one after another waits for each process in turn, which added up
        // to more than Windows gives an application that is closing at shutdown.
        var running = _plugins.Values.ToList();
        foreach (var plugin in running.Where(static plugin => plugin.Html is not null))
        {
            Stop(plugin.Manifest.Uuid); // Browser pages belong to the thread that made them.
        }

        Parallel.ForEach(running.Where(static plugin => plugin.Html is null), plugin => Stop(plugin.Manifest.Uuid));
        _server.Dispose();
        FlushInstanceSettings();
    }

    // ---------------------------------------------------------------- calls from the action adapter

    internal void Appear(StreamDeckManifest manifest, StreamDeckActionManifest action, ActionContext context)
    {
        var state = GetOrCreateInstance(manifest, action, context);
        state.Visible = true;
        state.Hidden = false;
        if (_plugins.TryGetValue(manifest.Uuid, out var running))
        {
            // One layout of a plugin at a time: Audio Mixer would also use the hidden keys for its volume controls.
            DropHidden(running, other => other.DeviceId == state.DeviceId && other.ProfileId != state.ProfileId);
            if (TakeHidden(running, state.Context))
            {
                // Still running in the plugin, with its last picture: nothing to load, unless it was
                // getting ready in the background and isn't there yet.
                StartLoading(state);
                return;
            }
        }

        // Dots until the plugin answers for this key (KeyStatus.DrawLoading), but only the first time: after
        // that the key has its last picture to show while the plugin catches up.
        StartLoading(state, restarting: running is { Reappear: true });
        SendInTurn(manifest.Uuid, Envelope("willAppear", state), settle: true);
    }

    /// <summary>
    /// The key shows as loading until its plugin set it up once, sent a new picture for the one from
    /// before DeckHost restarted, or is back after a crash.
    /// </summary>
    private void StartLoading(InstanceState state, bool restarting = false)
    {
        if (state.SetUp && state.Last is null && !restarting)
        {
            return;
        }

        state.Loading = true;
        state.LoadingSince = Environment.TickCount64;
        if (LoadingDelay > TimeSpan.Zero)
        {
            _ = Task.Delay(LoadingDelay).ContinueWith(_ =>
            {
                if (state.Loading)
                {
                    state.RequestRender();
                }
            }, TaskScheduler.Default);
        }
    }

    /// <summary>A key only shows as loading after this long, so scrolling through profiles doesn't flash dots.</summary>
    internal TimeSpan LoadingDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long the keys of a layout that went out of view stay alive in their plugin: until another
    /// layout with keys of the plugin needs it, unless a limit is set. Coming back needs no
    /// willAppear, so nothing loads again: Audio Mixer took 4 seconds for a folder of nine keys each
    /// time it was opened, with every press waiting behind them.
    /// </summary>
    public TimeSpan HiddenKeepAlive { get; set; } = Timeout.InfiniteTimeSpan;

    /// <summary>How long after a change of layout the plugins start getting the hidden keys ready.</summary>
    internal TimeSpan PreloadDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The places of an action in layouts that aren't shown. Hidden keys that are gone are dropped;
    /// the ones the plugin never had are loaded in the background (<see cref="PreloadAsync"/>).
    /// </summary>
    internal void SetHiddenPlaces(StreamDeckManifest manifest, StreamDeckActionManifest action, IReadOnlyList<ActionContext> places)
    {
        if (!_plugins.TryGetValue(manifest.Uuid, out var running))
        {
            return;
        }

        var states = places.Select(place => GetOrCreateInstance(manifest, action, place)).ToList();
        var contexts = states.Select(static state => state.Context).ToHashSet(StringComparer.Ordinal);
        DropHidden(running, state => state.ActionUuid == action.Uuid && !contexts.Contains(state.Context));
        lock (running.TurnLock)
        {
            running.HiddenPlaces[action.Uuid] = states;
        }

        StartPreloading(running);
    }

    private void StartPreloading(RunningPlugin running)
    {
        lock (running.TurnLock)
        {
            if (running.Preloading || running.Stopping || running.Manifest.IsDevicePlugin || running.Connection is null)
            {
                return; // Starts when the plugin connects.
            }

            running.Preloading = true;
        }

        _ = PreloadAsync(running);
    }

    /// <summary>
    /// Hands the plugin the keys of the layouts that aren't shown, one at a time, so their pictures
    /// are there when the user opens them. Only while none of the plugin's keys is visible: a key
    /// that appears makes Audio Mixer forget the app picked on the visible ones, and a press would
    /// wait behind it. One layout per device stays alive at a time, as in <see cref="Appear"/>.
    /// </summary>
    private async Task PreloadAsync(RunningPlugin running)
    {
        await Task.Delay(PreloadDelay).ConfigureAwait(false);
        while (true)
        {
            Task turns;
            lock (running.TurnLock)
            {
                var connection = running.Connection;
                var next = connection is null || running.Stopping || HasVisibleKeys(running)
                    ? null
                    : running.HiddenPlaces.Values.SelectMany(static states => states)
                        .Where(state => !ReferenceEquals(state.LoadedBy, connection) && !running.HiddenKeys.ContainsKey(state.Context))
                        .OrderBy(static state => state.DeviceId, StringComparer.Ordinal)
                        .ThenBy(static state => state.ProfileId, StringComparer.Ordinal)
                        .FirstOrDefault();
                if (next is null)
                {
                    running.Preloading = false; // The next change of layout looks again.
                    return;
                }

                DropHidden(running, other => other.DeviceId == next.DeviceId && other.ProfileId != next.ProfileId);
                next.Hidden = true;
                running.HiddenKeys[next.Context] = new HiddenKey(next, connection!);
                next.LoadedBy = connection; // Also when its turn is cancelled: opening the layout loads it then.
                SendInTurn(running.Manifest.Uuid, Envelope("willAppear", next), settle: true);
                turns = running.Turns;
            }

            await turns.ConfigureAwait(false);
        }
    }

    private bool HasVisibleKeys(RunningPlugin running) =>
        _instances.Values.Any(state => state.Visible && string.Equals(state.PluginUuid, running.Manifest.Uuid, StringComparison.OrdinalIgnoreCase));

    /// <summary>The layout went out of view: the plugin hears about it (willDisappear) only when the user stays away.</summary>
    internal void Hide(StreamDeckManifest manifest, StreamDeckActionManifest action, ActionContext context)
    {
        if (!_instances.TryGetValue(ContextId(context.DeviceId, context.ProfileId, Plugins.StepInstance.Slot(context.ControlId, context.Settings), action.Uuid), out var state)
            || !_plugins.TryGetValue(manifest.Uuid, out var running)
            || running.Connection is not { } connection)
        {
            Disappear(manifest, action, context);
            return;
        }

        var hidden = new HiddenKey(state, connection);
        lock (running.TurnLock)
        {
            if (running.Waiting.Exists(turn => turn.Context == state.Context && turn.Event is "willAppear" or "willDisappear"))
            {
                hidden = null; // Not handed over yet: Disappear takes it back.
            }
            else
            {
                running.HiddenKeys[state.Context] = hidden;
            }
        }

        if (hidden is null)
        {
            Disappear(manifest, action, context);
            return;
        }

        state.Visible = false;
        state.Hidden = true;
        state.Loading = false;
        state.PressWaiting = false;
        if (HiddenKeepAlive != Timeout.InfiniteTimeSpan)
        {
            _ = Task.Delay(HiddenKeepAlive).ContinueWith(_ => DropHidden(running, hidden), TaskScheduler.Default);
        }
    }

    /// <summary>Whether the key was still alive in the plugin's current run; it no longer counts as hidden.</summary>
    private static bool TakeHidden(RunningPlugin running, string context)
    {
        lock (running.TurnLock)
        {
            // A restarted plugin has a new connection and knows nothing of the key.
            return running.HiddenKeys.Remove(context, out var hidden) && ReferenceEquals(hidden.Connection, running.Connection);
        }
    }

    private void DropHidden(RunningPlugin running, Func<InstanceState, bool> which)
    {
        List<HiddenKey> dropped;
        lock (running.TurnLock)
        {
            dropped = [.. running.HiddenKeys.Values.Where(hidden => which(hidden.State))];
        }

        foreach (var hidden in dropped)
        {
            DropHidden(running, hidden);
        }
    }

    /// <summary>Tells the plugin that a hidden key is gone, unless it was shown again (or dropped) meanwhile.</summary>
    private void DropHidden(RunningPlugin running, HiddenKey hidden)
    {
        lock (running.TurnLock)
        {
            if (!running.HiddenKeys.TryGetValue(hidden.State.Context, out var current) || !ReferenceEquals(current, hidden))
            {
                return;
            }

            running.HiddenKeys.Remove(hidden.State.Context);
            if (ReferenceEquals(hidden.Connection, running.Connection))
            {
                SendInTurn(running.Manifest.Uuid, Envelope("willDisappear", hidden.State), settle: false);
            }
        }
    }

    /// <summary>The settings of a control moved: a hidden key of it starts over with the right ones when it is shown.</summary>
    private void DropHidden(Plugins.ControlSlot slot)
    {
        foreach (var running in _plugins.Values)
        {
            DropHidden(running, state => state.DeviceId == slot.DeviceId && state.ProfileId == slot.ProfileId && state.ControlId == slot.ControlId);
        }
    }

    internal void Disappear(StreamDeckManifest manifest, StreamDeckActionManifest action, ActionContext context)
    {
        if (_instances.TryGetValue(ContextId(context.DeviceId, context.ProfileId, Plugins.StepInstance.Slot(context.ControlId, context.Settings), action.Uuid), out var state))
        {
            if (_plugins.TryGetValue(manifest.Uuid, out var running))
            {
                TakeHidden(running, state.Context);
            }

            state.Visible = false;
            state.Loading = false;
            state.PressWaiting = false;
            SendInTurn(manifest.Uuid, Envelope("willDisappear", state), settle: false);
        }
    }

    /// <summary>
    /// After a willAppear, the next willAppear of the same plugin waits until the plugin sent nothing
    /// for this long (at most <see cref="AppearMaxWait"/>). Plugins that set up every key on each
    /// key that appears, from several threads, break when a whole page of keys arrives at once
    /// (Audio Mixer draws the same icon twice at the same time and resets its settings).
    /// </summary>
    public TimeSpan AppearQuietTime { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// How long the first willAppear after the plugin connected waits for an answer. Audio Mixer
    /// needs three seconds before it handles its first key; its silence looked like "done", so all
    /// keys of the folder arrived at once, the plugin failed drawing them and lost their apps.
    /// </summary>
    public TimeSpan FirstAppearMaxWait { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>The longest a willAppear waits for the plugin to settle after the one before it.</summary>
    public TimeSpan AppearMaxWait { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// willAppear, willDisappear and the inputs (keyDown/keyUp, dial and touch events) go out in
    /// order per plugin: a willAppear lets the plugin settle (<see cref="AppearQuietTime"/>) before
    /// the next of these is sent, so a press waits until the keys before it have appeared.
    /// A willAppear and a willDisappear of the same key that both still wait cancel each other:
    /// going in and out of a folder quickly used to leave seconds of stale appears and disappears
    /// queued, which the plugin played back (keys loading twice) while a press waited behind them.
    /// </summary>
    private void SendInTurn(string pluginUuid, JsonObject message, bool settle)
    {
        if (!_plugins.TryGetValue(pluginUuid, out var running))
        {
            return;
        }

        var eventName = message["event"]?.GetValue<string>();
        var context = message["context"]?.GetValue<string>();
        lock (running.TurnLock)
        {
            if (context is not null && eventName is "willAppear" or "willDisappear"
                && running.Waiting.FindLast(turn => turn.Context == context) is { } last
                && last.Event != eventName && last.Event is "willAppear" or "willDisappear")
            {
                // Nothing of this key went out in between: the plugin keeps what it has, as if neither happened.
                running.Waiting.Remove(last);
                last.Cancelled = true;
                if (_instances.TryGetValue(context, out var kept) && kept.Loading)
                {
                    kept.Loading = false;
                    kept.RequestRender();
                }

                return;
            }

            var isPress = eventName is "keyDown" or "dialDown" or "touchTap";
            if (isPress && !running.Turns.IsCompleted && context is not null && _instances.TryGetValue(context, out var waiting))
            {
                // The press waits behind keys that are still appearing: show that it was seen.
                waiting.PressWaiting = true;
                waiting.RequestRender();
            }

            var queued = new QueuedTurn(context, eventName);
            running.Waiting.Add(queued);
            running.Turns = running.Turns.ContinueWith(async _ =>
            {
                lock (running.TurnLock)
                {
                    if (queued.Cancelled)
                    {
                        return;
                    }

                    running.Waiting.Remove(queued);
                }

                var instance = context is null ? null : _instances.GetValueOrDefault(context);
                if (settle && instance is not null)
                {
                    instance.AnsweredThisTime = false;
                    instance.LoadedBy = running.Connection;
                }

                Send(pluginUuid, message);
                if (isPress && instance is { PressWaiting: true })
                {
                    instance.PressWaiting = false;
                    instance.RequestRender();
                }

                if (settle && running.Connection is not null)
                {
                    await WaitUntilSettledAsync(running, instance).ConfigureAwait(false);
                    if (eventName == "willAppear" && instance is not null && (instance.Loading || !instance.SetUp || instance.Last is not null))
                    {
                        // A plugin that never sends anything for its keys doesn't stay "loading".
                        // One that showed a picture before DeckHost restarted likely sends one again: it gets longer.
                        var grace = instance.Last is not null ? LastPictureGrace : running.AnswersAppear ? LoadingGrace : TimeSpan.Zero;
                        _ = Task.Delay(grace).ContinueWith(_ => FinishLoading(instance), TaskScheduler.Default);
                    }
                }
            }, TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>
    /// Waits until the plugin went quiet after a willAppear. A plugin that answered a willAppear
    /// before (<see cref="RunningPlugin.AnswersAppear"/>) is first given the time to answer this
    /// one too: a plugin busy with the keys before it sends nothing, which looked like quiet, and
    /// the rest of the keys arrived at once. A key that never got an answer isn't waited for again.
    /// </summary>
    private async Task WaitUntilSettledAsync(RunningPlugin running, InstanceState? instance)
    {
        var sentAt = Environment.TickCount64;
        Volatile.Write(ref running.LastAppearSentAt, sentAt);
        if (!ReferenceEquals(running.WarmedUp, running.Connection))
        {
            sentAt = await WaitForFirstAnswerAsync(running, instance, sentAt).ConfigureAwait(false);
        }

        var quiet = (long)AppearQuietTime.TotalMilliseconds;
        var silent = instance is { SetUp: true, Answered: false };
        var deadline = sentAt + (long)AppearMaxWait.TotalMilliseconds;
        while (true)
        {
            var now = Environment.TickCount64;
            var heard = Volatile.Read(ref running.LastMessageAt);
            var waitingForAnswer = instance is { AnsweredThisTime: false } && running.AnswersAppear && !silent;
            var wait = (waitingForAnswer ? deadline : Math.Min(Math.Max(sentAt, heard) + quiet, deadline)) - now;
            if (wait <= 0)
            {
                return;
            }

            if (waitingForAnswer)
            {
                await running.Heard.WaitAsync(TimeSpan.FromMilliseconds(wait)).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(TimeSpan.FromMilliseconds(wait)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The first key after the plugin connected: waits until the plugin answered for that key. When it
    /// only sent something else (a log line, a settings request), <see cref="AppearMaxWait"/> after
    /// that is enough. Returns from when the usual settling counts.
    /// </summary>
    private async Task<long> WaitForFirstAnswerAsync(RunningPlugin running, InstanceState? instance, long sentAt)
    {
        var connection = running.Connection;
        var deadline = sentAt + (long)FirstAppearMaxWait.TotalMilliseconds;
        long? firstHeard = null;
        while (instance is { AnsweredThisTime: false } && ReferenceEquals(connection, running.Connection))
        {
            var now = Environment.TickCount64;
            var heard = Volatile.Read(ref running.LastMessageAt);
            firstHeard ??= heard > sentAt ? heard : null;
            var until = firstHeard is { } first ? Math.Min(deadline, first + (long)AppearMaxWait.TotalMilliseconds) : deadline;
            if (now >= until)
            {
                break;
            }

            await running.Heard.WaitAsync(TimeSpan.FromMilliseconds(until - now)).ConfigureAwait(false);
        }

        running.WarmedUp = connection;
        return firstHeard is null && instance is not { AnsweredThisTime: true } ? sentAt : Volatile.Read(ref running.LastMessageAt) - 1;
    }

    /// <summary>
    /// How long a key that went out to its plugin still shows as loading when the plugin sends
    /// nothing for it (<see cref="KeyStatus.DrawLoading"/>).
    /// </summary>
    internal TimeSpan LoadingGrace { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a key shows its picture from before DeckHost restarted (<see cref="InstanceState.Last"/>)
    /// while its plugin sends no new one.
    /// </summary>
    internal TimeSpan LastPictureGrace { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>As <see cref="LastPictureGrace"/>, from when the plugin answered for the key with something else than a picture.</summary>
    internal TimeSpan AnsweredPictureGrace { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The key shows what the plugin sent (or the action's own icon) from now on.</summary>
    private static void FinishLoading(InstanceState instance)
    {
        // Also for a key that isn't shown yet: one loaded in the background must not wait again when it is.
        instance.SetUp = true;
        if (instance.Loading || instance.Last is not null)
        {
            instance.Loading = false;
            instance.Last = null;
            instance.RequestRender();
        }
    }

    /// <summary>
    /// How long a key's new picture waits before it's written to disk (<see cref="KeyPictureCache"/>);
    /// long, so a key that changes every second doesn't write every second. A clean exit writes them all.
    /// </summary>
    internal TimeSpan PictureWriteDelay { get; set; } = TimeSpan.FromMinutes(5);

    private int _pictureWritePending;

    private void PictureChanged(InstanceState state)
    {
        state.PictureUnsaved = true;
        if (Interlocked.Exchange(ref _pictureWritePending, 1) == 0)
        {
            _ = Task.Delay(PictureWriteDelay).ContinueWith(_ =>
            {
                Volatile.Write(ref _pictureWritePending, 0);
                FlushPictures();
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Writes the pictures that changed (of one plugin, or of all).</summary>
    internal void FlushPictures(string? pluginUuid = null)
    {
        foreach (var state in _instances.Values.Where(state => pluginUuid is null || string.Equals(state.PluginUuid, pluginUuid, StringComparison.OrdinalIgnoreCase)))
        {
            if (state.PictureUnsaved)
            {
                state.PictureUnsaved = false;
                _pictures.Save(state.Context, new KeyPicture(state.Title, state.Image, state.Feedback, state.State));
            }
        }
    }

    /// <summary>Tells every connected plugin that the computer woke up, so it reconnects and refreshes its keys (Stream Deck's systemDidWakeUp).</summary>
    public void NotifySystemWake()
    {
        foreach (var running in _plugins.Values)
        {
            if (running.Connection is { } connection && !running.Manifest.IsDevicePlugin)
            {
                _ = connection.SendAsync(new JsonObject { ["event"] = "systemDidWakeUp" });
            }
        }
    }

    internal void Execute(StreamDeckManifest manifest, StreamDeckActionManifest action, ActionContext context)
    {
        var state = GetOrCreateInstance(manifest, action, context);
        var encoder = IsDial(state.Controller);
        // Inputs wait behind the willAppears still being handed over (SendInTurn): plugins such as
        // Audio Mixer reset what a press selected whenever another key appears, so a tap while a
        // folder was still loading vanished again.
        _log("Debug", $"{manifest.Name}: {context.EventType} on {context.ControlId} → {action.Uuid} (state {state.State}).");
        switch (context.EventType)
        {
            case InputCapabilities.Press when encoder && context.ControlId.StartsWith("touch.", StringComparison.Ordinal):
                // A dial action on a touch zone: a tap on its strip segment, like on a Stream Deck +.
                SendInTurn(manifest.Uuid, Envelope("touchTap", state, new JsonObject { ["tapPos"] = new JsonArray(100, 50), ["hold"] = false }), settle: false);
                break;
            case InputCapabilities.Press:
                SendInTurn(manifest.Uuid, Envelope(encoder ? "dialDown" : "keyDown", state), settle: false);
                break;
            case InputCapabilities.Release when encoder && context.ControlId.StartsWith("touch.", StringComparison.Ordinal):
                // The tap was the whole gesture: a dial action got touchTap and has nothing to release.
                break;
            case InputCapabilities.Release:
                SendInTurn(manifest.Uuid, Envelope(encoder ? "dialUp" : "keyUp", state), settle: false);
                break;
            case InputCapabilities.Rotate when encoder:
                SendInTurn(manifest.Uuid, Envelope("dialRotate", state, new JsonObject { ["ticks"] = context.Value, ["pressed"] = false }), settle: false);
                break;
            // A key action on a knob only gets the presses: a plugin made for keys doesn't know dialRotate.
        }
    }

    internal void Render(StreamDeckManifest manifest, StreamDeckActionManifest action, IRenderContext context)
    {
        _instances.TryGetValue(ContextId(context.DeviceId, context.ProfileId, Plugins.StepInstance.Slot(context.ControlId, context.Settings), action.Uuid), out var state);
        // Until the plugin sends something new: what the key showed before DeckHost restarted.
        var last = state?.Last;
        var stateIndex = Math.Clamp(last?.State ?? state?.State ?? 0, 0, Math.Max(0, action.States.Count - 1));
        var manifestState = action.States.Count > 0 ? action.States[stateIndex] : null;

        // Custom text from Customize wins over the plugin's title, like a title override in Stream Deck.
        var ownTitle = context.Variables.TryGetValue<string>(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.AppearanceText), out var ownText) &&
                       !string.IsNullOrWhiteSpace(ownText)
            ? ownText
            : null;

        // The user's own image (Customize) replaces the plugin's image. A strip is too low for one.
        var hasOwnImage = context.Variables.TryGetValue<string>(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.AppearanceImage), out var ownImage) &&
                          !string.IsNullOrWhiteSpace(ownImage);

        if (state is not null && context is Rendering.SkiaRenderContext canvas && SceneOf(manifest, action, state) is { } scene)
        {
            // A dial action: what it shows on its touch-strip segment on a Stream Deck +, drawn where
            // DeckHost shows the knob (the touch zone above it).
            var title = scene.Items.FirstOrDefault(static item => item is { Key: "title", Type: DialItemTypes.Text });
            DialRenderer.Draw(canvas, scene, new DialContent(
                ownTitle ?? (title is { ValueSent: true } ? title.Value : null) ?? state.Title ?? last?.Title ?? title?.Value ?? manifestState?.Title ?? action.Name,
                state.Image ?? last?.Image ?? DefaultImage(manifest, manifestState?.Image) ?? DefaultImage(manifest, action.EncoderIcon) ?? DefaultImage(manifest, action.Icon),
                DefaultImage(manifest, action.EncoderBackground),
                hasOwnImage));
        }
        else
        {
            var picture = hasOwnImage ? null : state?.Image ?? last?.Image ?? DefaultImage(manifest, manifestState?.Image ?? action.Icon);

            // A knob's strip on a shared touch zone is too low for a key picture, but a wide one (an
            // information-bar clock) fits it, and says more than the action's name.
            var wideInStrip = context.IsCompact && picture is not null && IsWidePicture(picture);
            if (picture is not null && (!context.IsCompact || wideInStrip))
            {
                // Drawn for a Stream Deck, where an unlit key is black: that black becomes transparent,
                // so the control's and the profile's background show around the plugin's picture.
                context.DrawEncodedImage(picture, clearEdgeBlack: true);
            }

            var title = wideInStrip ? null : ownTitle ?? state?.Title ?? last?.Title ?? manifestState?.Title ?? (context.IsCompact ? action.Name : null);
            if (!string.IsNullOrWhiteSpace(title))
            {
                context.DrawLabel(title, TextVerticalAlignment.Bottom, Math.Max(10f, context.Height * 0.14f));
            }
        }

        if (ProblemOf(manifest.Uuid) is not null)
        {
            // The plugin crashed too often and stays stopped: the key can't do anything.
            KeyStatus.DrawStopped(context);
            return;
        }

        if (state is { Visible: true } && (state.PressWaiting || (state.Loading && Environment.TickCount64 - state.LoadingSince >= (long)LoadingDelay.TotalMilliseconds)))
        {
            KeyStatus.DrawLoading(context, state.PressWaiting);
        }

        if (state?.Flash is { } flash && flash.Until > DateTime.UtcNow)
        {
            context.FillRoundedRect(context.Width * 0.25, context.Height * 0.25, context.Width * 0.5, context.Height * 0.5, context.Height * 0.12, flash.Ok ? 0xE016A34Au : 0xE0DC2626u);
            context.DrawCenteredText(flash.Ok ? "OK" : "!", context.Width / 2d, context.Height / 2d, context.Height * 0.22f);
        }
    }

    /// <summary>Local address of the action's property inspector page (shown in DeckHost's own browser view).</summary>
    internal Uri? GetPropertyInspectorUri(StreamDeckManifest manifest, StreamDeckActionManifest action, ActionContext context)
    {
        if (action.PropertyInspectorPath is null)
        {
            return null;
        }

        var state = GetOrCreateInstance(manifest, action, context);
        return new Uri($"http://127.0.0.1:{Port}/pi/{Uri.EscapeDataString(state.Context)}");
    }

    /// <summary>
    /// Copies every plugin setting of one profile to another, so a duplicated profile behaves
    /// exactly like the original.
    /// </summary>
    public void CopyProfileSettings(string sourceProfileId, string targetProfileId)
    {
        lock (_settingsLock)
        {
            foreach (var (context, settings) in _instanceSettings.ToList())
            {
                var parts = context.Split(ContextSeparator);
                if (parts.Length == 4 && parts[1] == sourceProfileId)
                {
                    _instanceSettings[string.Join(ContextSeparator, parts[0], targetProfileId, parts[2], parts[3])] = settings?.DeepClone();
                }
            }

            WriteJson(InstanceSettingsPath, _instanceSettings);
        }
    }

    /// <summary>Moves (or copies) the plugin settings of a control, when its binding is dragged to another control.</summary>
    public void MoveControlSettings(string deviceId, string profileId, string sourceControlId, string targetControlId, bool copy) =>
        TransferControlSettings(new Plugins.ControlSlot(deviceId, profileId, sourceControlId), new Plugins.ControlSlot(deviceId, profileId, targetControlId), copy);

    /// <summary>Moves (or copies) the plugin settings of a control to a control of another layout (moved to a page or folder, cut or copied and pasted).</summary>
    public void TransferControlSettings(Plugins.ControlSlot source, Plugins.ControlSlot target, bool copy)
    {
        if (source == target)
        {
            return;
        }

        lock (_settingsLock)
        {
            foreach (var (context, settings) in _instanceSettings.ToList())
            {
                var parts = context.Split(ContextSeparator);
                if (parts.Length == 4 && parts[0] == source.DeviceId && parts[1] == source.ProfileId &&
                    Plugins.StepInstance.Move(parts[2], source.ControlId, target.ControlId) is { } slot)
                {
                    _instanceSettings[string.Join(ContextSeparator, target.DeviceId, target.ProfileId, slot, parts[3])] = settings?.DeepClone();
                    if (!copy)
                    {
                        _instanceSettings.Remove(context);
                    }
                }
            }

            WriteJson(InstanceSettingsPath, _instanceSettings);
        }

        foreach (var action in _plugins.Values.SelectMany(static running => running.Manifest.Actions))
        {
            // What was on the target is gone, and what moved away isn't on the source any more.
            _pictures.Remove(ContextId(target.DeviceId, target.ProfileId, target.ControlId, action.Uuid));
            if (!copy)
            {
                _pictures.Remove(ContextId(source.DeviceId, source.ProfileId, source.ControlId, action.Uuid));
            }
        }

        DropHidden(source);
        DropHidden(target);
    }

    /// <summary>Sets the plugin settings of an action on a control before it appears (a profile import).</summary>
    public void SetControlSettings(Plugins.ControlSlot control, string actionUuid, JsonObject settings, string? step = null) =>
        SaveInstanceSettings(ContextId(control.DeviceId, control.ProfileId, Plugins.StepInstance.Slot(control.ControlId, step), actionUuid), settings);

    public JsonObject? GetControlSettings(Plugins.ControlSlot control, string actionUuid, string? step = null) =>
        LoadInstanceSettings(ContextId(control.DeviceId, control.ProfileId, Plugins.StepInstance.Slot(control.ControlId, step), actionUuid)) is JsonObject { Count: > 0 } settings ? settings : null;

    /// <summary>The plugin's default image (PNG/JPG/GIF, or SVG rendered to PNG), cached.</summary>
    /// <summary>Pictures at least this many times wider than high are drawn in a knob's strip (see <see cref="IsWidePicture"/>).</summary>
    internal const double WidePictureAspect = 3;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], object> _wideness = [];

    /// <summary>Whether an encoded picture is a wide strip (a Neo or StreamDock information-bar image), from its header.</summary>
    internal bool IsWidePicture(byte[] picture) =>
        (bool)_wideness.GetValue(picture, static bytes =>
        {
            using var data = SkiaSharp.SKData.CreateCopy(bytes);
            using var codec = SkiaSharp.SKCodec.Create(data);
            return codec is { Info.Height: > 0 } && codec.Info.Width >= codec.Info.Height * WidePictureAspect;
        });

    /// <summary>Layouts read from plugins' folders, by plugin, controller and name; a file that can't be used is null.</summary>
    private readonly ConcurrentDictionary<(string Plugin, string Controller, string Name), DialLayout?> _layouts = new();

    /// <summary>
    /// The touch-strip layout a dial (or Neo info bar) action shows, filled with what the plugin
    /// sent; null for a key, and for a dial action that has no layout and sent nothing (it shows its picture).
    /// </summary>
    private DialScene? SceneOf(StreamDeckManifest manifest, StreamDeckActionManifest action, InstanceState state)
    {
        if (!IsDial(state.Controller) && !DialLayout.IsInfoBar(state.Controller))
        {
            return null;
        }

        var feedback = state.Feedback ?? state.Last?.Feedback;
        var name = feedback?.Layout ?? (IsDial(state.Controller) ? action.EncoderLayout : null);
        if (name is null && feedback is null)
        {
            return null;
        }

        var layout = FindLayout(manifest, state.Controller, name) ?? DialLayout.BestFor(feedback);
        if (state.Scene is { } cached && ReferenceEquals(cached.Feedback, feedback) && ReferenceEquals(cached.Scene.Layout, layout))
        {
            return cached.Scene;
        }

        var scene = DialScene.Create(layout, feedback, (source, size) => DecodeImage(source, size) ?? DefaultImage(manifest, source), state.Scene?.Scene);
        state.Scene = new DrawnFeedback(feedback, scene);
        return scene;
    }

    private DialLayout? FindLayout(StreamDeckManifest manifest, string controller, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return DialLayout.FindBuiltIn(name) ?? _layouts.GetOrAdd((manifest.Uuid, controller, name), key =>
        {
            try
            {
                var file = Path.Combine(manifest.Directory, key.Name.Replace('/', Path.DirectorySeparatorChar));
                if (DialLayout.Parse(File.ReadAllText(file), key.Name, key.Controller) is { } layout)
                {
                    return layout;
                }

                _log("Warn", $"{manifest.Name}: the layout {key.Name} has no items DeckHost can draw; a built-in layout is used.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _log("Warn", $"{manifest.Name}: the layout {key.Name} can't be read ({ex.Message}); a built-in layout is used.");
            }

            return null;
        });
    }

    private byte[]? DefaultImage(StreamDeckManifest manifest, string? relativePath)
    {
        if (manifest.ResolveImage(relativePath) is not { } path)
        {
            return null;
        }

        return _svgCache.GetOrAdd(path, static file =>
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                return file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? Rendering.SvgRasterizer.ToPng(bytes) : bytes;
            }
            catch (IOException)
            {
                return null;
            }
        });
    }

    // ---------------------------------------------------------------- WebSocket protocol

    private async Task HandleWebSocketAsync(WebSocket socket)
    {
        var connection = new Connection(socket);
        string? pluginUuid = null;
        string? inspectorContext = null;
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var message = await connection.ReceiveAsync().ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                var eventName = message["event"]?.GetValue<string>();
                if (eventName == "registerPlugin" && message["uuid"]?.GetValue<string>() is { } uuid && _plugins.TryGetValue(uuid, out var running))
                {
                    pluginUuid = uuid;
                    running.Connection = connection;
                    running.Registered = true;
                    _log("Info", $"Stream Deck plugin {running.Manifest.Name} connected.");
                    if (running.Manifest.IsDevicePlugin)
                    {
                        DevicePluginConnected?.Invoke(uuid);
                    }

                    // A device plugin drives its own devices; the other devices are none of its business.
                    foreach (var device in running.Manifest.IsDevicePlugin ? [] : DevicesProvider())
                    {
                        await connection.SendAsync(DeviceDidConnect(device)).ConfigureAwait(false);
                    }

                    // In turn, so the keys that appeared before the plugin connected reach it one at a time too.
                    while (running.Pending.TryDequeue(out var pending))
                    {
                        SendInTurn(uuid, pending, settle: pending["event"]?.GetValue<string>() == "willAppear");
                    }

                    if (running.Reappear)
                    {
                        // A restarted plugin starts from nothing: what it had on the devices appears again.
                        running.Reappear = false;
                        foreach (var instance in VisibleOf(running).ToList())
                        {
                            SendInTurn(uuid, Envelope("willAppear", instance), settle: true);
                            instance.RequestRender();
                        }
                    }

                    StartPreloading(running);
                    continue;
                }

                if (eventName == "registerPropertyInspector" && message["uuid"]?.GetValue<string>() is { } context)
                {
                    inspectorContext = context;
                    _inspectors[context] = connection;
                    if (_instances.TryGetValue(context, out var instance))
                    {
                        Send(instance.PluginUuid, Envelope("propertyInspectorDidAppear", instance, includePayload: false));
                    }

                    continue;
                }

                if (pluginUuid is not null)
                {
                    if (_plugins.TryGetValue(pluginUuid, out var sender))
                    {
                        var heardAt = Environment.TickCount64;
                        Volatile.Write(ref sender.LastMessageAt, heardAt);
                    }

                    HandlePluginMessage(pluginUuid, eventName, message);
                    sender?.SignalHeard();
                }
                else if (inspectorContext is not null)
                {
                    HandleInspectorMessage(inspectorContext, eventName, message);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or JsonException or OperationCanceledException or InvalidOperationException)
        {
        }
        finally
        {
            if (inspectorContext is not null && _inspectors.TryRemove(inspectorContext, out _) && _instances.TryGetValue(inspectorContext, out var instance))
            {
                Send(instance.PluginUuid, Envelope("propertyInspectorDidDisappear", instance, includePayload: false));
            }

            if (pluginUuid is not null && _plugins.TryGetValue(pluginUuid, out var running) && ReferenceEquals(running.Connection, connection))
            {
                running.Connection = null;
                NotifyDevicePluginGone(running);
            }
        }
    }

    private void HandlePluginMessage(string pluginUuid, string? eventName, JsonObject message)
    {
        var context = message["context"]?.GetValue<string>() ?? string.Empty;
        var payload = message["payload"] as JsonObject;
        _instances.TryGetValue(context, out var state);
        if (state is not null)
        {
            state.Answered = true;
            state.AnsweredThisTime = true;
            if (_plugins.TryGetValue(pluginUuid, out var answering))
            {
                answering.AnswersAppear = true;
            }
            state.SetUp = true;
        }

        if (state is { Loading: true })
        {
            // The plugin answered for this key: it's set up. A key with its picture from before stays
            // dimmed until the new picture comes (plugins often ask for their settings first).
            if (state.Last is null || eventName is "setTitle" or "setImage" or "setFeedback" or "setState")
            {
                state.Loading = false;
                state.RequestRender();
            }
        }

        if (state is { Last: not null })
        {
            // Also when the key was loaded in the background, where nothing shows as loading.
            _ = Task.Delay(AnsweredPictureGrace).ContinueWith(_ => FinishLoading(state), TaskScheduler.Default);
        }

        switch (eventName)
        {
            case "setTitle" when state is not null:
                state.Title = payload?["title"]?.GetValue<string>();
                state.Last = state.Last is { } before ? before with { Title = null } : null;
                if (!string.IsNullOrEmpty(state.Title))
                {
                    // The newest title wins, whichever way it was sent.
                    state.Feedback = state.Feedback?.WithoutValue("title");
                }

                PictureChanged(state);
                state.RequestRender();
                break;
            case "setImage" when state is not null:
                state.Image = DecodeImage(payload?["image"]?.GetValue<string>());
                state.Last = state.Image is null ? null : state.Last is { } older ? older with { Image = null } : null;
                PictureChanged(state);
                state.RequestRender();
                break;
            case "setFeedback" when state is not null:
                state.Feedback = DialFeedback.Merge(state.Feedback ?? state.Last?.Feedback, payload);
                FeedbackChanged(state);
                break;
            case "setFeedbackLayout" when state is not null:
                state.Feedback = (state.Feedback ?? state.Last?.Feedback ?? new DialFeedback()).WithLayout(payload?["layout"]?.GetValue<string>());
                FeedbackChanged(state);
                break;
            case "setState" when state is not null:
                state.State = payload?["state"]?.GetValue<int>() ?? 0;
                state.Image = null;
                state.Title = null;
                state.Last = null;
                PictureChanged(state);
                state.RequestRender();
                break;
            case "showOk" or "showAlert" when state is not null:
                state.Flash = (DateTime.UtcNow.AddSeconds(1.5), eventName == "showOk");
                state.RequestRender();
                _ = Task.Delay(1600).ContinueWith(_ => state.RequestRender(), TaskScheduler.Default);
                break;
            case "setSettings" when state is not null:
                SaveInstanceSettings(context, payload ?? []);
                SendToInspector(context, Envelope("didReceiveSettings", state));
                break;
            case "getSettings" when state is not null:
                Send(pluginUuid, Envelope("didReceiveSettings", state));
                break;
            case "setGlobalSettings":
                SaveGlobalSettings(pluginUuid, payload ?? []);
                foreach (var inspector in _instances.Values.Where(instance => instance.PluginUuid == pluginUuid))
                {
                    SendToInspector(inspector.Context, GlobalSettingsMessage(pluginUuid));
                }

                break;
            case "getGlobalSettings":
                Send(pluginUuid, GlobalSettingsMessage(pluginUuid));
                break;
            case "sendToPropertyInspector":
                SendToInspector(context, new JsonObject
                {
                    ["event"] = "sendToPropertyInspector",
                    ["action"] = state?.ActionUuid,
                    ["context"] = context,
                    ["payload"] = payload?.DeepClone(),
                });
                break;
            case "openUrl":
                OpenUrl(payload?["url"]?.GetValue<string>());
                break;
            case "registerDevice" or "deregisterDevice" or "rerenderImages" or "keyDown" or "keyUp" or "encoderChange" or "encoderDown" or "encoderUp"
                when _plugins.TryGetValue(pluginUuid, out var devicePlugin) && devicePlugin.Manifest.IsDevicePlugin:
                DevicePluginMessage?.Invoke(pluginUuid, eventName, message);
                break;
            case "logMessage":
                _log("Debug", $"[{pluginUuid}] {payload?["message"]?.GetValue<string>()}");
                break;
        }
    }

    private void FeedbackChanged(InstanceState state)
    {
        // Pictures are decoded here, on the plugin's connection, not on the host's drawing thread.
        if (_plugins.TryGetValue(state.PluginUuid, out var running) && running.Manifest.Actions.Find(action => action.Uuid == state.ActionUuid) is { } action)
        {
            SceneOf(running.Manifest, action, state);
        }

        PictureChanged(state);
        state.RequestRender();
    }

    private void HandleInspectorMessage(string context, string? eventName, JsonObject message)
    {
        if (!_instances.TryGetValue(context, out var state))
        {
            return;
        }

        var payload = message["payload"] as JsonObject;
        switch (eventName)
        {
            case "sendToPlugin":
                Send(state.PluginUuid, new JsonObject
                {
                    ["event"] = "sendToPlugin",
                    ["action"] = state.ActionUuid,
                    ["context"] = context,
                    ["payload"] = payload?.DeepClone(),
                });
                break;
            case "setSettings":
                SaveInstanceSettings(context, payload ?? []);
                Send(state.PluginUuid, Envelope("didReceiveSettings", state));
                break;
            case "getSettings":
                SendToInspector(context, Envelope("didReceiveSettings", state));
                break;
            case "setGlobalSettings":
                SaveGlobalSettings(state.PluginUuid, payload ?? []);
                Send(state.PluginUuid, GlobalSettingsMessage(state.PluginUuid));
                break;
            case "getGlobalSettings":
                SendToInspector(context, GlobalSettingsMessage(state.PluginUuid));
                break;
            case "openUrl":
                OpenUrl(payload?["url"]?.GetValue<string>());
                break;
        }
    }

    private void Send(string pluginUuid, JsonObject message)
    {
        if (!_plugins.TryGetValue(pluginUuid, out var running))
        {
            return;
        }

        if (running.Connection is { } connection)
        {
            _ = connection.SendAsync(message);
        }
        else if (running.Problem is null && running.Pending.Count < MaxQueuedMessages)
        {
            // The plugin hasn't connected yet: deliver once it registers.
            running.Pending.Enqueue(message);
        }
    }

    private void SendToInspector(string context, JsonObject message)
    {
        if (_inspectors.TryGetValue(context, out var connection))
        {
            _ = connection.SendAsync(message);
        }
    }

    // ---------------------------------------------------------------- helpers

    private InstanceState GetOrCreateInstance(StreamDeckManifest manifest, StreamDeckActionManifest action, ActionContext place)
    {
        var (deviceId, profileId, controlId) = (place.DeviceId, place.ProfileId, place.ControlId);
        var context = ContextId(deviceId, profileId, Plugins.StepInstance.Slot(controlId, place.Settings), action.Uuid);
        var state = _instances.GetOrAdd(context, _ =>
        {
            var (row, column, controller) = Coordinates(controlId, action);
            return new InstanceState(context, manifest.Uuid, action.Uuid, deviceId, profileId, controlId, controller, row, column) { Last = _pictures.Load(context) };
        });
        state.Host = place.Host;
        return state;
    }

    // Device and control ids contain dots, so the parts are separated with '|'.
    private const char ContextSeparator = '|';

    private static string ContextId(string deviceId, string profileId, string controlId, string actionUuid) =>
        string.Join(ContextSeparator, deviceId, string.IsNullOrEmpty(profileId) ? "default" : profileId, controlId, actionUuid);

    private static (int Row, int Column, string Controller) Coordinates(string controlId, StreamDeckActionManifest action)
    {
        var dot = controlId.LastIndexOf('.');
        _ = int.TryParse(controlId.AsSpan(dot + 1), out var index);
        var controller = action.ControllerFor(controlId);
        if (controlId.StartsWith("encoder.", StringComparison.Ordinal) || IsDial(controller))
        {
            // Dials are numbered along the row (Stream Deck + coordinates: column = dial, row 0).
            return (0, index, controller);
        }

        return controlId.StartsWith("touch.", StringComparison.Ordinal) ? (2, index, controller) : (index / 5, index % 5, controller);
    }

    private JsonObject Envelope(string eventName, InstanceState state, JsonObject? extra = null, bool includePayload = true)
    {
        var message = new JsonObject
        {
            ["event"] = eventName,
            ["action"] = state.ActionUuid,
            ["context"] = state.Context,
            ["device"] = state.DeviceId,
        };

        if (includePayload)
        {
            var payload = new JsonObject
            {
                ["settings"] = LoadInstanceSettings(state.Context),
                ["coordinates"] = new JsonObject { ["column"] = state.Column, ["row"] = state.Row },
                ["controller"] = state.Controller,
                ["state"] = state.State,
                ["isInMultiAction"] = false,
            };

            foreach (var (key, value) in extra ?? [])
            {
                payload[key] = value?.DeepClone();
            }

            message["payload"] = payload;
        }

        return message;
    }

    private JsonObject BuildInfo(StreamDeckManifest manifest) => new()
    {
        ["application"] = new JsonObject
        {
            ["font"] = "Segoe UI",
            ["language"] = "en",
            ["platform"] = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux",
            ["platformVersion"] = Environment.OSVersion.Version.ToString(),
            ["version"] = ApplicationVersion,
        },
        ["plugin"] = new JsonObject { ["uuid"] = manifest.Uuid, ["version"] = manifest.Version },
        ["devicePixelRatio"] = 2,
        ["colors"] = new JsonObject
        {
            ["buttonPressedBackgroundColor"] = "#303030FF",
            ["buttonPressedBorderColor"] = "#646464FF",
            ["buttonPressedTextColor"] = "#969696FF",
            ["disabledColor"] = "#F7821B59",
            ["highlightColor"] = "#F7821BFF",
            ["mouseDownColor"] = "#CF6304FF",
        },
        // A device plugin gets none: the devices of others aren't its own (it would treat them as connected).
        ["devices"] = new JsonArray([.. manifest.IsDevicePlugin ? [] : DevicesProvider().Select(static device => (JsonNode)DeviceInfo(device))]),
    };

    private static JsonObject DeviceInfo(DeviceDefinition device) => new()
    {
        ["id"] = device.Id,
        ["name"] = device.Name,
        ["size"] = new JsonObject { ["columns"] = 5, ["rows"] = 2 },
        ["type"] = 7, // Stream Deck + (keys, dials and a touch strip), the closest match to the N4 Pro.
    };

    private static JsonObject DeviceDidConnect(DeviceDefinition device) => new()
    {
        ["event"] = "deviceDidConnect",
        ["device"] = device.Id,
        ["deviceInfo"] = DeviceInfo(device),
    };

    private JsonObject GlobalSettingsMessage(string pluginUuid) => new()
    {
        ["event"] = "didReceiveGlobalSettings",
        ["payload"] = new JsonObject { ["settings"] = LoadGlobalSettings(pluginUuid) },
    };

    /// <summary>
    /// The plugin's global settings as saved. Read under the same lock as <see cref="SaveGlobalSettings"/>:
    /// the plugin's and its settings page's connections run in parallel, and a read during a write used to
    /// get an empty file, so the plugin was sent <c>{}</c> and lost its settings (the Discord plugin its
    /// Client ID and Secret).
    /// </summary>
    internal JsonNode LoadGlobalSettings(string pluginUuid)
    {
        var path = GlobalSettingsPath(pluginUuid);
        lock (_settingsLock)
        {
            if (!File.Exists(path))
            {
                return new JsonObject();
            }

            if (ReadJson(path) is { } settings)
            {
                return settings;
            }
        }

        _log("Warning", $"The saved settings of Stream Deck plugin {pluginUuid} can't be read ({path}); it gets empty settings.");
        return new JsonObject();
    }

    private string GlobalSettingsPath(string pluginUuid) => Path.Combine(_dataDirectory, "settings", pluginUuid + ".global.json");

    private JsonNode LoadInstanceSettings(string context)
    {
        lock (_settingsLock)
        {
            return _instanceSettings[context]?.DeepClone() ?? new JsonObject();
        }
    }

    /// <summary>
    /// How long a changed instance setting waits before instances.json is written. Writes in the
    /// meantime are written together: some plugins save every key's settings whenever any key
    /// appears (Audio Mixer: once per key for every key that appears, so a folder of eight keys
    /// wrote the whole file 64 times on the plugin's connection and its images came late).
    /// </summary>
    public TimeSpan InstanceSettingsWriteDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    private int _instanceSettingsWritePending;

    internal void SaveInstanceSettings(string context, JsonObject settings)
    {
        lock (_settingsLock)
        {
            if (_instanceSettings[context] is { } current && JsonNode.DeepEquals(current, settings))
            {
                return;
            }

            _instanceSettings[context] = settings.DeepClone();
        }

        if (Interlocked.Exchange(ref _instanceSettingsWritePending, 1) == 0)
        {
            _ = Task.Delay(InstanceSettingsWriteDelay).ContinueWith(_ => FlushInstanceSettings(), TaskScheduler.Default);
        }
    }

    /// <summary>Writes instances.json when a change waits for it (also on <see cref="Dispose"/>).</summary>
    internal void FlushInstanceSettings()
    {
        lock (_settingsLock)
        {
            if (Interlocked.Exchange(ref _instanceSettingsWritePending, 0) == 1)
            {
                WriteJson(InstanceSettingsPath, _instanceSettings);
            }
        }
    }

    internal void SaveGlobalSettings(string pluginUuid, JsonObject settings)
    {
        lock (_settingsLock)
        {
            WriteJson(GlobalSettingsPath(pluginUuid), settings);
        }
    }

    private static JsonNode? ReadJson(string path)
    {
        try
        {
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the file whole or not at all: into <c>&lt;path&gt;.tmp</c> first, then over the old one, so a
    /// reader or a crash never sees it half written.
    /// </summary>
    internal static void WriteJson(string path, JsonNode node)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Decodes a setImage payload: a data: URL (base64 or URL-encoded) with PNG/JPG/GIF/WebP or SVG,
    /// or raw SVG markup. SVG is rendered to PNG.
    /// </summary>
    internal static byte[]? DecodeImage(string? image, int svgSize = Rendering.SvgRasterizer.DefaultSize)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        byte[] data;
        if (image.TrimStart().StartsWith('<'))
        {
            data = Encoding.UTF8.GetBytes(image);
        }
        else
        {
            var comma = image.IndexOf(',');
            if (!image.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || comma < 0)
            {
                return null;
            }

            var header = image[..comma];
            var body = image[(comma + 1)..];
            try
            {
                data = header.Contains(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(body)
                    : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return Rendering.SvgRasterizer.IsSvg(data) ? Rendering.SvgRasterizer.ToPng(data, svgSize) : data;
    }

    private void OpenUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    /// <summary>
    /// Keeps the log of the plugin's previous run as <c>&lt;uuid&gt;.previous.log</c> before a new run starts
    /// its log: after a crash and restart, what the plugin printed before it ended is still there.
    /// </summary>
    internal static void KeepPreviousLog(string logPath)
    {
        try
        {
            if (File.Exists(logPath))
            {
                File.Move(logPath, PreviousLogPath(logPath), overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still open somewhere (an editor): the new run writes over it, as before.
        }
    }

    /// <summary>Where <see cref="KeepPreviousLog"/> puts the previous run's log.</summary>
    internal static string PreviousLogPath(string logPath) => Path.ChangeExtension(logPath, ".previous.log");

    private static void CloseLog(StreamWriter writer)
    {
        lock (writer)
        {
            writer.Dispose();
        }
    }

    private static void WriteProcessLog(StreamWriter writer, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (writer)
        {
            try
            {
                writer.WriteLine(line);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static string SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (InvalidOperationException)
        {
            return "?";
        }
    }

    /// <summary>Static files for property inspectors, and the page that connects one to the socket.</summary>
    private (byte[] Body, string ContentType)? HandleGet(string path)
    {
        path = path.Split('?')[0];
        if (path.StartsWith("/pi/", StringComparison.Ordinal))
        {
            var context = path["/pi/".Length..];
            if (!_instances.TryGetValue(context, out var state) || !_plugins.TryGetValue(state.PluginUuid, out var running))
            {
                return null;
            }

            var action = running.Manifest.Actions.FirstOrDefault(candidate => candidate.Uuid == state.ActionUuid);
            if (action?.PropertyInspectorPath is not { } inspector)
            {
                return null;
            }

            var actionInfo = Envelope("actionInfo", state);
            actionInfo.Remove("event");
            var page = $$"""
                <!doctype html><html><head><meta charset="utf-8"><title>{{System.Net.WebUtility.HtmlEncode(running.Manifest.Name)}} – {{System.Net.WebUtility.HtmlEncode(action.Name)}}</title>
                <style>html,body{margin:0;height:100%;background:#2D2D2D;font-family:Segoe UI,sans-serif}iframe{border:0;width:100%;height:100%}</style></head>
                <body><iframe id="pi" src="/plugins/{{Uri.EscapeDataString(running.Manifest.Uuid)}}/{{inspector.Replace('\\', '/')}}"></iframe>
                <script>
                document.getElementById('pi').addEventListener('load', function () {
                  var w = this.contentWindow;
                  var connect = w.connectElgatoStreamDeckSocket || w.connectOpenActionSocket || w.connectSocket;
                  if (connect) connect({{Port}}, {{JsonSerializer.Serialize(state.Context)}}, 'registerPropertyInspector', {{JsonSerializer.Serialize(BuildInfo(running.Manifest).ToJsonString())}}, {{JsonSerializer.Serialize(actionInfo.ToJsonString())}});
                });
                </script></body></html>
                """;
            return (Encoding.UTF8.GetBytes(page), "text/html; charset=utf-8");
        }

        if (path.StartsWith("/plugins/", StringComparison.Ordinal))
        {
            var rest = path["/plugins/".Length..];
            var slash = rest.IndexOf('/');
            if (slash <= 0 || !_plugins.TryGetValue(rest[..slash], out var running))
            {
                return null;
            }

            var root = Path.GetFullPath(running.Manifest.Directory);
            var file = Path.GetFullPath(Path.Combine(root, rest[(slash + 1)..].Replace('/', Path.DirectorySeparatorChar)));
            if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            {
                return null;
            }

            return (File.ReadAllBytes(file), ContentType(file));
        }

        return null;
    }

    private static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json",
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream",
    };

    /// <summary>A dial's controller name: Stream Deck's Encoder or MiraBox's Knob.</summary>
    private static bool IsDial(string controller) => controller is "Encoder" or "Knob";

    /// <summary>A message waiting in <see cref="RunningPlugin.Turns"/>.</summary>
    private sealed class QueuedTurn(string? context, string? eventName)
    {
        public string? Context { get; } = context;

        public string? Event { get; } = eventName;

        public bool Cancelled { get; set; }
    }

    /// <summary>A key out of view that the plugin (over this connection) still thinks is visible.</summary>
    private sealed record HiddenKey(InstanceState State, Connection Connection);

    private sealed class RunningPlugin(StreamDeckManifest manifest)
    {
        /// <summary>Held while the plugin is started again or taken out, so the two can't cross.</summary>
        public Lock Gate { get; } = new();

        /// <summary>What the process prints goes here; closed when it ends.</summary>
        public StreamWriter? Log { get; set; }

        /// <summary>
        /// Start with the arguments by position (port, uuid, register event, language), as MiraBox's
        /// older StreamDock Node.js template reads them, instead of Stream Deck's named ones.
        /// </summary>
        public bool PositionalArguments { get; set; }

        /// <summary>Tried <see cref="PositionalArguments"/> once after the plugin ended without registering.</summary>
        public bool TriedPositional { get; set; }

        /// <summary>The plugin connected and registered at least once (its arguments are right).</summary>
        public bool Registered { get; set; }

        public StreamDeckManifest Manifest { get; } = manifest;

        public Process? Process { get; set; }

        /// <summary>The hidden browser page of an HTML plugin.</summary>
        public IDisposable? Html { get; set; }

        public Connection? Connection
        {
            get;
            set
            {
                field = value;
                SignalHeard();
            }
        }

        public bool Stopping { get; set; }

        public ConcurrentQueue<JsonObject> Pending { get; } = new();

        /// <summary>Restarts since the process last ran long enough (<see cref="StableRunTime"/>).</summary>
        public int Restarts { get; set; }

        public long StartedAt { get; set; }

        /// <summary>Send willAppear for the visible instances when the (restarted) plugin registers.</summary>
        public bool Reappear { get; set; }

        public string? Status { get; set; }

        public string? Problem { get; set; }

        /// <summary>The major version of the Node.js it last ran on; null for a plugin that doesn't run on it.</summary>
        public int? NodeMajor { get; set; }

        /// <summary>Node.js is being downloaded for it (<see cref="GetNode"/>).</summary>
        public bool GettingNode { get; set; }

        /// <summary>Node.js was downloaded for it since the user last (re)started it.</summary>
        public bool GotNode { get; set; }

        /// <summary>The <see cref="Problem"/> is that Node.js couldn't be downloaded.</summary>
        public bool LacksNode { get; set; }

        /// <summary>When the plugin last sent a message (<see cref="Environment.TickCount64"/>).</summary>
        public long LastMessageAt;

        /// <summary>Released when the plugin sent something or its connection changed, for the turn that waits for an answer.</summary>
        public SemaphoreSlim Heard { get; } = new(0, 1);

        public void SignalHeard()
        {
            try
            {
                Heard.Release();
            }
            catch (SemaphoreFullException)
            {
                // Signalled already.
            }
        }

        /// <summary>The willAppear / willDisappear messages and inputs, sent one after another (<see cref="SendInTurn"/>).</summary>
        public Task Turns = Task.CompletedTask;

        public Lock TurnLock { get; } = new();

        /// <summary>The turns not started yet, in order (under <see cref="TurnLock"/>).</summary>
        public List<QueuedTurn> Waiting { get; } = [];

        /// <summary>The keys kept alive while their layout is out of view, by context (under <see cref="TurnLock"/>).</summary>
        public Dictionary<string, HiddenKey> HiddenKeys { get; } = [];

        /// <summary>The keys in layouts that aren't shown, by action (under <see cref="TurnLock"/>).</summary>
        public Dictionary<string, List<InstanceState>> HiddenPlaces { get; } = [];

        /// <summary><see cref="PreloadAsync"/> is at work (under <see cref="TurnLock"/>).</summary>
        public bool Preloading;

        /// <summary>The connection over which the first willAppear was handled (<see cref="FirstAppearMaxWait"/>).</summary>
        public Connection? WarmedUp;

        /// <summary>Whether the plugin sends something for its keys (<see cref="WaitUntilSettledAsync"/>); some only show their own icon.</summary>
        public bool AnswersAppear;

        /// <summary>When the last willAppear went out (<see cref="Environment.TickCount64"/>).</summary>
        public long LastAppearSentAt = long.MinValue / 2;
    }

    private sealed record DrawnFeedback(DialFeedback? Feedback, DialScene Scene);

    private sealed class InstanceState(string context, string pluginUuid, string actionUuid, string deviceId, string profileId, string controlId, string controller, int row, int column)
    {
        public string Context { get; } = context;

        public string PluginUuid { get; } = pluginUuid;

        public string ActionUuid { get; } = actionUuid;

        public string DeviceId { get; } = deviceId;

        public string ProfileId { get; } = profileId;

        public string ControlId { get; } = controlId;

        public string Controller { get; } = controller;

        public int Row { get; } = row;

        public int Column { get; } = column;

        public IActionHost Host { get; set; } = NullActionHost.Instance;

        public bool Visible { get; set; }

        public string? Title { get; set; }

        public byte[]? Image { get; set; }

        /// <summary>What a dial action sent with setFeedback and setFeedbackLayout; null until it does.</summary>
        public DialFeedback? Feedback { get; set; }

        /// <summary>The layout filled with <see cref="Feedback"/>, kept until that changes.</summary>
        public volatile DrawnFeedback? Scene;

        public int State { get; set; }

        public (DateTime Until, bool Ok)? Flash { get; set; }

        /// <summary>
        /// What the key showed when DeckHost (or the plugin) last ran, shown dimmed until the plugin sends
        /// its picture (<see cref="LastPictureGrace"/>); null after that.
        /// </summary>
        public KeyPicture? Last { get; set; }

        /// <summary>Its picture changed since it was written to <see cref="KeyPictureCache"/>.</summary>
        public volatile bool PictureUnsaved;

        /// <summary>Appeared, and the plugin sent nothing for this key yet (<see cref="KeyStatus.DrawLoading"/>).</summary>
        public volatile bool Loading;

        /// <summary>A press waits behind keys that are still appearing (<see cref="SendInTurn"/>).</summary>
        public volatile bool PressWaiting;

        /// <summary>Its layout is out of view: what the plugin sends is kept, but there is nothing to draw (<see cref="Hide"/>).</summary>
        public volatile bool Hidden;

        /// <summary>When it started loading (<see cref="Environment.TickCount64"/>).</summary>
        public long LoadingSince;

        /// <summary>The plugin sent something for this key since its last willAppear.</summary>
        public volatile bool AnsweredThisTime;

        /// <summary>The run of the plugin (its connection) that last got a willAppear for this key.</summary>
        public volatile Connection? LoadedBy;

        /// <summary>The plugin sent something for this key at least once.</summary>
        public volatile bool Answered;

        /// <summary>The key finished loading once: the plugin answered, or stayed silent for <see cref="LoadingGrace"/>.</summary>
        public volatile bool SetUp;

        public void RequestRender()
        {
            if (!Hidden)
            {
                Host.RequestRender(DeviceId, ControlId);
            }
        }
    }

    private sealed class Connection(WebSocket socket)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public async Task SendAsync(JsonObject message)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
            {
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public async Task<JsonObject?> ReceiveAsync()
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var result = await socket.ReceiveAsync(chunk, CancellationToken.None).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                buffer.Write(chunk, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return JsonNode.Parse(buffer.ToArray()) as JsonObject;
                }
            }
        }

        public void Close()
        {
            try
            {
                socket.Abort();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
