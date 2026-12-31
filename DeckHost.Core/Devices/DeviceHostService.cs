using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Interfaces;
using DeckHost.Core.Models;
using DeckHost.Core.Rendering;
using DeckHost.Core.Workflows;
using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Reactive.Linq;

namespace DeckHost.Core.Devices;

/// <summary>
/// Owns the runtime: plugin initialization, input dispatch, rendering and device output.
/// <para>
/// Threading model: every public call only queues work. One worker task processes the queue in
/// order and owns all mutable state, so nothing here needs locks except the log buffer and the
/// published snapshots. Native SDK callbacks therefore return immediately, and the UI thread
/// never waits on USB I/O.
/// </para>
/// <para>
/// Rendering: after each batch of work, every "dirty" device is re-rendered control by control,
/// but a control is only pushed to the device when its pixels differ from the last frame pushed.
/// </para>
/// <para>
/// A control without a display can be linked to another control's display
/// (<see cref="PhysicalControl.DisplayControlId"/>: a knob and the touch zone above it). Its action
/// is then drawn there, and a tap on a display that has no action of its own presses it.
/// </para>
/// </summary>
public sealed class DeviceHostService : IDeviceHostService, IDeviceInputSink
{
    private const int MaxLogEntries = 500;

    /// <summary>Frame interval for animated GIFs (10 fps keeps USB traffic reasonable).</summary>
    internal static readonly TimeSpan AnimationInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Light effects run faster than images: about 30 frames a second.</summary>
    private static readonly TimeSpan LightFrameInterval = TimeSpan.FromMilliseconds(33);

    /// <summary>Steady lights are sent again this often, in case the device changed them itself (sleep, its own config).</summary>
    private const long SteadyLightRefreshMilliseconds = 5000;

    /// <summary>With nothing live, the live refresh still looks again this often (a plugin's interval can change).</summary>
    internal static readonly TimeSpan LiveRefreshIdleInterval = TimeSpan.FromSeconds(1);

    private int _lightFrameQueued;
    private long _lastSteadyLightRefresh;

    /// <summary>
    /// Whether some light runs an animated effect (set by <see cref="AnimateLights"/>): only then does the
    /// light loop wake 30 times a second; otherwise it sleeps until the steady refresh or <see cref="WakeLights"/>.
    /// </summary>
    private volatile bool _lightsAnimating = true;

    private readonly SemaphoreSlim _lightWake = new(0, 1);

    /// <summary>Whether the light loop runs at full speed (some effect animates; tests).</summary>
    internal bool LightsAnimating => _lightsAnimating;

    /// <summary>When the next live control is due (UTC ticks, set by <see cref="MarkDueLiveControlsDirty"/>); the live refresh sleeps until then.</summary>
    private long _nextLiveRenderTicks;

    private readonly IVariableStore _variableStore;
    /// <summary>
    /// Replaced (never mutated), and only on the worker once it runs: plugins from packages come and go
    /// (<see cref="AddDevicePluginAsync"/>, <see cref="RemoveDevicePluginAsync"/>).
    /// </summary>
    private volatile IReadOnlyList<IDevicePlugin> _devicePlugins;

    /// <summary>The plugins this host was given at construction: it disposes those. A plugin added later belongs to whoever loaded it.</summary>
    private readonly IReadOnlyList<IDevicePlugin> _ownedDevicePlugins;
    private readonly IActionRouter _actionRouter;
    private readonly Channel<Func<ValueTask>> _work = Channel.CreateUnbounded<Func<ValueTask>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _worker;

