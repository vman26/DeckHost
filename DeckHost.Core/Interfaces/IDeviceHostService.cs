using DeckHost.Contracts.Models;
using DeckHost.Core.Models;

namespace DeckHost.Core.Interfaces;

/// <summary>
/// Runtime host. All work (plugin init, input dispatch, rendering, device I/O) runs on one
/// background worker, so methods return immediately and are safe to call from any thread.
/// Events are raised on that worker thread: UI code must marshal to its dispatcher.
/// </summary>
public interface IDeviceHostService : IAsyncDisposable
{
    event Action<RuntimeLogEntry>? RuntimeLogReceived;
    event Action<DeviceConnectionStatus>? ConnectionStatusChanged;
    event Action? DevicesChanged;

    /// <summary>(deviceId, profileId) when the active profile changes, also when an action switched it.</summary>
    event Action<string, string>? ActiveProfileChanged;

    /// <summary>A control was rendered differently than before (also while the device is unplugged): the live preview.</summary>
    event Action<ControlFrame>? ControlFrameRendered;

    /// <summary>Every input from a device or from <see cref="SimulateInput"/>.</summary>
    event Action<DeviceInputEvent>? InputReceived;

    /// <summary>A control's LED changed color (effects included, also while the device is unplugged).</summary>
    event Action<LightState>? LightChanged;