    // Worker-owned state.
    private readonly Dictionary<string, DeviceProfile> _profilesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _activeProfilesByDeviceId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DeviceEntry> _devicesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly DirtySet _dirty = new();
    private readonly Dictionary<string, IReadOnlyList<ResolvedLayer>> _drawnBackgrounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string DeviceId, string ControlId), byte[]> _lastFrames = [];
    private readonly Dictionary<string, (byte Red, byte Green, byte Blue)> _lastBackdrops = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int Width, int Height), SurfaceRenderer> _renderers = [];
    private readonly Dictionary<(string DeviceId, string ControlId), int> _lightVersions = [];
    private readonly Dictionary<(string DeviceId, string ControlId), (byte R, byte G, byte B)> _lightsShown = [];
    private readonly Dictionary<(string DeviceId, string ControlId), long> _lightHeldUntil = [];
    private readonly Dictionary<string, LightStyle> _deviceLights = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TaskCompletionSource> _idleWaiters = [];
    private readonly SkiaDrawingResources _drawingResources = new();
    private bool _pluginsInitialized;
    private readonly IActionHost _actionHost;
    private readonly CancellationTokenSource _refreshCancellation = new();

    // Workflow event triggers (a variable changes, an app comes to the front, a timer, the profile is shown).
    private readonly WorkflowEventThrottle _eventThrottle = new();

    // Backgrounds with layers that follow a variable: the variables, and the redraw they ask for (at most one per AnimationInterval).
    private volatile HashSet<string> _backgroundKeys = [];
    private int _backgroundPending;
    private int _backgroundScheduled;

    // Variables that changed (any thread), and the controls they mark on the worker.
    private readonly ConcurrentQueue<string> _changedKeys = new();
    private int _changedKeysScheduled;
    private int _renderingThreadId;
    private readonly Dictionary<string, string> _eventValues = new(StringComparer.Ordinal);
    private readonly Dictionary<(string DeviceId, string ControlId, string NodeId), DateTimeOffset> _timerLastStart = [];

    /// <summary>Goes off when the next timer trigger is due; null until the host started.</summary>
    private ITimer? _nextTimer;
    private IDisposable? _variableChanges;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private Dictionary<string, (IDeckAction Action, ActionContext Context)> _appeared = new(StringComparer.Ordinal);

    // Layouts, plugins or what is shown changed since the actions last heard of their hidden places.
    private bool _hiddenPlacesChanged = true;
    private HashSet<Plugins.IStaysAliveWhenHidden> _withHiddenPlaces = [];
    private readonly Dictionary<(string DeviceId, string ControlId), DateTimeOffset> _nextLiveRender = [];

    // Thread-safe published state.
    private readonly Lock _logLock = new();
    private readonly Queue<RuntimeLogEntry> _runtimeLogs = new();
    private readonly ConcurrentDictionary<string, DeviceConnectionStatus> _connectionStatuses = new(StringComparer.OrdinalIgnoreCase);
    private volatile DeviceDefinition[] _devicesSnapshot = [];
    private readonly DeviceRoster? _roster;
    private volatile DeviceRosterEntry[] _rosterEntries = [];
    private readonly Dictionary<string, bool> _released = new(StringComparer.OrdinalIgnoreCase);
    private Action? _rosterChanged;
    private volatile DeviceProfile[] _profilesSnapshot = [];
    private int _startRequested;
    private int _disposed;
    private Task? _startTask;

    public event Action<RuntimeLogEntry>? RuntimeLogReceived;
    public event Action<DeviceConnectionStatus>? ConnectionStatusChanged;
    public event Action? DevicesChanged;
    public event Action<string, string>? ActiveProfileChanged;
    public event Action<ControlFrame>? ControlFrameRendered;

    public event Action<LightState>? LightChanged;
    public event Action<DeviceInputEvent>? InputReceived;
    public event Action<WorkflowTrace>? WorkflowTraced;

    /// <param name="roster">Which reported devices are in the list; null lists every device the plugins report.</param>
    public DeviceHostService(
        IEnumerable<IDevicePlugin> devicePlugins,
        IEnumerable<IApplicationPlugin> applicationPlugins,
        IVariableStore variableStore,
        DeviceRoster? roster = null)
        : this(devicePlugins, CreateRouter(variableStore, applicationPlugins, out var onActionFailed), variableStore, roster)
    {
        onActionFailed.Target = this;
    }

    public DeviceHostService(IEnumerable<IDevicePlugin> devicePlugins, IActionRouter actionRouter, IVariableStore variableStore, DeviceRoster? roster = null)
    {
        ArgumentNullException.ThrowIfNull(devicePlugins);
        ArgumentNullException.ThrowIfNull(actionRouter);
        ArgumentNullException.ThrowIfNull(variableStore);

        _roster = roster;

        _variableStore = variableStore;
        _devicePlugins = devicePlugins.ToList();
        _ownedDevicePlugins = _devicePlugins;
        _actionRouter = actionRouter;
        if (_actionRouter is ActionRouter router)
        {
            // Steps with a wait continue later on this worker.
            router.Scheduler = (deviceId, delay, work) => _ = Task.Delay(delay).ContinueWith(
                _ => Enqueue(() =>
                {
                    work();
                    _dirty.MarkDevice(deviceId);
                }),
                TaskScheduler.Default);
        }
        _actionHost = new ActionHostServices(this);
        if (_actionRouter is ActionRouter tracedRouter)
        {
            tracedRouter.Workflows.Traced += OnWorkflowTraced;
        }

        if (variableStore is State.VariableStore observable)
        {
            _variableChanges = observable.Changes
                .Where(change => IsListedVariable(change.Key) || IsControlVariable(change.Key) || _backgroundKeys.Contains(change.Key))
                .Subscribe(change =>
                {
                    var key = change.Key;
                    if (IsListedVariable(key))
                    {
                        SafeInvoke(() => VariablesChanged?.Invoke());
                    }

                    if (_backgroundKeys.Contains(key))
                    {
                        RequestBackgroundRedraw();
                    }

                    if (IsControlVariable(key) || key.StartsWith("vars.", StringComparison.Ordinal))
                    {
                        QueueChangedKey(key);
                    }

                    if (IsEventVariable(key))
                    {
                        var value = change.Value?.ToString() ?? string.Empty;
                        Enqueue(() => OnEventVariable(key, value));
                    }
                });
        }

        foreach (var duplicate in _actionRouter.DuplicateActionKeys)
        {
            Log("Warning", $"Action '{duplicate}' is registered more than once; only the first registration is used.");
        }

        // Read the initial definitions synchronously so the UI can show devices before StartAsync.
        RefreshDevices(raiseEvent: false);

        foreach (var plugin in _devicePlugins)
        {
            plugin.DevicesChanged += OnPluginDevicesChanged;
        }

        _worker = Task.Run(RunWorkerAsync);
    }

    public IReadOnlyCollection<DeviceDefinition> Devices => _devicesSnapshot;

    public IReadOnlyCollection<DeviceProfile> Profiles => _profilesSnapshot;

    public IReadOnlyCollection<RuntimeLogEntry> RuntimeLogs
    {
        get
        {
            lock (_logLock)
            {
                return _runtimeLogs.ToArray();
            }
        }
    }

    public IReadOnlyCollection<DeviceConnectionStatus> ConnectionStatuses => _connectionStatuses.Values.ToArray();

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DeviceStatistics> _statistics = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DeviceStatistics> DeviceStatistics => [.. _statistics.Values.OrderBy(static statistics => statistics.DeviceId, StringComparer.Ordinal)];

    /// <summary>Updates a device's statistics (on the worker; readers get immutable snapshots).</summary>
    private void Count(string deviceId, Func<DeviceStatistics, DeviceStatistics> change) =>
        _statistics.AddOrUpdate(deviceId, id => change(new DeviceStatistics(id, 0, null, 0, 0, 0, null, null)), (_, current) => change(current));

    public void SetProfiles(IEnumerable<DeviceProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var snapshot = profiles.ToArray();
        Enqueue(() => ApplyProfiles(snapshot));
    }

    public void SetActiveProfile(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        Enqueue(() => ActivateProfile(profileId));
    }

    public void ReportInput(DeviceInputEvent inputEvent)
    {
        ArgumentNullException.ThrowIfNull(inputEvent);
        Enqueue(() => HandleInput(inputEvent, simulated: false));
    }

    public void SetDeviceLight(string deviceId, LightStyle? style) => Enqueue(() =>
    {
        if (style is null)
        {
            _deviceLights.Remove(deviceId);
        }
        else
        {
            _deviceLights[deviceId] = style;
        }

        ApplyIdleLights(deviceId);
    });

    public void SimulateInput(DeviceInputEvent inputEvent)
    {
        ArgumentNullException.ThrowIfNull(inputEvent);
        Enqueue(() => HandleInput(inputEvent, simulated: true));
    }

    private readonly HashSet<string> _pausedDevices = new(StringComparer.OrdinalIgnoreCase);

    public void SetDevicePaused(string deviceId, bool paused) => Enqueue(() =>
    {
        if (paused)
        {
            // Nothing can be sent while it is paused: bring it back first.
            NoteUse(deviceId);
        }

        if (paused ? _pausedDevices.Add(deviceId) : _pausedDevices.Remove(deviceId))
        {
            Log("Information", paused ? $"Paused '{deviceId}' (firmware update)." : $"Resumed '{deviceId}'.");
            if (!paused)
            {
                NoteUse(deviceId);
                ForgetFrames(deviceId);
                _dirty.MarkDevice(deviceId);
                ApplyIdleLights(deviceId);
                ApplyBacklight(deviceId);
            }
        }
    });

    /// <summary>What every device shows while the computer is locked; null while it isn't (or the devices stay on).</summary>
    private DeviceLockScreen? _lockScreen;

    private const string LockLayoutId = "(locked)";

    public void SetLockScreen(DeviceLockScreen? screen) => Enqueue(() =>
    {
        if (Equals(_lockScreen, screen))
        {
            return;
        }

        if ((_lockScreen is null) != (screen is null))
        {
            Log("Information", screen is null ? "The devices are back on." : "The computer is locked: the devices show their lock screen and ignore input.");
        }

        _lockScreen = screen;
        UpdateBackgroundKeys();
        foreach (var deviceId in _devicesById.Keys)
        {
            if (screen is null)
            {
                // Somebody signed in again: a device that went to sleep meanwhile comes back too.
                NoteUse(deviceId);
            }

            _dirty.MarkDevice(deviceId);
            ApplyBacklight(deviceId);
            ApplyIdleLights(deviceId);
        }
    });

    /// <summary>
    /// The layout a device shows: its active one, or while the computer is locked an empty one with the
    /// lock background, so it is drawn (layers, GIFs, variables) like any other background.
    /// </summary>
    private DeviceProfile? ShownProfile(string deviceId) => _lockScreen is { } locked
        ? new DeviceProfile(LockLayoutId, "Locked", deviceId, [], Background: locked.Background)
        : GetActiveProfile(deviceId);

    private void UpdateBackgroundKeys() =>
        _backgroundKeys = _profilesById.Values.Select(static profile => profile.Background)
            .Append(_lockScreen?.Background)
            .SelectMany(BackgroundLayers.BoundVariables)
            .ToHashSet(StringComparer.Ordinal);

    public void Redraw(string deviceId) => Enqueue(() =>
    {
        ForgetControlFrames(deviceId);
        _dirty.MarkDevice(deviceId);
    });

    public void RedrawDevices() => Enqueue(() =>
    {
        foreach (var deviceId in _devicesById.Keys)
        {
            ForgetFrames(deviceId);
            _dirty.MarkDevice(deviceId);
            ApplyIdleLights(deviceId);
            BlankAgainIfAsleep(deviceId);
        }
    });

    public void AppendLog(string level, string message) => Log(level, message);

    public void SetVariable(string key, string value) => Enqueue(() => _variableStore.Publish(key, value));

    public IReadOnlyList<KeyValuePair<string, string>> UserVariables() =>
        _variableStore is State.VariableStore store
            ? [.. store.Snapshot("vars.")
                .Select(static pair => new KeyValuePair<string, string>(WorkflowScopes.Describe(pair.Key), pair.Value?.ToString() ?? string.Empty))
                .OrderBy(static pair => pair.Key, StringComparer.Ordinal)]
            : [];

    public event Action? VariablesChanged;

    public IReadOnlyList<State.VariableInfo> Variables()
    {
        if (_variableStore is not State.VariableStore store)
        {
            return [];
        }

        var published = store.Snapshot("system.").Concat(store.Snapshot("vars."))
            .ToDictionary(static pair => pair.Key, static pair => pair.Value?.ToString() ?? string.Empty, StringComparer.Ordinal);
        foreach (var key in State.VariableCatalog.SystemKeys)
        {
            published.TryAdd(key, string.Empty);
        }

        return [.. published
            .Select(static pair => State.VariableCatalog.Describe(pair.Key, pair.Value))
            .OrderBy(static info => info.Scope)
            .ThenBy(static info => info.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public IReadOnlyList<KeyValuePair<string, object?>> VariablesUnder(string prefix) =>
        _variableStore is State.VariableStore store ? store.Snapshot(prefix) : [];

    public void RemoveVariable(string key) => Enqueue(() =>
    {
        if (key.StartsWith("vars.", StringComparison.Ordinal) && _variableStore is State.VariableStore store)
        {
            store.Remove(key);
        }
    });

    public void SetSharedWorkflows(IReadOnlyList<Workflow> workflows)
    {
        var byId = workflows.Where(static workflow => !string.IsNullOrWhiteSpace(workflow.Id))
            .GroupBy(static workflow => workflow.Id!, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);
        Enqueue(() =>
        {
            if (_actionRouter is ActionRouter router)
            {
                router.Workflows.SharedWorkflows = id => byId.GetValueOrDefault(id);
            }
        });
    }

    public void SetWorkflowBreakpoints(string deviceId, string controlId, IReadOnlyCollection<string> keys)
    {
        var copy = keys.ToArray();
        Enqueue(() =>
        {
            if (_actionRouter is ActionRouter router)
            {
                router.Workflows.SetBreakpoints(deviceId, controlId, copy);
            }
        });
    }

    public void ReleaseWorkflowRuns() => Enqueue(() =>
    {
        if (_actionRouter is ActionRouter router && router.Workflows.ReleaseAll() > 0)
        {
            _dirty.MarkDevices(_devicesById.Keys);
        }
    });

    public void ContinueWorkflow(int runId) => Enqueue(() =>
    {
        if (_actionRouter is ActionRouter router && router.Workflows.Continue(runId))
        {
            _dirty.MarkDevices(_devicesById.Keys);
        }
    });

    public void StepWorkflow(int runId) => Enqueue(() =>
    {
        if (_actionRouter is ActionRouter router && router.Workflows.Step(runId))
        {
            _dirty.MarkDevices(_devicesById.Keys);
        }
    });

    public void StopWorkflows(string deviceId, string controlId) => Enqueue(() =>
    {
        if (_actionRouter is ActionRouter router)
        {
            router.Workflows.StopAll(deviceId, controlId);
        }
    });

    public void RunWorkflowTrigger(string deviceId, string controlId, string trigger) => Enqueue(() =>
    {
        if (_actionRouter is not ActionRouter router || GetActiveProfile(deviceId) is not { } profile)
        {
            return;
        }

        var binding = profile.Bindings.FirstOrDefault(candidate =>
            candidate.ActionKind == ProfileActionKind.Workflow &&
            string.Equals(candidate.ControlId, controlId, StringComparison.OrdinalIgnoreCase));
        if (binding is null)
        {
            Log("Info", $"No workflow on '{controlId}' in the active profile to run.");
            return;
        }

        var (eventType, value) = trigger switch
        {
            WorkflowTriggers.RotateLeft => (InputCapabilities.Rotate, -1),
            WorkflowTriggers.RotateRight => (InputCapabilities.Rotate, 1),
            WorkflowTriggers.SwipeLeft => (InputCapabilities.Swipe, -1),
            WorkflowTriggers.SwipeRight => (InputCapabilities.Swipe, 1),
            WorkflowTriggers.Up => (InputCapabilities.Release, 0),
            _ => (InputCapabilities.Press, 1),
        };
        router.Workflows.Fire(profile, binding, trigger, new DeviceInputEvent(deviceId, controlId, eventType, value), _actionHost, evenIfOff: true);
        MarkControlDirty(deviceId, controlId);
    });

    /// <summary>How many steps of workflow runs are kept for looking back.</summary>
    internal const int TracesKept = 1000;

    private readonly Queue<WorkflowTrace> _recentTraces = new();

    public IReadOnlyList<WorkflowTrace> RecentWorkflowTraces()
    {
        lock (_recentTraces)
        {
            return [.. _recentTraces];
        }
    }

    private void OnWorkflowTraced(WorkflowTrace trace)
    {
        lock (_recentTraces)
        {
            _recentTraces.Enqueue(trace);
            if (_recentTraces.Count > TracesKept)
            {
                _recentTraces.Dequeue();
            }
        }

        if (trace.Kind is WorkflowTraceKind.Started or WorkflowTraceKind.Finished or WorkflowTraceKind.Stopped or WorkflowTraceKind.Failed or WorkflowTraceKind.Ignored)
        {
            Log(trace.Kind == WorkflowTraceKind.Failed ? "Warning" : "Info", $"Workflow on '{trace.ControlId}' (run {trace.RunId}): {trace.Kind}: {trace.Detail}");
        }

        SafeInvoke(() => WorkflowTraced?.Invoke(trace));
    }

    public Task<Uri?> GetActionSettingsPageAsync(string deviceId, string controlId, ActionReference? step = null)
    {
        var completion = new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_work.Writer.TryWrite(() =>
            {
                Uri? uri = null;
                if (GetActiveProfile(deviceId) is { } profile &&
                    profile.Bindings.FirstOrDefault(candidate => string.Equals(candidate.ControlId, controlId, StringComparison.OrdinalIgnoreCase)) is { } binding &&
                    (step ?? binding.Action) is var reference &&
                    _actionRouter.FindAction(reference) is { HasSettingsPage: true } action)
                {
                    SafeInvoke(() => uri = action.GetSettingsPageUri(new ActionContext(deviceId, controlId, _variableStore)
                    {
                        Settings = reference.EffectiveSettings,
                        Host = _actionHost,
                        ProfileId = profile.Id,
                    }));
                }

                completion.TrySetResult(uri);
                return ValueTask.CompletedTask;
            }))
        {
            completion.TrySetResult(null);
        }

        return completion.Task;
    }

    public void SetApplicationPlugins(IEnumerable<IApplicationPlugin> applicationPlugins)
    {
        ArgumentNullException.ThrowIfNull(applicationPlugins);
        var snapshot = applicationPlugins.ToArray();
        Enqueue(() =>
        {
            _actionRouter.SetApplicationPlugins(snapshot);
            _hiddenPlacesChanged = true;
            foreach (var duplicate in _actionRouter.DuplicateActionKeys)
            {
                Log("Warning", $"Action '{duplicate}' is registered more than once; only the first registration is used.");
            }

            // Bindings may now resolve to different (or no) actions.
            _dirty.MarkDevices(_devicesById.Keys);

            Log("Info", $"{snapshot.Length} application plugin(s) enabled.");
        });
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _startRequested, 1) == 1)
        {
            return _startTask ?? Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _startTask = completion.Task;
        EnqueueAsync(async () =>
        {
            try
            {
                await InitializePluginsAsync(cancellationToken).ConfigureAwait(false);
                _ = RunLiveRefreshAsync(_refreshCancellation.Token);
                _ = RunLightLoopAsync(_refreshCancellation.Token);
                StartTimers();
                FireEvent(WorkflowTriggers.ProfileShown, null);
                completion.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                completion.TrySetCanceled(cancellationToken);
            }
        });

        return completion.Task;
    }

    public Task WhenIdleAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_work.Writer.TryWrite(() =>
            {
                _idleWaiters.Add(completion);
                return ValueTask.CompletedTask;
            }))
        {
            completion.TrySetResult();
        }

        return completion.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (var plugin in _devicePlugins)
        {
            plugin.DevicesChanged -= OnPluginDevicesChanged;
        }

        // Blank the devices so they don't keep showing a profile nobody is running.
        _work.Writer.TryWrite(() =>
        {
            if (_pluginsInitialized)
            {
                foreach (var (deviceId, entry) in _devicesById)
                {
                    if (entry.Device.IsConnected)
                    {
                        RestoreBacklight(deviceId, entry.Plugin);
                        entry.Plugin.Output.Clear(deviceId);
                    }
                }
            }

            return ValueTask.CompletedTask;
        });
        _refreshCancellation.Cancel();
        _nextTimer?.Dispose();
        _variableChanges?.Dispose();
        _work.Writer.TryComplete();

        await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

        foreach (var plugin in _ownedDevicePlugins)
        {
            try
            {
                plugin.Dispose();
            }
            catch (Exception ex)
            {
                Log("Error", $"Disposing device plugin '{plugin.Name}' failed: {ex.Message}");
            }
        }

        if (_worker.IsCompleted)
        {
            foreach (var renderer in _renderers.Values)
            {
                renderer.Dispose();
            }

            _renderers.Clear();
            _drawingResources.Dispose();
        }
    }

    // ---------------------------------------------------------------- worker

    private async Task RunWorkerAsync()
    {
        var reader = _work.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                try
                {
                    await item().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log("Error", $"Runtime work item failed: {ex.Message}");
                }
            }

            try
            {
                RenderDirtyDevices();
            }
            catch (Exception ex)
            {
                Log("Error", $"Rendering failed: {ex.Message}");
            }

            foreach (var waiter in _idleWaiters)
            {
                waiter.TrySetResult();
            }

            _idleWaiters.Clear();
        }

        foreach (var waiter in _idleWaiters)
        {
            waiter.TrySetResult();
        }
    }

    private void Enqueue(Action work) => _work.Writer.TryWrite(() =>
    {
        work();
        return ValueTask.CompletedTask;
    });

    private void EnqueueAsync(Func<Task> work) => _work.Writer.TryWrite(() => new ValueTask(work()));

    private async Task InitializePluginsAsync(CancellationToken cancellationToken)
    {
        foreach (var plugin in _devicePlugins)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await InitializePluginAsync(plugin, cancellationToken).ConfigureAwait(false);
        }

        _pluginsInitialized = true;
        RefreshDevices(raiseEvent: true);
        FireDeviceEvents();

        foreach (var deviceId in _devicesById.Keys)
        {
            _dirty.MarkDevice(deviceId);
            ApplyIdleLights(deviceId);
            ApplyBacklight(deviceId);
        }
    }

    /// <summary>Starts one device plugin (on the worker). A failure is logged and shown on its devices, never thrown.</summary>
    private async Task InitializePluginAsync(IDevicePlugin plugin, CancellationToken cancellationToken)
    {
        var context = new DevicePluginContext(this, Log, ReportConnectionStatus, deviceId => Enqueue(() =>
        {
            // The device's own screen (and with its configuration, its LEDs) was overwritten:
            // push every image and light again. A steady light (or Off) would otherwise never
            // be sent again and the device's own lighting stayed on.
            ForgetFrames(deviceId);
            _dirty.MarkDevice(deviceId);
            ApplyIdleLights(deviceId);
            BlankAgainIfAsleep(deviceId);
        }),
        () => _devicePlugins);
        try
        {
            await plugin.InitializeAsync(context, cancellationToken).ConfigureAwait(false);
            Log("Info", $"Initialized device plugin '{plugin.Name}'.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            foreach (var device in plugin.Devices)
            {
                ReportConnectionStatus(new DeviceConnectionStatus(device.Id, "Failed", ex.Message));
            }

            Log("Error", $"Failed to initialize device plugin '{plugin.Name}': {ex.Message}");
        }
    }

    /// <summary>
    /// Hands the host a device plugin that was loaded after it started (a package that was installed or enabled).
    /// Completes once the plugin runs and its devices are listed. The host does not dispose it.
    /// </summary>
    public Task AddDevicePluginAsync(IDevicePlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return RunOnWorkerAsync(async () =>
        {
            if (_devicePlugins.Contains(plugin))
            {
                return;
            }

            // Package plugins (the hardware: MiraBox, Elgato, ...) go before the ones built in (OpenAction), in the order they
            // load: the first listed device is what the editor shows when nothing else is known.
            _devicePlugins = [.. _devicePlugins.Where(other => !_ownedDevicePlugins.Contains(other)), plugin, .. _ownedDevicePlugins];
            plugin.DevicesChanged += OnPluginDevicesChanged;
            if (!_pluginsInitialized)
            {
                // StartAsync initializes every plugin in the list; what it reports now is listed already (as at construction).
                RefreshDevices(raiseEvent: false);
                return;
            }

            await InitializePluginAsync(plugin, CancellationToken.None).ConfigureAwait(false);
            RefreshDevices(raiseEvent: true);
            foreach (var deviceId in _devicesById.Where(pair => ReferenceEquals(pair.Value.Plugin, plugin)).Select(static pair => pair.Key).ToList())
            {
                _dirty.MarkDevice(deviceId);
                ApplyIdleLights(deviceId);
                ApplyBacklight(deviceId);
            }
        });
    }

    /// <summary>
    /// Stops using a device plugin (it was disabled, replaced or uninstalled): blanks its devices, drops them from the list
    /// and lets go of it. Completes before the caller may dispose the plugin.
    /// </summary>
    public Task RemoveDevicePluginAsync(IDevicePlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return RunOnWorkerAsync(() =>
        {
            if (!_devicePlugins.Contains(plugin))
            {
                return ValueTask.CompletedTask;
            }

            plugin.DevicesChanged -= OnPluginDevicesChanged;
            if (_pluginsInitialized)
            {
                foreach (var deviceId in _devicesById.Where(pair => ReferenceEquals(pair.Value.Plugin, plugin) && pair.Value.Device.IsConnected).Select(static pair => pair.Key).ToList())
                {
                    try
                    {
                        RestoreBacklight(deviceId, plugin);
                        plugin.Output.Clear(deviceId);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Log("Warning", $"Blanking '{deviceId}' while removing '{plugin.Name}' failed: {ex.Message}");
                    }
                }
            }

            _devicePlugins = [.. _devicePlugins.Where(other => !ReferenceEquals(other, plugin))];
            RefreshDevices(raiseEvent: true);
            Log("Info", $"Device plugin '{plugin.Name}' removed.");
            return ValueTask.CompletedTask;
        });
    }

    private Task RunOnWorkerAsync(Func<ValueTask> work)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_work.Writer.TryWrite(async () =>
            {
                try
                {
                    await work().ConfigureAwait(false);
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }))
        {
            // Disposed: nothing left to add to or remove from.
            completion.TrySetResult();
        }

        return completion.Task;
    }


    private void HandleInput(DeviceInputEvent inputEvent, bool simulated)
    {
        if (_pausedDevices.Contains(inputEvent.DeviceId))
        {
            return;
        }

        var woke = NoteUse(inputEvent.DeviceId);
        if (!simulated && OnlyWakes(inputEvent, woke))
        {
            return;
        }

        // Nobody signed in may use the keys. Only what was held when the computer locked ends (the key that locked it, too).
        if (_lockScreen is not null &&
            !(inputEvent.EventType == InputCapabilities.Release && _pressedOn.ContainsKey((inputEvent.DeviceId, inputEvent.ControlId))))
        {
            return;
        }

        // Reported for every press (also unbound controls) so the editor can show it live.
        SafeInvoke(() => InputReceived?.Invoke(inputEvent));
        Count(inputEvent.DeviceId, static statistics => statistics with { Inputs = statistics.Inputs + 1, LastInput = DateTimeOffset.Now });

        var activeProfile = GetActiveProfile(inputEvent.DeviceId);
        if (activeProfile is null)
        {
            Log("Info", $"Input from '{inputEvent.DeviceId}/{inputEvent.ControlId}' ignored: no active profile.");
            return;
        }

        // A release or long press belongs to the layout its press happened on. A Folder, Back or
        // Page key switches on its press; without this its release went to whatever the new layout
        // has under the finger (a Stream Deck action got a keyUp without a keyDown).
        if (LayoutOfPress(inputEvent, activeProfile) is not { } pressedProfile)
        {
            Log("Info", $"Input {inputEvent.EventType} on '{inputEvent.ControlId}' ignored: its press was on a layout that is gone.");
            return;
        }

        var shown = ReferenceEquals(pressedProfile, activeProfile);
        activeProfile = pressedProfile;

        // Key Logic keys run a press, a double press or a hold, which needs timing.
        if (activeProfile.Bindings.FirstOrDefault(binding => binding.ActionKind == ProfileActionKind.KeyLogic &&
                string.Equals(binding.ControlId, inputEvent.ControlId, StringComparison.OrdinalIgnoreCase)) is { } keyLogic &&
            _actionRouter is ActionRouter keyLogicRouter)
        {
            HandleKeyLogic(keyLogicRouter, activeProfile, keyLogic, inputEvent);
            MarkControlDirty(inputEvent.DeviceId, inputEvent.ControlId);
            return;
        }

        // Workflows start on inputs, and on a tap, a double press or a hold (which need timing).
        if (activeProfile.Bindings.FirstOrDefault(binding => binding.ActionKind == ProfileActionKind.Workflow &&
                string.Equals(binding.ControlId, inputEvent.ControlId, StringComparison.OrdinalIgnoreCase)) is { } workflow &&
            _actionRouter is ActionRouter workflowRouter)
        {
            HandleWorkflowInput(workflowRouter, activeProfile, workflow, inputEvent);
            MarkControlDirty(inputEvent.DeviceId, inputEvent.ControlId);
            return;
        }

        var target = FindTapTarget(activeProfile, inputEvent);
        bool dispatched;
        if (target is null)
        {
            dispatched = _actionRouter.Dispatch(activeProfile, inputEvent, _actionHost);
        }
        else
        {
            // The display only shows the linked control's action: a tap is a press of that control.
            dispatched = _actionRouter.Dispatch(activeProfile, inputEvent with { ControlId = target }, _actionHost);
            dispatched |= _actionRouter.Dispatch(activeProfile, new DeviceInputEvent(inputEvent.DeviceId, target, InputCapabilities.Release, 0), _actionHost);
        }

        // A swipe over a touch strip without an action of its own flips through the profile's pages.
        if (!dispatched && target is null && inputEvent.EventType == InputCapabilities.Swipe && inputEvent.Value != 0 &&
            !activeProfile.Bindings.Any(binding => string.Equals(binding.ControlId, inputEvent.ControlId, StringComparison.OrdinalIgnoreCase)))
        {
            // Like a phone: swiping left brings the next page in from the right.
            ActivateRelativePage(inputEvent.DeviceId, inputEvent.Value < 0 ? 1 : -1);
            dispatched = true;
        }

        Log("Info", $"Input {inputEvent.EventType} ({inputEvent.Value}) on '{inputEvent.ControlId}'{(target is null ? string.Empty : $" (as a press of '{target}')")} {(dispatched ? "dispatched" : "had no matching action")}.");

        if (dispatched && shown)
        {
            HandleLightFeedback(activeProfile, target ?? inputEvent.ControlId);
        }

        // What an action changes for other controls reaches them through variables (marked when they change);
        // here only the control itself and the control it was a press of are drawn again.
        MarkControlDirty(inputEvent.DeviceId, inputEvent.ControlId);
        if (target is not null)
        {
            MarkControlDirty(inputEvent.DeviceId, target);
        }
    }

    /// <summary>The layout each held control was pressed on, until its release.</summary>
    private readonly Dictionary<(string DeviceId, string ControlId), string> _pressedOn = [];

    /// <summary>
    /// The layout an input belongs to: a press notes the shown layout; a long press and a release
    /// go to the layout their press was on (null when that layout was removed meanwhile).
    /// </summary>
    private DeviceProfile? LayoutOfPress(DeviceInputEvent inputEvent, DeviceProfile active)
    {
        var key = (inputEvent.DeviceId, inputEvent.ControlId);
        switch (inputEvent.EventType)
        {
            case InputCapabilities.Press:
                _pressedOn[key] = active.Id;
                return active;
            case InputCapabilities.LongPress or InputCapabilities.Release when _pressedOn.TryGetValue(key, out var pressedId):
                if (inputEvent.EventType == InputCapabilities.Release)
                {
                    _pressedOn.Remove(key);
                }

                if (string.Equals(pressedId, active.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return active;
                }

                return _profilesById.GetValueOrDefault(pressedId);
            default:
                return active;
        }
    }

    /// <summary>How long Key Logic waits for a second press before it runs the single press.</summary>
    public static readonly TimeSpan DoublePressWindow = TimeSpan.FromMilliseconds(300);

    private readonly Dictionary<(string DeviceId, string ControlId), KeyLogicState> _keyLogic = [];

    private sealed class KeyLogicState
    {
        public bool Held { get; set; }

        public bool Pending { get; set; }

        public int Version { get; set; }
    }

    /// <summary>
    /// Key Logic: holding runs the hold steps (on the device's long press); a release runs the press
    /// steps, unless a second press follows within <see cref="DoublePressWindow"/>, which runs the
    /// double-press steps. Without double-press steps a press runs at once.
    /// </summary>
    private void HandleKeyLogic(ActionRouter router, DeviceProfile profile, ControlBinding binding, DeviceInputEvent inputEvent) =>
        HandleGestures(
            inputEvent,
            ActionRouter.HasGroup(binding, StepGroups.Hold),
            ActionRouter.HasGroup(binding, StepGroups.DoublePress),
            group =>
            {
                if (router.DispatchGroup(profile, binding, group, inputEvent.DeviceId, _actionHost))
                {
                    HandleLightFeedback(profile, inputEvent.ControlId);
                }

                Log("Info", $"Key Logic on '{inputEvent.ControlId}': {group}.");
            });

    /// <summary>
    /// A workflow: inputs that start triggers right away go through the router; a tap, a double
    /// press and a hold are told apart like Key Logic, when the workflow listens to them.
    /// </summary>
    private void HandleWorkflowInput(ActionRouter router, DeviceProfile profile, ControlBinding binding, DeviceInputEvent inputEvent)
    {
        if (router.Dispatch(profile, inputEvent, _actionHost))
        {
            HandleLightFeedback(profile, inputEvent.ControlId);
        }

        var triggers = WorkflowEngine.TriggersOf(binding.Workflow);
        if (inputEvent.EventType is not (InputCapabilities.Press or InputCapabilities.Release or InputCapabilities.LongPress) ||
            !(triggers.Contains(WorkflowTriggers.Tap) || triggers.Contains(WorkflowTriggers.DoublePress) || triggers.Contains(WorkflowTriggers.Hold)))
        {
            return;
        }

        HandleGestures(
            inputEvent,
            triggers.Contains(WorkflowTriggers.Hold),
            triggers.Contains(WorkflowTriggers.DoublePress),
            group =>
            {
                var trigger = group switch
                {
                    StepGroups.Hold => WorkflowTriggers.Hold,
                    StepGroups.DoublePress => WorkflowTriggers.DoublePress,
                    _ => WorkflowTriggers.Tap,
                };

                // The profile and binding as they are now (a wait for a double press may span an edit).
                var current = GetActiveProfile(inputEvent.DeviceId);
                var currentBinding = current?.Bindings.FirstOrDefault(candidate =>
                    candidate.ActionKind == ProfileActionKind.Workflow &&
                    string.Equals(candidate.ControlId, inputEvent.ControlId, StringComparison.OrdinalIgnoreCase));
                if (current is not null && currentBinding is not null &&
                    router.Workflows.Fire(current, currentBinding, trigger, inputEvent with { EventType = InputCapabilities.Press, Value = 1 }, _actionHost))
                {
                    HandleLightFeedback(current, inputEvent.ControlId);
                }
            });
    }

    /// <summary>
    /// Tells a press, a double press and a hold apart: <paramref name="run"/> gets
    /// <see cref="StepGroups.Hold"/> on the device's long press (when <paramref name="hasHold"/>),
    /// <see cref="StepGroups.Press"/> on a release that didn't end a hold, or, when
    /// <paramref name="hasDouble"/>, <see cref="StepGroups.DoublePress"/> for a second release within
    /// <see cref="DoublePressWindow"/> (the single press then waits that long).
    /// </summary>
    private void HandleGestures(DeviceInputEvent inputEvent, bool hasHold, bool hasDouble, Action<string> run)
    {
        var key = (inputEvent.DeviceId, inputEvent.ControlId);
        if (!_keyLogic.TryGetValue(key, out var state))
        {
            state = new KeyLogicState();
            _keyLogic[key] = state;
        }

        switch (inputEvent.EventType)
        {
            case InputCapabilities.Press:
                state.Held = false;
                break;
            case InputCapabilities.LongPress when hasHold:
                state.Held = true;
                state.Pending = false;
                run(StepGroups.Hold);
                break;
            case InputCapabilities.Release when state.Held:
                state.Held = false;
                break;
            case InputCapabilities.Release when state.Pending:
                state.Pending = false;
                run(StepGroups.DoublePress);
                break;
            case InputCapabilities.Release when !hasDouble:
                run(StepGroups.Press);
                break;
            case InputCapabilities.Release:
                state.Pending = true;
                var version = ++state.Version;
                _ = Task.Delay(DoublePressWindow).ContinueWith(
                    _ => Enqueue(() =>
                    {
                        if (state.Pending && state.Version == version)
                        {
                            state.Pending = false;
                            run(StepGroups.Press);
                            MarkControlDirty(inputEvent.DeviceId, inputEvent.ControlId);
                        }
                    }),
                    TaskScheduler.Default);
                break;
        }
    }

    private void ApplyProfiles(IReadOnlyList<DeviceProfile> profiles)
    {
        // Somebody edited a layout: its device shows it, also when it slept. The same layouts come again when
        // another profile is picked (or follows the app in front), which isn't use of the device.
        var edited = profiles.Where(profile => !_profilesById.TryGetValue(profile.Id, out var before) || !LooksTheSame(before, profile))
            .Select(static profile => profile.DeviceId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _hiddenPlacesChanged = true;
        _profilesById.Clear();
        foreach (var profile in profiles)
        {
            _profilesById[profile.Id] = profile;
        }

        UpdateBackgroundKeys();

        // Keep the active profile per device when it still exists, else fall back to the first one.
        foreach (var deviceId in _activeProfilesByDeviceId.Keys.ToList())
        {
            if (!_profilesById.ContainsKey(_activeProfilesByDeviceId[deviceId]))
            {
                _activeProfilesByDeviceId.Remove(deviceId);
            }
        }

        foreach (var profile in profiles)
        {
            _activeProfilesByDeviceId.TryAdd(profile.DeviceId, profile.Id);
        }

        _profilesSnapshot = [.. profiles];
        UpdateHotkeys();
        OnActiveProfilesChanged();
        TickTimers();

        foreach (var deviceId in edited.Where(_devicesById.ContainsKey))
        {
            NoteUse(deviceId);
        }
    }

    private static bool LooksTheSame(DeviceProfile before, DeviceProfile after) =>
        before.Bindings.SequenceEqual(after.Bindings) &&
        before.Background?.Color == after.Background?.Color &&
        before.Background?.ImagePath == after.Background?.ImagePath &&
        (before.Background?.Layers ?? []).SequenceEqual(after.Background?.Layers ?? []);

    private void ActivateProfile(string profileId)
    {
        if (!_profilesById.TryGetValue(profileId, out var profile))
        {
            Log("Warning", $"Cannot activate unknown profile '{profileId}'.");
            return;
        }

        if (_activeProfilesByDeviceId.TryGetValue(profile.DeviceId, out var current) &&
            string.Equals(current, profile.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeProfilesByDeviceId[profile.DeviceId] = profile.Id;
        Log("Info", $"Activated profile '{profile.Name}' for device '{profile.DeviceId}'.");
        UpdateHotkeys();
        OnActiveProfilesChanged(profile.DeviceId);
        SafeInvoke(() => ActiveProfileChanged?.Invoke(profile.DeviceId, profile.Id));

        // Timers count from when the profile came; its "profile shown" workflows start.
        foreach (var key in _timerLastStart.Keys.Where(key => string.Equals(key.DeviceId, profile.DeviceId, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _timerLastStart.Remove(key);
        }

        TickTimers();
        FireEvent(WorkflowTriggers.ProfileShown, null, profile.DeviceId);
    }

    // ---------------------------------------------------------------- reactive backgrounds

    private static bool IsEventVariable(string key) => key == VariableKeys.ForegroundApp || key.StartsWith("vars.", StringComparison.Ordinal);

    /// <summary>A variable a background layer follows changed: draw the devices that show such a background again, soon (not on every value).</summary>
    private void RequestBackgroundRedraw()
    {
        Volatile.Write(ref _backgroundPending, 1);
        if (Interlocked.Exchange(ref _backgroundScheduled, 1) == 0)
        {
            Enqueue(FlushBackgroundRedraw);
        }
    }

    private void FlushBackgroundRedraw()
    {
        Volatile.Write(ref _backgroundPending, 0);
        foreach (var deviceId in _devicesById.Keys)
        {
            var background = ShownProfile(deviceId)?.Background;
            if (!BackgroundLayers.IsReactive(background))
            {
                continue;
            }

            // Only a background that looks different now (a hidden layer, or a value that moved a layer no further) needs the keys again.
            if (!_drawnBackgrounds.TryGetValue(deviceId, out var drawn) || !BackgroundLayers.Same(drawn, BackgroundLayers.Resolve(background, _variableStore)))
            {
                _dirty.MarkDevice(deviceId);
            }
        }

        // The next redraw is at least one animation interval away; a value that changed meanwhile gets it.
        _ = Task.Delay(AnimationInterval).ContinueWith(
            _ => Enqueue(() =>
            {
                Volatile.Write(ref _backgroundScheduled, 0);
                if (Volatile.Read(ref _backgroundPending) == 1)
                {
                    RequestBackgroundRedraw();
                }
            }),
            TaskScheduler.Default);
    }

    // ---------------------------------------------------------------- event triggers

    /// <summary>Starts the workflows of the shown profiles that listen to an event (and whose trigger node accepts it).</summary>
    private void FireEvent(string trigger, Func<WorkflowNode, WorkflowScope, bool>? accept, string? onlyDeviceId = null)
    {
        if (_actionRouter is not ActionRouter router)
        {
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var deviceId in _devicesById.Keys.ToList())
        {
            if ((onlyDeviceId is not null && !string.Equals(deviceId, onlyDeviceId, StringComparison.OrdinalIgnoreCase)) ||
                GetActiveProfile(deviceId) is not { } profile)
            {
                continue;
            }

            foreach (var binding in profile.Bindings)
            {
                if (binding.ActionKind != ProfileActionKind.Workflow || !WorkflowEngine.TriggersOf(binding.Workflow).Contains(trigger))
                {
                    continue;
                }

                var throttleKey = $"{deviceId}|{binding.ControlId}|{trigger}";
                if (!_eventThrottle.Allow(throttleKey, now, out var justPaused))
                {
                    if (justPaused)
                    {
                        Log("Warning", $"The workflow on '{binding.ControlId}' keeps starting itself ({WorkflowTriggers.Describe(trigger).ToLowerInvariant()}); its event trigger is paused for {WorkflowEventThrottle.Pause.TotalSeconds:0} seconds.");
                    }

                    continue;
                }

                var scope = new WorkflowScope(profile.Id, deviceId, binding.ControlId);
                if (router.Workflows.Fire(profile, binding, trigger, new DeviceInputEvent(deviceId, binding.ControlId, InputCapabilities.Press, 1), _actionHost, accept is null ? null : node => accept(node, scope)))
                {
                    MarkControlDirty(deviceId, binding.ControlId);
                }
            }
        }
    }

    /// <summary>
    /// Starts the workflows that wait for something outside the layout (a hotkey, a webhook, a device): also those of
    /// layouts that aren't shown, unless the trigger node says otherwise.
    /// </summary>
    /// <param name="before">Called for each node about to start (a webhook stores what was sent).</param>
    /// <returns>How many trigger nodes accept the event, and how many workflows started.</returns>
    private (int Listening, int Started) FireOutsideEvent(string trigger, Func<WorkflowNode, bool> accept, Action<WorkflowNode>? before = null)
    {
        if (_actionRouter is not ActionRouter router)
        {
            return (0, 0);
        }

        var (listening, started) = (0, 0);
        var now = DateTime.UtcNow;
        foreach (var profile in _profilesSnapshot)
        {
            if (!_devicesById.ContainsKey(profile.DeviceId))
            {
                continue;
            }

            var shown = GetActiveProfile(profile.DeviceId) is { } active && string.Equals(active.Id, profile.Id, StringComparison.OrdinalIgnoreCase);
            foreach (var binding in profile.Bindings.Where(static binding => binding.ActionKind == ProfileActionKind.Workflow))
            {
                var nodes = WorkflowEvents.TriggerNodes(binding.Workflow, trigger).Where(accept).ToList();
                listening += nodes.Count;
                nodes.RemoveAll(node => !WorkflowEvents.IsActive(node, shown));
                if (nodes.Count == 0)
                {
                    continue;
                }

                if (!_eventThrottle.Allow($"{profile.Id}|{profile.DeviceId}|{binding.ControlId}|{trigger}", now, out var justPaused))
                {
                    if (justPaused)
                    {
                        Log("Warning", $"The workflow on '{binding.ControlId}' of '{profile.Name}' starts too often ({WorkflowTriggers.Describe(trigger).ToLowerInvariant()}); this trigger is paused for {WorkflowEventThrottle.Pause.TotalSeconds:0} seconds.");
                    }

                    continue;
                }

                foreach (var node in nodes)
                {
                    before?.Invoke(node);
                }

                var ids = nodes.Select(static node => node.Id).ToHashSet(StringComparer.Ordinal);
                if (router.Workflows.Fire(profile, binding, trigger, new DeviceInputEvent(profile.DeviceId, binding.ControlId, InputCapabilities.Press, 1), _actionHost, node => ids.Contains(node.Id)))
                {
                    started++;
                    MarkControlDirty(profile.DeviceId, binding.ControlId);
                }
            }
        }

        return (listening, started);
    }

    // ---------------------------------------------------------------- hotkeys and webhooks

    private volatile string[] _workflowHotkeys = [];

    public event Action? WorkflowHotkeysChanged;

    public IReadOnlyList<string> WorkflowHotkeys => _workflowHotkeys;

    /// <summary>Works out which key combinations the workflows wait for (the profiles or what is shown changed).</summary>
    private void UpdateHotkeys()
    {
        var hotkeys = _profilesSnapshot
            .Where(profile => _devicesById.ContainsKey(profile.DeviceId))
            .SelectMany(profile =>
            {
                var shown = _activeProfilesByDeviceId.TryGetValue(profile.DeviceId, out var active) && string.Equals(active, profile.Id, StringComparison.OrdinalIgnoreCase);
                return profile.Bindings
                    .Where(static binding => binding.ActionKind == ProfileActionKind.Workflow)
                    .SelectMany(static binding => WorkflowEvents.TriggerNodes(binding.Workflow, WorkflowTriggers.Hotkey))
                    .Where(node => WorkflowEvents.IsActive(node, shown))
                    .Select(static node => node.EffectiveSettings.Get(WorkflowKeys.Hotkey).Trim());
            })
            .Where(static keys => keys.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (hotkeys.SequenceEqual(_workflowHotkeys))
        {
            return;
        }

        _workflowHotkeys = hotkeys;
        SafeInvoke(() => WorkflowHotkeysChanged?.Invoke());
    }

    public void FireHotkey(string keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        Enqueue(() => FireOutsideEvent(WorkflowTriggers.Hotkey, node => WorkflowEvents.MatchesHotkey(node, keys.Trim())));
    }

    public Task<(int Listening, int Started)> FireWebhookAsync(string name, string text)
    {
        ArgumentNullException.ThrowIfNull(name);
        return AskWorkerAsync(() => FireOutsideEvent(WorkflowTriggers.Webhook, node => WorkflowEvents.MatchesHook(node, name), node =>
        {
            if (node.EffectiveSettings.Get(WorkflowKeys.StoreIn).Trim() is { Length: > 0 } variable)
            {
                _variableStore.Publish(VariableKeys.UserVariable(variable), text ?? string.Empty);
            }
        }), (0, 0));
    }

    public Task<IReadOnlyDictionary<string, string>> GetShownLayoutsAsync() => AskWorkerAsync<IReadOnlyDictionary<string, string>>(
        () => _devicesById.Keys
            .Select(deviceId => (deviceId, Profile: GetActiveProfile(deviceId)))
            .Where(static pair => pair.Profile is not null)
            .ToDictionary(static pair => pair.deviceId, static pair => pair.Profile!.Id, StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, string>());

    public Task<ControlFrame?> GetFrameAsync(string deviceId, string controlId) => AskWorkerAsync<ControlFrame?>(
        () =>
        {
            var control = _devicesById.GetValueOrDefault(deviceId)?.Device.Controls.FirstOrDefault(candidate => string.Equals(candidate.Id, controlId, StringComparison.OrdinalIgnoreCase));
            return control is not null && _lastFrames.TryGetValue((_devicesById[deviceId].Device.Id, control.Id), out var pixels)
                ? new ControlFrame(deviceId, control.Id, control.RenderWidth, control.RenderHeight, [.. pixels])
                : null;
        },
        null);

    /// <summary>Reads something the worker owns; <paramref name="stopped"/> when the host has stopped.</summary>
    private Task<T> AskWorkerAsync<T>(Func<T> read, T stopped)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_work.Writer.TryWrite(() =>
            {
                try
                {
                    result.TrySetResult(read());
                }
                catch (Exception ex)
                {
                    result.TrySetException(ex);
                }

                return ValueTask.CompletedTask;
            }))
        {
            result.TrySetResult(stopped);
        }

        return result.Task;
    }

    // ---------------------------------------------------------------- devices that come and go

    /// <summary>The listed devices that were connected at the last look, with their names (worker).</summary>
    private readonly Dictionary<string, string> _connectedDevices = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts the workflows that wait for a device to connect or disconnect (once the device plugins are up).</summary>
    private void FireDeviceEvents()
    {
        if (!_pluginsInitialized)
        {
            return;
        }

        var connected = _devicesById.Values.Where(static entry => entry.Device.IsConnected).ToDictionary(static entry => entry.Device.Id, static entry => entry.Device.Name, StringComparer.OrdinalIgnoreCase);
        var gone = _connectedDevices.Where(pair => !connected.ContainsKey(pair.Key)).ToList();
        var came = connected.Where(pair => !_connectedDevices.ContainsKey(pair.Key)).ToList();
        _connectedDevices.Clear();
        foreach (var (id, name) in connected)
        {
            _connectedDevices[id] = name;
        }

        foreach (var (id, name) in gone)
        {
            FireOutsideEvent(WorkflowTriggers.DeviceDisconnected, node => WorkflowEvents.MatchesDevice(node, id, name));
        }

        foreach (var (id, name) in came)
        {
            FireOutsideEvent(WorkflowTriggers.DeviceConnected, node => WorkflowEvents.MatchesDevice(node, id, name));
        }
    }

    /// <summary>A user variable or the app in front changed: start the workflows that wait for it.</summary>
    private void OnEventVariable(string key, string value)
    {
        if (_eventValues.TryGetValue(key, out var before) && before == value)
        {
            return;
        }

        _eventValues[key] = value;
        if (key == VariableKeys.ForegroundApp)
        {
            FireEvent(WorkflowTriggers.AppInFront, (node, _) => WorkflowEvents.MatchesApp(node, value));
        }
        else
        {
            FireEvent(WorkflowTriggers.VariableChanged, (node, scope) => WorkflowEvents.MatchesVariable(node, key, value, scope));
        }
    }

    /// <summary>
    /// Starts every timer trigger that is due (a timer counts from when its profile was shown) and sets
    /// <see cref="_nextTimer"/> for the next one. Runs again when the profiles or devices change; without a timer trigger nothing wakes.
    /// </summary>
    private void TickTimers()
    {
        if (_nextTimer is null || _actionRouter is not ActionRouter router)
        {
            return;
        }

        var now = TimerClock.GetUtcNow();
        TimeSpan? next = null;
        void Due(TimeSpan delay) => next = next is { } earlier && earlier <= delay ? earlier : delay;

        foreach (var deviceId in _devicesById.Keys.ToList())
        {
            if (GetActiveProfile(deviceId) is not { } profile)
            {
                continue;
            }

            foreach (var binding in profile.Bindings)
            {
                if (binding.ActionKind != ProfileActionKind.Workflow || binding.Workflow is not { } workflow)
                {
                    continue;
                }

                foreach (var node in workflow.Nodes.Where(static node => node.Kind == WorkflowNodeKinds.Trigger &&
                             node.EffectiveSettings.Get(WorkflowKeys.On, WorkflowTriggers.Down) == WorkflowTriggers.Timer))
                {
                    var key = (deviceId, binding.ControlId, node.Id);
                    var every = WorkflowEvents.EveryOf(node);
                    if (!_timerLastStart.TryGetValue(key, out var last))
                    {
                        _timerLastStart[key] = now;
                        Due(every);
                        continue;
                    }

                    if (now - last < every)
                    {
                        Due(last + every - now);
                        continue;
                    }

                    _timerLastStart[key] = now;
                    Due(every);
                    if (router.Workflows.Fire(profile, binding, WorkflowTriggers.Timer, new DeviceInputEvent(deviceId, binding.ControlId, InputCapabilities.Press, 1), _actionHost, candidate => candidate.Id == node.Id))
                    {
                        MarkControlDirty(deviceId, binding.ControlId);
                    }
                }
            }
        }

        _nextTimer.Change(next is { } delay ? TimeSpan.FromTicks(Math.Max(0, delay.Ticks)) : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>What the timer triggers go by (tests).</summary>
    internal TimeProvider TimerClock { get; init; } = TimeProvider.System;

    private void StartTimers()
    {
        _nextTimer = TimerClock.CreateTimer(_ => Enqueue(TickTimers), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        TickTimers();
    }

    private void ActivateProfileByIdOrName(string deviceId, string profileIdOrName)
    {
        // By name only profiles (not their pages or folders, which may share a name).
        var profile = _profilesById.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.Id, profileIdOrName, StringComparison.OrdinalIgnoreCase))
            ?? _profilesById.Values.FirstOrDefault(candidate =>
                candidate.IsRoot &&
                string.Equals(candidate.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.Name.Trim(), profileIdOrName.Trim(), StringComparison.OrdinalIgnoreCase));

        if (profile is null)
        {
            Log("Warning", $"No profile '{profileIdOrName}' for device '{deviceId}'.");
            return;
        }

        ActivateProfile(profile.Id);
    }

    private void ActivateRelativeProfile(string deviceId, int offset)
    {
        // Same order the UI shows: the order the profiles were given in. Pages and folders belong
        // to their profile and aren't stepped through here.
        var profiles = _profilesSnapshot.Where(profile => profile.IsRoot && string.Equals(profile.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (profiles.Count < 2)
        {
            return;
        }

        var current = GetActiveProfile(deviceId) is { } active ? RootOf(active) : null;
        var index = current is null ? 0 : profiles.FindIndex(profile => profile.Id == current.Id);
        var next = ((index + offset) % profiles.Count + profiles.Count) % profiles.Count;
        ActivateProfile(profiles[next].Id);
    }

    // ---------------------------------------------------------------- pages and folders

    /// <summary>The profile a page or folder belongs to (a profile is its own).</summary>
    private DeviceProfile RootOf(DeviceProfile layout)
    {
        var current = layout;
        for (var depth = 0; depth < 64 && !current.IsRoot && current.ParentId is { } parentId && _profilesById.TryGetValue(parentId, out var parent); depth++)
        {
            current = parent;
        }

        return current;
    }

    /// <summary>The page a layout is on: itself for a page or profile, else the page its folders hang from.</summary>
    private DeviceProfile PageOf(DeviceProfile layout)
    {
        var current = layout;
        for (var depth = 0; depth < 64 && current.Kind == ProfileKinds.Folder && current.ParentId is { } parentId && _profilesById.TryGetValue(parentId, out var parent); depth++)
        {
            current = parent;
        }

        return current;
    }

    /// <summary>A profile's pages in order: the profile itself, then its pages in the order they were given.</summary>
    private List<DeviceProfile> PagesOf(DeviceProfile root) =>
        [root, .. _profilesSnapshot.Where(profile => profile.Kind == ProfileKinds.Page && string.Equals(profile.ParentId, root.Id, StringComparison.OrdinalIgnoreCase))];

    private void ActivateRelativePage(string deviceId, int offset)
    {
        if (GetActiveProfile(deviceId) is not { } active)
        {
            return;
        }

        var pages = PagesOf(RootOf(active));
        if (pages.Count < 2)
        {
            return;
        }

        var index = Math.Max(0, pages.FindIndex(page => page.Id == PageOf(active).Id));
        ActivateProfile(pages[((index + offset) % pages.Count + pages.Count) % pages.Count].Id);
    }

    private void ActivatePageNumber(string deviceId, int number)
    {
        if (GetActiveProfile(deviceId) is { } active && PagesOf(RootOf(active)) is { } pages && number >= 1 && number <= pages.Count)
        {
            ActivateProfile(pages[number - 1].Id);
        }
    }

    private void OpenFolder(string deviceId, string folderId)
    {
        if (_profilesById.TryGetValue(folderId, out var folder) &&
            folder.Kind == ProfileKinds.Folder &&
            string.Equals(folder.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            ActivateProfile(folder.Id);
        }
        else
        {
            Log("Warning", $"The folder '{folderId}' doesn't exist (anymore).");
        }
    }

    private void CloseFolder(string deviceId)
    {
        if (GetActiveProfile(deviceId) is { Kind: ProfileKinds.Folder, ParentId: { } parentId } && _profilesById.ContainsKey(parentId))
        {
            ActivateProfile(parentId);
        }
    }

    /// <summary>Profiles or the active profile changed: draws the devices again (only <paramref name="onlyDeviceId"/> when a single device switched).</summary>
    private void OnActiveProfilesChanged(string? onlyDeviceId = null)
    {
        foreach (var deviceId in _devicesById.Keys)
        {
            if (onlyDeviceId is not null && !string.Equals(deviceId, onlyDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var profile = GetActiveProfile(deviceId);
            if (profile is not null)
            {
                PublishAppearanceState(profile);
            }

            _dirty.MarkDevice(deviceId);
            ApplyIdleLights(deviceId);
        }
    }

    private DeviceProfile? GetActiveProfile(string deviceId)
    {
        if (_activeProfilesByDeviceId.TryGetValue(deviceId, out var profileId) &&
            _profilesById.TryGetValue(profileId, out var activeProfile))
        {
            return activeProfile;
        }

        var fallback = _profilesSnapshot.FirstOrDefault(profile =>
                profile.IsRoot && string.Equals(profile.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            ?? _profilesById.Values.FirstOrDefault(profile => string.Equals(profile.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        if (fallback is not null)
        {
            _activeProfilesByDeviceId[deviceId] = fallback.Id;
        }

        return fallback;
    }

    private void OnPluginDevicesChanged(object? sender, EventArgs e) => Enqueue(() => RefreshDevices(raiseEvent: true));

    private void RefreshDevices(bool raiseEvent)
    {
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<DeviceRosterEntry>();
        var changed = false;

        foreach (var plugin in _devicePlugins)
        {
            foreach (var device in plugin.Devices)
            {
                if (!reported.Add(device.Id))
                {
                    Log("Warning", $"Device id '{device.Id}' is reported by more than one plugin; ignoring the one from '{plugin.Name}'.");
                    continue;
                }

                // Only the devices the user has in the list are used; the others wait on the Devices page.
                var listing = _roster?.Decide(device.Id, device.IsConnected) ?? DeviceListing.Listed;
                entries.Add(new DeviceRosterEntry(device.Id, device.Name, plugin.Name, device.IsConnected, listing));
                if (listing != DeviceListing.Listed)
                {
                    RestoreBacklight(device.Id, plugin);
                }

                ReleaseUnlisted(plugin, device.Id, listing != DeviceListing.Listed);
                if (listing != DeviceListing.Listed)
                {
                    continue;
                }

                seen.Add(device.Id);

                if (_devicesById.TryGetValue(device.Id, out var existing) && existing.Device == device)
                {
                    continue;
                }

                changed = true;
                _devicesById[device.Id] = new DeviceEntry(device, plugin);
                ForgetFrames(device.Id);
                PublishHardwareIds(device);
                if (existing?.Device.IsConnected != device.IsConnected)
                {
                    NoteUse(device.Id);
                }

                if (_pluginsInitialized && device.IsConnected)
                {
                    _dirty.MarkDevice(device.Id);
                    ApplyIdleLights(device.Id);
                    ApplyBacklight(device.Id);
                    BlankAgainIfAsleep(device.Id);
                }
            }
        }

        // The editor needs a device: when everything the plugins report waits or is ignored, the first one (a plugged-in one first) is listed.
        if (_roster is not null && entries.Count > 0 && entries.All(static entry => entry.Listing != DeviceListing.Listed))
        {
            var pick = entries.FirstOrDefault(static entry => entry.IsConnected) ?? entries[0];
            Log("Information", $"DeckHost keeps at least one device in the list: '{pick.Name}' was added.");
            _roster.Add(pick.Id);
            RefreshDevices(raiseEvent);
            return;
        }

        foreach (var removed in _devicesById.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            changed = true;
            _devicesById.Remove(removed);
            _asleep.Remove(removed);
            _dimmed.Remove(removed);
            _backlights.Remove(removed);
            _lastUse.Remove(removed);
            ForgetFrames(removed);
        }

        var rosterChanged = !_rosterEntries.SequenceEqual(entries);
        _rosterEntries = [.. entries];
        if (rosterChanged && raiseEvent)
        {
            SafeInvoke(() => _rosterChanged?.Invoke());
        }

        if (!changed && _devicesSnapshot.Length == _devicesById.Count)
        {
            return;
        }

        _devicesSnapshot = [.. _devicesById.Values.Select(static entry => entry.Device)];
        TickTimers();
        if (raiseEvent)
        {
            SafeInvoke(() => DevicesChanged?.Invoke());
        }

        UpdateHotkeys();
        FireDeviceEvents();
    }

    /// <summary>A device that isn't in the list is let go, so other apps can use it (plugins with <see cref="IDeviceRelease"/>).</summary>
    private void ReleaseUnlisted(IDevicePlugin plugin, string deviceId, bool release)
    {
        if (plugin is not IDeviceRelease releasable || (_released.TryGetValue(deviceId, out var was) ? was == release : !release))
        {
            return;
        }

        _released[deviceId] = release;
        try
        {
            releasable.SetDeviceReleased(deviceId, release);
        }
        catch (Exception ex)
        {
            Log("Warning", $"'{plugin.Name}' could not {(release ? "let go of" : "take back")} {deviceId}: {ex.Message}");
        }
    }

    public event Action? RosterChanged
    {
        add => _rosterChanged += value;
        remove => _rosterChanged -= value;
    }

    public IReadOnlyList<DeviceRosterEntry> DeviceRoster() => _rosterEntries;

    public bool AutoAddDevices => _roster?.AutoAdd ?? true;

    public void SetAutoAddDevices(bool enabled)
    {
        if (_roster is { } roster)
        {
            roster.AutoAdd = enabled;
        }
    }

    public void AddDevice(string deviceId) => Enqueue(() =>
    {
        _roster?.Add(deviceId);
        RefreshDevices(raiseEvent: true);
    });

    public void RemoveDevice(string deviceId) => Enqueue(() =>
    {
        if (_rosterEntries.Count(static entry => entry.Listing == DeviceListing.Listed) <= 1 &&
            _rosterEntries.Any(entry => entry.Listing == DeviceListing.Listed && string.Equals(entry.Id, deviceId, StringComparison.OrdinalIgnoreCase)))
        {
            Log("Information", "The last device in the list can't be removed: DeckHost always keeps one.");
            return;
        }

        _roster?.Remove(deviceId, IsPluggedIn(deviceId));
        RefreshDevices(raiseEvent: true);
    });

    public void IgnoreDevice(string deviceId) => Enqueue(() =>
    {
        _roster?.Ignore(deviceId, IsPluggedIn(deviceId));
        RefreshDevices(raiseEvent: true);
    });

    private bool IsPluggedIn(string deviceId) =>
        _rosterEntries.FirstOrDefault(entry => string.Equals(entry.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.IsConnected == true;

    /// <summary>Forgets everything sent to the device's screen, so all of it is sent again.</summary>
    private void ForgetFrames(string deviceId)
    {
        _lastBackdrops.Remove(deviceId);
        foreach (var key in _lightsShown.Keys.Where(key => string.Equals(key.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _lightsShown.Remove(key);
        }

        ForgetControlFrames(deviceId);
    }

    private void ForgetControlFrames(string deviceId)
    {
        foreach (var key in _lastFrames.Keys.Where(key => string.Equals(key.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _lastFrames.Remove(key);
        }
    }

    // ---------------------------------------------------------------- linked displays

    private static ControlBinding? FindBinding(DeviceProfile? profile, string controlId) =>
        profile?.Bindings.FirstOrDefault(candidate => string.Equals(candidate.ControlId, controlId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The binding of a control that shows itself on <paramref name="display"/> (a knob on the
    /// touch zone above it), or null when the display is only its own.
    /// </summary>
    private LinkedBinding? FindLinkedBinding(DeviceDefinition device, DeviceProfile? profile, PhysicalControl display)
    {
        if (profile is null)
        {
            return null;
        }

        foreach (var control in device.Controls)
        {
            if (string.Equals(control.DisplayControlId, display.Id, StringComparison.OrdinalIgnoreCase) &&
                FindBinding(profile, control.Id) is { Appearance.ShowOnLinkedDisplay: true } found)
            {
                var binding = WorkflowDisplay.ForDrawing(found);
                var above = control.Bounds.Y + (control.Bounds.Height / 2) < display.Bounds.Y + (display.Bounds.Height / 2);
                return new LinkedBinding(control.Id, binding, _actionRouter.FindAction(binding.Action), StripAtTop: above);
            }
        }

        return null;
    }

    /// <summary>
    /// The control a tap really belongs to: when the tapped display has nothing of its own (see
    /// <see cref="ControlRenderer.HasOwnContent"/>) and shows a linked control's action instead,
    /// that control. Null for every other input.
    /// </summary>
    private string? FindTapTarget(DeviceProfile profile, DeviceInputEvent inputEvent)
    {
        if (inputEvent.EventType != InputCapabilities.Press ||
            !_devicesById.TryGetValue(inputEvent.DeviceId, out var entry) ||
            entry.Device.FindControl(inputEvent.ControlId) is not { HasImageOutput: true } display)
        {
            return null;
        }

        var own = FindBinding(profile, display.Id);
        if (ControlRenderer.HasOwnContent(own, own is null ? null : _actionRouter.FindAction(own.Action)))
        {
            return null;
        }

        return FindLinkedBinding(entry.Device, profile, display)?.ControlId;
    }

    // ---------------------------------------------------------------- rendering

    /// <summary>
    /// Tells actions when they become visible or hidden (Stream Deck willAppear / willDisappear):
    /// compares the bindings of every device's active profile with the previous batch.
    /// </summary>
    private void UpdateAppearances()
    {
        var visible = new Dictionary<string, (IDeckAction Action, ActionContext Context)>(StringComparer.Ordinal);
        foreach (var deviceId in _devicesById.Keys)
        {
            if (GetActiveProfile(deviceId) is not { } profile)
            {
                continue;
            }

            foreach (var binding in profile.Bindings)
            {
                var references = binding.ActionKind != ProfileActionKind.Single
                    ? binding.StepActions
                    : [binding.Action];
                var index = 0;
                foreach (var reference in references)
                {
                    if (_actionRouter.FindAction(reference) is { } action)
                    {
                        var key = $"{deviceId}|{profile.Id}|{binding.ControlId}|{index}|{reference.PluginId}:{reference.ActionId}|{reference.Settings?.GetHashCode()}";
                        visible[key] = (action, new ActionContext(deviceId, binding.ControlId, _variableStore)
                        {
                            Settings = reference.EffectiveSettings,
                            Host = _actionHost,
                            ProfileId = profile.Id,
                        });
                    }

                    index++;
                }
            }
        }

        foreach (var (key, (action, context)) in _appeared)
        {
            if (!visible.ContainsKey(key))
            {
                _hiddenPlacesChanged = true;
                // Another layout is shown and this one still exists: the action may keep running for the way back.
                if (action is Plugins.IStaysAliveWhenHidden hideable
                    && _profilesById.ContainsKey(context.ProfileId)
                    && GetActiveProfile(context.DeviceId) is { } shown
                    && !string.Equals(shown.Id, context.ProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    SafeInvoke(() => hideable.OnLayoutHidden(context));
                }
                else
                {
                    SafeInvoke(() => action.OnDisappear(context));
                }
            }
        }

        foreach (var (key, (action, context)) in visible)
        {
            if (!_appeared.ContainsKey(key))
            {
                _hiddenPlacesChanged = true;
                SafeInvoke(() => action.OnAppear(context));
            }
        }

        _appeared = visible;
        if (_hiddenPlacesChanged)
        {
            _hiddenPlacesChanged = false;
            ReportHiddenPlaces();
        }
    }

    /// <summary>Tells the actions that can get ready in the background where they are in layouts that aren't shown.</summary>
    private void ReportHiddenPlaces()
    {
        var places = new Dictionary<Plugins.IStaysAliveWhenHidden, List<ActionContext>>();
        foreach (var profile in _profilesSnapshot)
        {
            if (!_devicesById.ContainsKey(profile.DeviceId)
                || string.Equals(GetActiveProfile(profile.DeviceId)?.Id, profile.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var binding in profile.Bindings)
            {
                foreach (var reference in binding.ActionKind != ProfileActionKind.Single ? binding.StepActions : [binding.Action])
                {
                    if (_actionRouter.FindAction(reference) is Plugins.IStaysAliveWhenHidden action)
                    {
                        if (!places.TryGetValue(action, out var list))
                        {
                            places[action] = list = [];
                        }

                        list.Add(new ActionContext(profile.DeviceId, binding.ControlId, _variableStore)
                        {
                            Settings = reference.EffectiveSettings,
                            Host = _actionHost,
                            ProfileId = profile.Id,
                        });
                    }
                }
            }
        }

        foreach (var action in _withHiddenPlaces.Union(places.Keys).ToList())
        {
            SafeInvoke(() => action.OnHiddenPlacesChanged(places.GetValueOrDefault(action) ?? []));
        }

        _withHiddenPlaces = [.. places.Keys];
    }

    private void RenderDirtyDevices()
    {
        if (!_pluginsInitialized || _dirty.IsEmpty)
        {
            return;
        }

        UpdateAppearances();

        // A variable an action's Render publishes must not mark what is being drawn (that would draw forever).
        Volatile.Write(ref _renderingThreadId, Environment.CurrentManagedThreadId);
        try
        {
            foreach (var (deviceId, controls) in _dirty.Drain())
            {
                RenderDevice(deviceId, controls);
            }
        }
        finally
        {
            Volatile.Write(ref _renderingThreadId, 0);
        }
    }

    // ---------------------------------------------------------------- what to draw again

    /// <summary>One that <see cref="Variables"/> lists.</summary>
    private static bool IsListedVariable(string key) => key.StartsWith("system.", StringComparison.Ordinal) || key.StartsWith("vars.", StringComparison.Ordinal);

    private static bool IsControlVariable(string key) => key.StartsWith("devices.", StringComparison.Ordinal);

    /// <summary>A variable changed on any thread: the worker marks what shows it (one drain at a time).</summary>
    private void QueueChangedKey(string key)
    {
        if (Environment.CurrentManagedThreadId == Volatile.Read(ref _renderingThreadId))
        {
            return;
        }

        _changedKeys.Enqueue(key);
        if (Interlocked.Exchange(ref _changedKeysScheduled, 1) == 0)
        {
            Enqueue(DrainChangedKeys);
        }
    }

    private void DrainChangedKeys()
    {
        Volatile.Write(ref _changedKeysScheduled, 0);
        var devices = _devicesById.Values.Select(static entry => entry.Device).ToList();
        while (_changedKeys.TryDequeue(out var key))
        {
            if (key.StartsWith("vars.control|", StringComparison.Ordinal))
            {
                // vars.control|device|control|name: the control that owns it.
                var parts = key.Split('|', 4);
                if (parts.Length == 4)
                {
                    MarkControlDirty(parts[1], parts[2]);
                }
            }
            else if (key.StartsWith("vars.", StringComparison.Ordinal))
            {
                // A user or profile variable can be shown anywhere.
                _dirty.MarkDevices(_devicesById.Keys);
            }
            else
            {
                foreach (var (deviceId, controlId) in ControlsOfKey(key, devices))
                {
                    MarkControlDirty(deviceId, controlId);
                }
            }
        }
    }

    /// <summary>The controls whose own variable this is (<c>devices.{device}.{control}.…</c>). Ids contain dots, so the key is matched against the known ones.</summary>
    internal static IEnumerable<(string DeviceId, string ControlId)> ControlsOfKey(string key, IEnumerable<DeviceDefinition> devices)
    {
        foreach (var device in devices)
        {
            if (!key.StartsWith(VariableKeys.Device(device.Id), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var control in device.Controls)
            {
                if (key.StartsWith(VariableKeys.Control(device.Id, control.Id), StringComparison.OrdinalIgnoreCase))
                {
                    yield return (device.Id, control.Id);
                }
            }
        }
    }

    /// <summary>The images that show a control: its own, and the display it is linked to (a knob on the touch strip).</summary>
    internal static IEnumerable<string> ImageTargetsOf(DeviceDefinition device, string controlId)
    {
        var control = device.Controls.FirstOrDefault(candidate => string.Equals(candidate.Id, controlId, StringComparison.OrdinalIgnoreCase));
        if (control is null)
        {
            yield break;
        }

        if (control.HasImageOutput)
        {
            yield return control.Id;
        }

        if (control.DisplayControlId is { Length: > 0 } display)
        {
            yield return display;
        }
    }

    /// <summary>Marks one control (and the display it is shown on) to be drawn again.</summary>
    private void MarkControlDirty(string deviceId, string controlId)
    {
        if (!_devicesById.TryGetValue(deviceId, out var entry))
        {
            return;
        }

        foreach (var target in ImageTargetsOf(entry.Device, controlId))
        {
            _dirty.MarkControl(deviceId, target);
        }
    }

    /// <summary>Draws a device's controls: all of them (<paramref name="only"/> null) or just those marked.</summary>
    private void RenderDevice(string deviceId, IReadOnlySet<string>? only)
    {
        if (!_devicesById.TryGetValue(deviceId, out var entry))
        {
            return;
        }

        // Rendered even while the device is unplugged: the editor shows the same frames as a preview.
        // The same goes for a device that sleeps: its own screen stays black.
        var connected = entry.Device.IsConnected && !_pausedDevices.Contains(deviceId) && !_asleep.Contains(deviceId);
        var profile = ShownProfile(deviceId);
        var layoutBounds = ControlRenderer.LayoutBounds(entry.Device);
        var clock = _clock.Elapsed;
        var pushed = 0;

        if (connected && PushBackdrop(deviceId, entry, profile))
        {
            // The device may have drawn the backdrop over every image: all of them go out again.
            only = null;
        }

        // The background is worked out once for a whole-device draw; a single control reuses it so no key
        // shows a newer background than its neighbours before the next whole-device draw.
        if (only is null || !_drawnBackgrounds.TryGetValue(deviceId, out var background))
        {
            background = profile?.Background is null ? [] : BackgroundLayers.Resolve(profile.Background, _variableStore);
            _drawnBackgrounds[deviceId] = background;
        }

        foreach (var control in entry.Device.Controls)
        {
            if (!control.HasImageOutput || (only is not null && !only.Contains(control.Id)))
            {
                continue;
            }

            var binding = FindBinding(profile, control.Id) is { } found ? WorkflowDisplay.ForDrawing(found) : null;
            var action = binding is null ? null : _actionRouter.FindAction(binding.Action);
            var linked = FindLinkedBinding(entry.Device, profile, control);
            var renderer = GetRenderer(control.RenderWidth, control.RenderHeight);

            ReadOnlySpan<byte> pixels;
            try
            {
                pixels = renderer.Render(canvas =>
                {
                    var context = new SkiaRenderContext(canvas, renderer.Width, renderer.Height, deviceId, control.Id, _variableStore, _drawingResources, binding?.Action.EffectiveSettings, clock, profile?.Id ?? string.Empty);
                    ControlRenderer.Draw(context, binding, action, background, layoutBounds, control.Bounds, linked);
                });
            }
            catch (Exception ex)
            {
                Log("Error", $"Failed to render '{deviceId}/{control.Id}': {ex.Message}");
                continue;
            }

            Count(deviceId, static statistics => statistics with { FramesRendered = statistics.FramesRendered + 1 });
            var key = (deviceId, control.Id);
            if (_lastFrames.TryGetValue(key, out var lastFrame) && pixels.SequenceEqual(lastFrame))
            {
                continue;
            }

            if (connected)
            {
                if (!entry.Plugin.Output.TryPushImage(deviceId, control.Id, pixels, renderer.Width, renderer.Height, out var error))
                {
                    _lastFrames.Remove(key);
                    Log("Warning", $"Could not update '{deviceId}/{control.Id}': {error}");
                    Count(deviceId, statistics => statistics with { FrameFailures = statistics.FrameFailures + 1, LastError = error, LastErrorTime = DateTimeOffset.Now });
                    RaiseFrame(deviceId, control.Id, renderer.Width, renderer.Height, pixels);
                    continue;
                }

                pushed++;
                Count(deviceId, static statistics => statistics with { FramesSent = statistics.FramesSent + 1 });
            }

            if (lastFrame is null || lastFrame.Length != pixels.Length)
            {
                lastFrame = new byte[pixels.Length];
                _lastFrames[key] = lastFrame;
            }

            pixels.CopyTo(lastFrame);
            RaiseFrame(deviceId, control.Id, renderer.Width, renderer.Height, pixels);
        }

        if (pushed > 0)
        {
            Log("Debug", $"Pushed {pushed} changed control image(s) to '{deviceId}'.");
        }
    }

    /// <summary>
    /// Fills the screen around the control images with the profile's background color. Without
    /// it a device that stores a picture of its own (the N4 Pro's idle screen) keeps showing that
    /// picture between the keys, whatever the profile is. True when it was sent (every image has to follow).
    /// </summary>
    private bool PushBackdrop(string deviceId, DeviceEntry entry, DeviceProfile? profile)
    {
        if (entry.Plugin.Output is not IDeviceBackdropOutput output)
        {
            return false;
        }

        var color = ProfileBackdrop.GetColor(profile?.Background);
        if (_lastBackdrops.TryGetValue(deviceId, out var last) && last == color)
        {
            return false;
        }

        // Remembered even when it fails, so a device that can't do this isn't asked on every frame.
        _lastBackdrops[deviceId] = color;
        if (!output.TrySetBackdrop(deviceId, color.Red, color.Green, color.Blue, out var error))
        {
            Log("Warning", $"Could not set the background of '{deviceId}': {error}");
            return false;
        }

        // The device may have drawn it over the control images: send those again.
        ForgetControlFrames(deviceId);
        return true;
    }

    private void RaiseFrame(string deviceId, string controlId, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (ControlFrameRendered is { } handler)
        {
            var frame = new ControlFrame(deviceId, controlId, width, height, pixels.ToArray());
            SafeInvoke(() => handler(frame));
        }
    }

    private SurfaceRenderer GetRenderer(int width, int height)
    {
        if (!_renderers.TryGetValue((width, height), out var renderer))
        {
            renderer = new SurfaceRenderer(width, height);
            _renderers[(width, height)] = renderer;
        }

        return renderer;
    }

    // ---------------------------------------------------------------- lights

    private void HandleLightFeedback(DeviceProfile profile, string controlId)
    {
        var binding = profile.Bindings.FirstOrDefault(candidate =>
            string.Equals(candidate.ControlId, controlId, StringComparison.OrdinalIgnoreCase));
        var feedback = binding?.Appearance.RgbFeedback;
        if (feedback is null || !TryGetLightControl(profile.DeviceId, controlId, out _))
        {
            return;
        }

        var key = (profile.DeviceId, controlId);
        var version = _lightVersions.GetValueOrDefault(key) + 1;
        _lightVersions[key] = version;

        // The active color holds the light: an idle effect waits until it's over.
        _lightHeldUntil[key] = feedback.ActiveDuration <= 0 ? long.MaxValue : _clock.ElapsedMilliseconds + feedback.ActiveDuration;
        ShowLights(profile.DeviceId, [(controlId, feedback.GetActiveRgb())]);

        if (feedback.ActiveDuration <= 0)
        {
            return;
        }

        // Pulse: blink active/idle a few times within the active duration, then back to the idle light.
        var steps = feedback.PulseOnActive ? 4 : 1;
        var stepDuration = Math.Max(30, feedback.ActiveDuration / steps);
        for (var step = 1; step <= steps; step++)
        {
            var last = step == steps;
            var blinkOff = !last && step % 2 == 1;
            _ = Task.Delay(stepDuration * step).ContinueWith(
                _ => Enqueue(() =>
                {
                    // A newer press restarted the feedback: let that one finish instead.
                    if (_lightVersions.GetValueOrDefault(key) != version || !TryGetLightControl(key.DeviceId, key.controlId, out var unused))
                    {
                        return;
                    }

                    if (last)
                    {
                        _lightHeldUntil.Remove(key);
                    }

                    var color = last || blinkOff ? IdleLightColor(key.DeviceId, key.controlId) : feedback.GetActiveRgb();
                    ShowLights(key.DeviceId, [(key.controlId, color)]);
                }),
                TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Every LED of the device back to its idle light: the binding's own (Customize → Light), else
    /// the device's default (<see cref="SetDeviceLight"/>), else dark. Also while the device is
    /// unplugged, so the editor shows the lights.
    /// </summary>
    private void ApplyIdleLights(string deviceId)
    {
        if (!_pluginsInitialized || !_devicesById.TryGetValue(deviceId, out var entry))
        {
            return;
        }

        var lights = new List<(string, (byte, byte, byte))>();
        foreach (var control in entry.Device.Controls.Where(static control => control.HasLight))
        {
            var key = (deviceId, control.Id);
            _lightVersions[key] = _lightVersions.GetValueOrDefault(key) + 1;
            _lightHeldUntil.Remove(key);
            lights.Add((control.Id, IdleLightColor(deviceId, control.Id)));
        }

        ShowLights(deviceId, lights);

        // The lights changed (another profile, another effect): the light loop looks again now.
        WakeLights();
    }

    private void WakeLights()
    {
        try
        {
            _lightWake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already woken.
        }
    }

    /// <summary>Moves animated idle lights (breathing, rainbow) on; called on the animation tick.</summary>
    private void AnimateLights()
    {
        if (!_pluginsInitialized)
        {
            return;
        }

        var now = _clock.ElapsedMilliseconds;
        var refreshSteady = now - _lastSteadyLightRefresh >= SteadyLightRefreshMilliseconds;
        if (refreshSteady)
        {
            _lastSteadyLightRefresh = now;
        }

        var animating = false;
        foreach (var (deviceId, entry) in _devicesById)
        {
            if (refreshSteady && _asleep.Contains(deviceId))
            {
                SendDarkLights(deviceId, entry);
            }

            List<(string, (byte, byte, byte))>? lights = null;
            foreach (var control in entry.Device.Controls)
            {
                var key = (deviceId, control.Id);
                if (!control.HasLight)
                {
                    continue;
                }

                var animated = LightEffects.IsAnimated(IdleLightStyle(deviceId, control.Id)?.Effect);
                animating |= animated;
                if (_lightHeldUntil.GetValueOrDefault(key) > now)
                {
                    continue;
                }

                if (!animated)
                {
                    if (!refreshSteady || !entry.Device.IsConnected)
                    {
                        continue;
                    }

                    // Sent again even though it didn't change.
                    _lightsShown.Remove(key);
                }

                (lights ??= []).Add((control.Id, IdleLightColor(deviceId, control.Id)));
            }

            if (lights is not null)
            {
                ShowLights(deviceId, lights);
            }
        }

        _lightsAnimating = animating;
    }

    private LightStyle? IdleLightStyle(string deviceId, string controlId)
    {
        if (_lockScreen is { LightsOff: true })
        {
            return null;
        }

        if (ShownProfile(deviceId)?.Bindings.FirstOrDefault(candidate =>
                string.Equals(candidate.ControlId, controlId, StringComparison.OrdinalIgnoreCase))?.Appearance.RgbFeedback?.IdleStyle is { } own)
        {
            return own;
        }

        // The device's light, or this LED's own part of it (Knob lights → each knob its own effect).
        return _deviceLights.GetValueOrDefault(deviceId) is { } device && _devicesById.TryGetValue(deviceId, out var entry)
            ? device.ForLed(entry.Device.Controls.Where(static control => control.HasLight).ToList()
                .FindIndex(control => string.Equals(control.Id, controlId, StringComparison.OrdinalIgnoreCase)))
            : _deviceLights.GetValueOrDefault(deviceId);
    }

    private (byte R, byte G, byte B) IdleLightColor(string deviceId, string controlId)
    {
        if (IdleLightStyle(deviceId, controlId) is not { } style || !_devicesById.TryGetValue(deviceId, out var entry))
        {
            return (0, 0, 0);
        }

        // The LED's place among the device's lights, for effects that run across them.
        var lights = entry.Device.Controls.Where(static control => control.HasLight).ToList();
        var phase = lights.FindIndex(control => string.Equals(control.Id, controlId, StringComparison.OrdinalIgnoreCase));
        return LightEffectMath.ColorAt(style, _clock.Elapsed, Math.Max(0, phase), lights.Count);
    }

    private bool TryGetLightControl(string deviceId, string controlId, out DeviceEntry entry)
    {
        if (_pluginsInitialized &&
            _devicesById.TryGetValue(deviceId, out entry!) &&
            entry.Device.FindControl(controlId)?.HasLight == true)
        {
            return true;
        }

        entry = null!;
        return false;
    }

    /// <summary>
    /// Shows LED colors: tells the editor (<see cref="LightChanged"/>) and, when the device is
    /// connected, sends the ones that changed, in one go where the device can (<see cref="IDeviceLightBatchOutput"/>).
    /// </summary>
    private void ShowLights(string deviceId, IReadOnlyList<(string ControlId, (byte R, byte G, byte B) Color)> lights)
    {
        if (!_devicesById.TryGetValue(deviceId, out var entry))
        {
            return;
        }

        var changed = new List<LightColor>();
        foreach (var (controlId, color) in lights)
        {
            var key = (deviceId, controlId);
            if (_lightsShown.TryGetValue(key, out var shown) && shown == color)
            {
                continue;
            }

            _lightsShown[key] = color;
            changed.Add(new LightColor(controlId, color.R, color.G, color.B));
            if (LightChanged is { } handler)
            {
                var state = new LightState(deviceId, controlId, color.R, color.G, color.B);
                SafeInvoke(() => handler(state));
            }
        }

        if (!_asleep.Contains(deviceId))
        {
            SendLights(deviceId, entry, changed);
        }
    }

    private void SendLights(string deviceId, DeviceEntry entry, IReadOnlyList<LightColor> changed)
    {
        if (changed.Count == 0 || !entry.Device.IsConnected || _pausedDevices.Contains(deviceId))
        {
            return;
        }

        var backlight = _backlights.GetValueOrDefault(deviceId, 100);
        if (backlight < 100)
        {
            changed = [.. changed.Select(light => light with
            {
                Red = (byte)(light.Red * backlight / 100),
                Green = (byte)(light.Green * backlight / 100),
                Blue = (byte)(light.Blue * backlight / 100),
            })];
        }

        if (entry.Plugin.Output is IDeviceLightBatchOutput batch && changed.Count > 1)
        {
            if (!batch.TrySetLights(deviceId, changed, out var batchError))
            {
                Log("Warning", $"Could not set the lights of '{deviceId}': {batchError}");
                Count(deviceId, statistics => statistics with { LightFailures = statistics.LightFailures + 1, LastError = batchError, LastErrorTime = DateTimeOffset.Now });
            }

            return;
        }

        foreach (var light in changed)
        {
            if (!entry.Plugin.Output.TrySetLight(deviceId, light.ControlId, light.Red, light.Green, light.Blue, out var error))
            {
                Log("Warning", $"Could not set the light of '{deviceId}/{light.ControlId}': {error}");
                Count(deviceId, statistics => statistics with { LightFailures = statistics.LightFailures + 1, LastError = error, LastErrorTime = DateTimeOffset.Now });
            }
        }
    }

    // ---------------------------------------------------------------- sleep when unused

    private IdleBehavior _idle = IdleBehavior.AlwaysOn;

    /// <summary>The devices whose backlight and lights are dimmed because nobody uses them.</summary>
    private readonly HashSet<string> _dimmed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The backlight each device was last given (percent of its own brightness); not listed: 100.</summary>
    private readonly Dictionary<string, int> _backlights = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The devices that sleep: black screen, dark lights. They are still drawn for the editor.</summary>
    private readonly HashSet<string> _asleep = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, DateTimeOffset> _lastUse = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The controls whose press woke their device: the rest of that press does nothing either.</summary>
    private readonly HashSet<(string DeviceId, string ControlId)> _wokenBy = [];

    public void SetIdleBehavior(IdleBehavior behavior) => Enqueue(() =>
    {
        if (_idle != behavior)
        {
            _idle = behavior;
            NoteUseOfEveryDevice();
        }
    });

    public void WakeDevices() => Enqueue(NoteUseOfEveryDevice);

    private void NoteUseOfEveryDevice()
    {
        foreach (var deviceId in _devicesById.Keys)
        {
            NoteUse(deviceId);
        }
    }

    /// <summary>The device is used now. True when that woke it (not when it was only dimmed: its keys could be seen).</summary>
    private bool NoteUse(string deviceId)
    {
        _lastUse[deviceId] = DateTimeOffset.UtcNow;
        var woke = _asleep.Remove(deviceId);
        if (woke)
        {
            Log("Information", $"'{deviceId}' is awake again.");
            ForgetFrames(deviceId);
            _dirty.MarkDevice(deviceId);
        }

        // The backlight first: the lights go out scaled to it.
        if (_dimmed.Remove(deviceId) || woke)
        {
            ApplyBacklight(deviceId);
            ApplyIdleLights(deviceId);
        }

        return woke;
    }

    /// <summary>
    /// Whether an input from the device only wakes it: nobody can see what a dark key does, so the press that
    /// wakes the device (up to its release) runs nothing. A key held since before it slept still ends its press.
    /// </summary>
    private bool OnlyWakes(DeviceInputEvent inputEvent, bool woke)
    {
        var key = (inputEvent.DeviceId, inputEvent.ControlId);
        if (woke)
        {
            if (inputEvent.EventType == InputCapabilities.Release && _pressedOn.ContainsKey(key))
            {
                return false;
            }

            if (inputEvent.EventType == InputCapabilities.Press)
            {
                _wokenBy.Add(key);
            }

            return true;
        }

        switch (inputEvent.EventType)
        {
            case InputCapabilities.LongPress:
                return _wokenBy.Contains(key);
            case InputCapabilities.Release:
                return _wokenBy.Remove(key);
            case InputCapabilities.Press:
                // A new press: this control never reported the release of the one before.
                _wokenBy.Remove(key);
                return false;
            default:
                return false;
        }
    }

    /// <summary>How bright the device's screen and lights should be now, as a share of its own brightness.</summary>
    private int WantedBacklight(string deviceId)
    {
        if (_asleep.Contains(deviceId) || _lockScreen is { LightsOff: true })
        {
            return 0;
        }

        return Math.Clamp(Math.Min(_lockScreen?.Backlight ?? 100, _dimmed.Contains(deviceId) ? _idle.DimPercent : 100), 0, 100);
    }

    private void ApplyBacklight(string deviceId)
    {
        var wanted = WantedBacklight(deviceId);
        if (!_pluginsInitialized || _backlights.GetValueOrDefault(deviceId, 100) == wanted ||
            !_devicesById.TryGetValue(deviceId, out var entry) || !entry.Device.IsConnected || _pausedDevices.Contains(deviceId))
        {
            return;
        }

        _backlights[deviceId] = wanted;
        SendBacklight(deviceId, entry.Plugin, wanted);

        // The lights follow: the same colors go out again, dimmed or not.
        foreach (var control in entry.Device.Controls)
        {
            _lightsShown.Remove((deviceId, control.Id));
        }

        ApplyIdleLights(deviceId);
    }

    /// <summary>DeckHost lets go of the device: its screen is as bright as the user set it, whoever uses it next.</summary>
    private void RestoreBacklight(string deviceId, IDevicePlugin plugin)
    {
        if (_backlights.Remove(deviceId, out var last) && last != 100)
        {
            SendBacklight(deviceId, plugin, 100);
        }
    }

    private void SendBacklight(string deviceId, IDevicePlugin plugin, int percent)
    {
        if (plugin.Output is IDeviceBacklightOutput output && !output.TrySetBacklight(deviceId, percent, out var error))
        {
            Log("Warning", $"Could not set the backlight of '{deviceId}': {error}");
        }
    }

    /// <summary>Dims the devices nobody used for a while, and puts them to sleep later (<see cref="_idle"/>).</summary>
    private void RestUnusedDevices(DateTimeOffset now)
    {
        if (_idle is { DimAfter: null, SleepAfter: null })
        {
            return;
        }

        foreach (var (deviceId, entry) in _devicesById)
        {
            if (!entry.Device.IsConnected || _asleep.Contains(deviceId) || _pausedDevices.Contains(deviceId))
            {
                continue;
            }

            if (_lastUse.TryAdd(deviceId, now))
            {
                continue;
            }

            var unused = now - _lastUse[deviceId];
            if (_idle.SleepAfter is not { } after || unused < after)
            {
                if (unused >= _idle.DimAfter && _dimmed.Add(deviceId))
                {
                    ApplyBacklight(deviceId);
                }

                continue;
            }

            _asleep.Add(deviceId);
            Log("Information", $"'{deviceId}' wasn't used for {after.TotalMinutes:0.#} min and sleeps until it is.");
            Blank(deviceId, entry);
            ApplyBacklight(deviceId);
        }
    }

    /// <summary>The device's screen or lights were overwritten or may have changed while it sleeps.</summary>
    private void BlankAgainIfAsleep(string deviceId)
    {
        if (_asleep.Contains(deviceId) && _devicesById.TryGetValue(deviceId, out var entry) && entry.Device.IsConnected)
        {
            Blank(deviceId, entry);
        }
    }

    /// <summary>
    /// Black images and dark lights, on the device only. Not <see cref="IDeviceOutput.Clear"/>: that brings
    /// back a picture the device stores itself (the N4 Pro's idle screen).
    /// </summary>
    private void Blank(string deviceId, DeviceEntry entry)
    {
        if (_pausedDevices.Contains(deviceId))
        {
            return;
        }

        if (entry.Plugin.Output is IDeviceBackdropOutput backdrop && !backdrop.TrySetBackdrop(deviceId, 0, 0, 0, out var backdropError))
        {
            Log("Warning", $"Could not turn the background of '{deviceId}' off: {backdropError}");
        }

        foreach (var control in entry.Device.Controls.Where(static control => control.HasImageOutput))
        {
            var black = new byte[control.RenderWidth * control.RenderHeight * 4];
            for (var alpha = 3; alpha < black.Length; alpha += 4)
            {
                black[alpha] = byte.MaxValue;
            }

            if (!entry.Plugin.Output.TryPushImage(deviceId, control.Id, black, control.RenderWidth, control.RenderHeight, out var error))
            {
                Log("Warning", $"Could not turn '{deviceId}/{control.Id}' off: {error}");
            }
        }

        SendDarkLights(deviceId, entry);
    }

    private void SendDarkLights(string deviceId, DeviceEntry entry) =>
        SendLights(deviceId, entry, [.. entry.Device.Controls.Where(static control => control.HasLight).Select(static control => new LightColor(control.Id, 0, 0, 0))]);

    // ---------------------------------------------------------------- variables, status, log

    private void PublishAppearanceState(DeviceProfile profile)
    {
        foreach (var binding in profile.Bindings)
        {
            _variableStore.Publish(VariableKeys.For(profile.DeviceId, binding.ControlId, VariableKeys.AppearanceText), binding.Appearance.Text ?? string.Empty);
            _variableStore.Publish(VariableKeys.For(profile.DeviceId, binding.ControlId, VariableKeys.AppearanceImage), binding.Appearance.ImagePath ?? string.Empty);
            _variableStore.Publish(VariableKeys.For(profile.DeviceId, binding.ControlId, VariableKeys.AppearanceBackground), binding.Appearance.BackgroundColor ?? string.Empty);
            _variableStore.Publish(VariableKeys.For(profile.DeviceId, binding.ControlId, VariableKeys.AppearanceIcon), binding.Appearance.IconPath ?? string.Empty);
            _variableStore.Publish(VariableKeys.For(profile.DeviceId, binding.ControlId, VariableKeys.AppearanceTile), binding.Appearance.ShowTile ? "true" : string.Empty);
            _variableStore.Publish(VariableKeys.For(profile.DeviceId, binding.ControlId, VariableKeys.AppearanceTileStyle), binding.Appearance.Tile ?? new TileStyle());
        }
    }

    private void PublishHardwareIds(DeviceDefinition device)
    {
        foreach (var control in device.Controls.Where(static control => control.HardwareId is not null))
        {
            _variableStore.Publish(VariableKeys.For(device.Id, control.Id, VariableKeys.HardwareId), control.HardwareId!);
        }
    }

    private void ReportConnectionStatus(DeviceConnectionStatus status)
    {
        _connectionStatuses[status.DeviceId] = status;
        SafeInvoke(() => ConnectionStatusChanged?.Invoke(status));
    }

    private void Log(string level, string message)
    {
        var entry = new RuntimeLogEntry(DateTimeOffset.UtcNow, level, message);
        lock (_logLock)
        {
            _runtimeLogs.Enqueue(entry);
            while (_runtimeLogs.Count > MaxLogEntries)
            {
                _runtimeLogs.Dequeue();
            }
        }

        SafeInvoke(() => RuntimeLogReceived?.Invoke(entry));
    }

    private static void SafeInvoke(Action raise)
    {
        try
        {
            raise();
        }
        catch
        {
            // A misbehaving subscriber must never take down the runtime worker or a native callback.
        }
    }

    private static ActionRouter CreateRouter(IVariableStore variableStore, IEnumerable<IApplicationPlugin> applicationPlugins, out ActionFailureRelay relay)
    {
        var localRelay = new ActionFailureRelay();
        relay = localRelay;
        return new ActionRouter(variableStore, applicationPlugins, localRelay.Report);
    }

    // ---------------------------------------------------------------- live actions

    /// <summary>Redraws controls whose action has a <see cref="IDeckAction.RefreshInterval"/> (clocks, system info).</summary>
    private async Task RunLiveRefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(LiveRefreshDelay(DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
                Enqueue(() => MarkDueLiveControlsDirty(DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Moves light effects on at about 30 frames a second while one runs, so fades look smooth.</summary>
    private async Task RunLightLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // About 30 frames a second while an effect moves; otherwise only the steady refresh
                // (every few seconds) or a change (WakeLights) wakes it, so an idle DeckHost stays idle.
                if (_lightsAnimating)
                {
                    await Task.Delay(LightFrameInterval, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _lightWake.WaitAsync(TimeSpan.FromMilliseconds(SteadyLightRefreshMilliseconds), cancellationToken).ConfigureAwait(false);
                }

                // Skip a frame while the previous one is still queued (a slow device), instead of piling up.
                if (Interlocked.Exchange(ref _lightFrameQueued, 1) == 0)
                {
                    Enqueue(() =>
                    {
                        Volatile.Write(ref _lightFrameQueued, 0);
                        AnimateLights();
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Runs one light frame (<see cref="AnimateLights"/>) on the worker and waits for it (tests).</summary>
    internal Task AnimateLightsAsync()
    {
        Enqueue(AnimateLights);
        return WhenIdleAsync();
    }

    /// <summary>Runs <see cref="MarkDueLiveControlsDirty"/> on the worker at a given time and waits for the redraw (tests).</summary>
    internal Task RefreshLiveControlsAsync(DateTimeOffset now)
    {
        Enqueue(() => MarkDueLiveControlsDirty(now));
        return WhenIdleAsync();
    }

    /// <summary>
    /// How long the live refresh may sleep: until the next live control is due (a clock: a second, a GIF:
    /// its frame), at least <see cref="AnimationInterval"/> apart, and with nothing live at most
    /// <see cref="LiveRefreshIdleInterval"/>, so a new live control is picked up soon.
    /// </summary>
    internal TimeSpan LiveRefreshDelay(DateTimeOffset now)
    {
        var due = Volatile.Read(ref _nextLiveRenderTicks);
        var delay = due == 0 ? LiveRefreshIdleInterval : new DateTimeOffset(due, TimeSpan.Zero) - now;
        return delay < AnimationInterval ? AnimationInterval : delay > LiveRefreshIdleInterval ? LiveRefreshIdleInterval : delay;
    }

    /// <summary>Marks the live controls that are due and notes when the next one is (<see cref="LiveRefreshDelay"/>).</summary>
    private void MarkDueLiveControlsDirty(DateTimeOffset now)
    {
        RestUnusedDevices(now);

        DateTimeOffset? next = null;
        void Due(DateTimeOffset at) => next = next is { } earlier && earlier <= at ? earlier : at;

        foreach (var (deviceId, entry) in _devicesById)
        {
            if (ShownProfile(deviceId) is not { } profile)
            {
                continue;
            }

            // An animated profile background changes every control.
            if (_drawingResources.IsAnimated(profile.Background?.ImagePath))
            {
                var backgroundKey = (deviceId, "*background*");
                if (!_nextLiveRender.TryGetValue(backgroundKey, out var backgroundDue) || backgroundDue <= now)
                {
                    backgroundDue = now + AnimationInterval;
                    _nextLiveRender[backgroundKey] = backgroundDue;
                    _dirty.MarkDevice(deviceId);
                }

                Due(backgroundDue);
            }

            foreach (var binding in profile.Bindings)
            {
                var interval = _actionRouter.FindAction(WorkflowDisplay.ForDrawing(binding).Action)?.RefreshInterval;
                if (_drawingResources.IsAnimated(binding.Appearance.ImagePath))
                {
                    interval = interval is null || interval > AnimationInterval ? AnimationInterval : interval;
                }

                if (interval is null)
                {
                    continue;
                }

                var key = (deviceId, binding.ControlId);
                if (_nextLiveRender.TryGetValue(key, out var due) && due > now)
                {
                    Due(due);
                    continue;
                }

                due = now + (interval.Value < AnimationInterval ? AnimationInterval : interval.Value);
                _nextLiveRender[key] = due;
                Due(due);
                MarkControlDirty(deviceId, binding.ControlId);
            }
        }

        Volatile.Write(ref _nextLiveRenderTicks, next?.UtcTicks ?? 0);
    }

    /// <summary>What actions may ask of the host. Everything is queued onto the worker.</summary>
    private sealed class ActionHostServices(DeviceHostService host) : IActionHost
    {
        public void RequestRender(string deviceId) => host.Enqueue(() => host._dirty.MarkDevice(deviceId));

        public void RequestRender(string deviceId, string controlId) => host.Enqueue(() => host.MarkControlDirty(deviceId, controlId));

        public void ActivateProfile(string deviceId, string profileIdOrName) =>
            host.Enqueue(() => host.ActivateProfileByIdOrName(deviceId, profileIdOrName));

        public void ActivateRelativeProfile(string deviceId, int offset) =>
            host.Enqueue(() => host.ActivateRelativeProfile(deviceId, offset));

        public void ActivateRelativePage(string deviceId, int offset) =>
            host.Enqueue(() => host.ActivateRelativePage(deviceId, offset));

        public void ActivatePage(string deviceId, int number) =>
            host.Enqueue(() => host.ActivatePageNumber(deviceId, number));

        public void OpenFolder(string deviceId, string folderId) =>
            host.Enqueue(() => host.OpenFolder(deviceId, folderId));

        public void CloseFolder(string deviceId) =>
            host.Enqueue(() => host.CloseFolder(deviceId));
    }

    private sealed record DeviceEntry(DeviceDefinition Device, IDevicePlugin Plugin);

    /// <summary>Lets the router report action failures to a host that doesn't exist yet when the router is built.</summary>
    private sealed class ActionFailureRelay
    {
        public DeviceHostService? Target { get; set; }

        public void Report(ActionReference action, Exception exception) =>
            Target?.Log("Error", $"Action '{action.ActionName}' ({action.PluginId}:{action.ActionId}) failed: {exception.Message}");
    }
}