    /// <summary>A workflow run started, entered a node or ended (the workflow editor's live view).</summary>
    event Action<WorkflowTrace>? WorkflowTraced
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Pauses a device: no images or lights are sent to it and its input is ignored (a firmware update
    /// is writing to it). Resuming redraws it.
    /// </summary>
    void SetDevicePaused(string deviceId, bool paused)
    {
    }

    /// <summary>
    /// The computer was locked: every device shows <paramref name="screen"/> and its input is ignored
    /// until this is called with null.
    /// </summary>
    void SetLockScreen(DeviceLockScreen? screen)
    {
    }

    /// <summary>
    /// When a device nobody uses dims, and when it goes dark (black screen, lights and backlight off), until
    /// it is used again. The press that wakes a dark device does nothing else; on a dimmed one it works as usual.
    /// </summary>
    void SetIdleBehavior(IdleBehavior behavior)
    {
    }

    /// <summary>Wakes every device that is dimmed or sleeps (the computer woke up).</summary>
    void WakeDevices()
    {
    }

    /// <summary>Per device: inputs, images and lights sent, failures and the last error since start.</summary>
    IReadOnlyList<DeviceStatistics> DeviceStatistics => [];

    IReadOnlyCollection<DeviceDefinition> Devices { get; }
    IReadOnlyCollection<DeviceProfile> Profiles { get; }
    IReadOnlyCollection<RuntimeLogEntry> RuntimeLogs { get; }
    IReadOnlyCollection<DeviceConnectionStatus> ConnectionStatuses { get; }

    /// <summary>Replaces all profiles. The first profile per device becomes active unless one is already active.</summary>
    void SetProfiles(IEnumerable<DeviceProfile> profiles);

    void SetActiveProfile(string profileId);

    /// <summary>
    /// The default light of a device's LEDs (a color and an effect), for controls whose binding sets
    /// no light of its own; null for dark.
    /// </summary>
    void SetDeviceLight(string deviceId, LightStyle? style);

    /// <summary>Handles an input as if it came from the device (test mode in the editor).</summary>
    void SimulateInput(DeviceInputEvent inputEvent);

    /// <summary>Renders every control of the device again and raises their frames (e.g. when the editor switches to it).</summary>
    void Redraw(string deviceId);

    /// <summary>
    /// Sends every image, background and light to all devices again, also those that didn't change: a device
    /// that lost power while the computer slept shows something else than the host thinks.
    /// </summary>
    void RedrawDevices()
    {
    }

    /// <summary>Sets a variable in the host's variable store (e.g. the app in the foreground).</summary>
    void SetVariable(string key, string value)
    {
    }

    /// <summary>The variables workflows and actions have set (name and value; names are lower case), for the editor's variable view.</summary>
    IReadOnlyList<KeyValuePair<string, string>> UserVariables() => [];

    /// <summary>Every variable the app knows: DeckHost's own (<c>system.*</c>) and the ones workflows set, with scope, type and value.</summary>
    IReadOnlyList<State.VariableInfo> Variables() => [];

    /// <summary>What the store holds under a prefix, such as a control's own values (<see cref="Contracts.VariableKeys.Control"/>).</summary>
    IReadOnlyList<KeyValuePair<string, object?>> VariablesUnder(string prefix) => [];

    /// <summary>The last steps of all workflow runs, oldest first.</summary>
    IReadOnlyList<WorkflowTrace> RecentWorkflowTraces() => [];

    /// <summary>One of the <see cref="Variables"/> changed, came or went (on any thread, once per change).</summary>
    event Action? VariablesChanged
    {
        add { }
        remove { }
    }

    /// <summary>Removes a user variable (<c>vars.*</c>) from the store.</summary>
    void RemoveVariable(string key)
    {
    }

    /// <summary>Every device the plugins report with where it stands: listed, discovered (waiting for a decision) or ignored.</summary>
    IReadOnlyList<Devices.DeviceRosterEntry> DeviceRoster() => [];

    /// <summary>Raised when <see cref="DeviceRoster"/> changed (a device was discovered, added, removed or ignored).</summary>
    event Action? RosterChanged
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>Whether newly plugged-in devices are added by themselves.</summary>
    bool AutoAddDevices => true;

    /// <summary>Turns adding new devices by themselves on or off.</summary>
    void SetAutoAddDevices(bool enabled)
    {
    }

    /// <summary>Adds a discovered or ignored device to the list.</summary>
    void AddDevice(string deviceId)
    {
    }

    /// <summary>Takes a device out of the list; if it is plugged in it is offered again after it was unplugged and plugged in.</summary>
    void RemoveDevice(string deviceId)
    {
    }

    /// <summary>Keeps a discovered device out of the list.</summary>
    void IgnoreDevice(string deviceId)
    {
    }

    /// <summary>The shared workflows Call nodes can run (replaces the previous list).</summary>
    void SetSharedWorkflows(IReadOnlyList<Workflow> workflows)
    {
    }

    /// <summary>Sets where the runs of a control's workflow stop (see <c>WorkflowEngine.BreakpointKey</c>).</summary>
    void SetWorkflowBreakpoints(string deviceId, string controlId, IReadOnlyCollection<string> keys)
    {
    }

    /// <summary>Lets every run that is held at a breakpoint or a step go on (the workflow editor closed, so nobody can continue them).</summary>
    void ReleaseWorkflowRuns()
    {
    }

    /// <summary>Lets a paused run go on until the next breakpoint.</summary>
    void ContinueWorkflow(int runId)
    {
    }

    /// <summary>Lets a paused run enter its next node, then holds it again.</summary>
    void StepWorkflow(int runId)
    {
    }

    /// <summary>Stops every run of the workflow on a control.</summary>
    void StopWorkflows(string deviceId, string controlId)
    {
    }

    /// <summary>Starts the workflow on a control in the active profile as if <paramref name="trigger"/> happened (the editor's Run).</summary>
    void RunWorkflowTrigger(string deviceId, string controlId, string trigger)
    {
    }

    /// <summary>The key combinations that workflows wait for now (<see cref="WorkflowTriggers.Hotkey"/>), as they are written in the trigger nodes.</summary>
    IReadOnlyList<string> WorkflowHotkeys => [];

    /// <summary>Raised when <see cref="WorkflowHotkeys"/> changed.</summary>
    event Action? WorkflowHotkeysChanged
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>A key combination of <see cref="WorkflowHotkeys"/> was pressed: starts the workflows that wait for it.</summary>
    void FireHotkey(string keys)
    {
    }

    /// <summary>
    /// A webhook was called: starts the workflows that wait for it, with <paramref name="text"/> in the variable their
    /// trigger names. The result is how many trigger nodes have this name and how many workflows started.
    /// </summary>
    Task<(int Listening, int Started)> FireWebhookAsync(string name, string text) => Task.FromResult((0, 0));

    /// <summary>The layout (profile, page or folder) each device shows: layout ids by device id.</summary>
    Task<IReadOnlyDictionary<string, string>> GetShownLayoutsAsync() =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    /// <summary>What a control shows right now; null when it has no picture (or nothing was drawn yet).</summary>
    Task<ControlFrame?> GetFrameAsync(string deviceId, string controlId) => Task.FromResult<ControlFrame?>(null);

    /// <summary>Adds a line to the runtime log (for parts of the app outside the host).</summary>
    void AppendLog(string level, string message);

    /// <summary>
    /// Opens the own settings page of the action bound to a control in the active profile, or of one of its steps
    /// (<paramref name="step"/>, with the step's settings).
    /// </summary>
    Task<Uri?> GetActionSettingsPageAsync(string deviceId, string controlId, ActionReference? step = null);

    /// <summary>Replaces the enabled application plugins (after enabling, disabling, installing or uninstalling one).</summary>
    void SetApplicationPlugins(IEnumerable<DeckHost.Contracts.Interfaces.IApplicationPlugin> applicationPlugins);

    /// <summary>Initializes device plugins. Completes when every plugin finished (or failed) initializing.</summary>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Completes once all work queued before this call has been processed.</summary>
    Task WhenIdleAsync();
}
