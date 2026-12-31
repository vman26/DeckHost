using DeckHost.App.Platform;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.State;

namespace DeckHost.Tests;

/// <summary>Workflows started from outside the deck: a hotkey, a webhook, a device that connects or disconnects.</summary>
public sealed class WorkflowOutsideTriggerTests : IAsyncDisposable
{
    private const string Device = FakeDevicePlugin.DeviceId;
    private const string HotkeyText = "Ctrl+Alt+M";
    private const string HookName = "door";
    private const string ShownProfile = "shown";
    private const string HiddenProfile = "hidden";
    private const string PluginId = "p";
    private const string ActionId = "a";
    private const string Payload = "open";
    private const string StoreVariable = "last";

    private readonly VariableStore _store = new();
    private readonly FakeDevicePlugin _device = new();
    private readonly DeviceHostService _host;
    private int _runs;

    public WorkflowOutsideTriggerTests()
    {
        var action = new RecordingAction(ActionId)
        {
            OnExecute = context =>
            {
                if (context.EventType == InputCapabilities.Press)
                {
                    Interlocked.Increment(ref _runs);
                }
            },
        };
        _host = new DeviceHostService([_device], [new TestApplicationPlugin(PluginId, action, new RecordingAction("scaffold"))], _store);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _store.Dispose();
    }

    private static DeviceProfile Profile(string id, string trigger, params (string Key, string Value)[] settings)
    {
        var on = new WorkflowNode("t", WorkflowNodeKinds.Trigger)
        {
            Settings = new ActionSettings(settings.Append((Key: WorkflowKeys.On, Value: trigger)).Select(static pair => new KeyValuePair<string, string>(pair.Key, pair.Value))),
        };
        var workflow = new Workflow
        {
            Nodes = [on, new WorkflowNode("1", WorkflowNodeKinds.Action) { Action = Bindings.Reference(PluginId, ActionId) }],
            Links = [new("t", WorkflowPorts.Next, "1")],
        };
        return new DeviceProfile(id, id, Device, [new ControlBinding("key.0", ProfileActionKind.Workflow, Bindings.Reference(PluginId, "scaffold"), new ControlAppearance(), []) { Workflow = workflow }]);
    }

    private async Task Start(DeviceProfile hidden)
    {
        _host.SetProfiles([new DeviceProfile(ShownProfile, ShownProfile, Device, []), hidden]);
        _host.SetActiveProfile(ShownProfile);
        await _host.StartAsync(CancellationToken.None);
        await _host.WhenIdleAsync();
    }

    [Test]
    public async Task FireHotkey_WorkflowOfAProfileThatIsNotShown_Starts()
    {
        // Arrange
        await Start(Profile(HiddenProfile, WorkflowTriggers.Hotkey, (WorkflowKeys.Hotkey, HotkeyText)));

        // Act
        _host.FireHotkey(HotkeyText);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_runs, Is.EqualTo(1));
    }

    [Test]
    public async Task WorkflowHotkeys_OnlyWhileShown_FollowsTheShownProfile()
    {
        // Arrange
        await Start(Profile(HiddenProfile, WorkflowTriggers.Hotkey, (WorkflowKeys.Hotkey, HotkeyText), (WorkflowKeys.Active, WorkflowKeys.ActiveShown)));
        var before = _host.WorkflowHotkeys;

        // Act
        _host.SetActiveProfile(HiddenProfile);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(before, Is.Empty);
        Assert.That(_host.WorkflowHotkeys, Is.EqualTo(new[] { HotkeyText }));
    }

    [Test]
    public async Task FireWebhookAsync_NameInAnotherCase_StartsItAndStoresTheText()
    {
        // Arrange
        await Start(Profile(HiddenProfile, WorkflowTriggers.Webhook, (WorkflowKeys.Hook, HookName), (WorkflowKeys.StoreIn, StoreVariable)));

        // Act
        var result = await _host.FireWebhookAsync(HookName.ToUpperInvariant(), Payload);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(result, Is.EqualTo((1, 1)));
        Assert.That(_runs, Is.EqualTo(1));
        Assert.That(_host.Variables().Single(static info => info.Key == VariableKeys.UserVariable(StoreVariable)).Value, Is.EqualTo(Payload));
    }

    private static DeviceProfile Off(DeviceProfile profile) =>
        profile with { Bindings = [.. profile.Bindings.Select(static binding => binding with { Workflow = binding.Workflow! with { IsOff = true } })] };

    [Test]
    public async Task FireWebhookAsync_TheWorkflowIsOff_StartsNothing()
    {
        // Arrange
        await Start(Off(Profile(HiddenProfile, WorkflowTriggers.Webhook, (WorkflowKeys.Hook, HookName))));

        // Act
        var result = await _host.FireWebhookAsync(HookName, Payload);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That((result, _runs), Is.EqualTo(((0, 0), 0)));
    }

    [Test]
    public async Task WorkflowHotkeys_TheWorkflowIsOff_AreNotRegistered()
    {
        // Act
        await Start(Off(Profile(HiddenProfile, WorkflowTriggers.Hotkey, (WorkflowKeys.Hotkey, HotkeyText))));

        // Assert
        Assert.That(_host.WorkflowHotkeys, Is.Empty);
    }

    [TestCase(false, 0)]
    [TestCase(true, 1)]
    public async Task Press_TheWorkflowIsOff_OnlyTheEditorsRunStartsIt(bool fromEditor, int expected)
    {
        // Arrange
        await Start(Off(Profile(HiddenProfile, WorkflowTriggers.Down)));
        _host.SetActiveProfile(HiddenProfile);

        // Act
        if (fromEditor)
        {
            _host.RunWorkflowTrigger(Device, "key.0", WorkflowTriggers.Down);
        }
        else
        {
            _host.SimulateInput(new DeviceInputEvent(Device, "key.0", InputCapabilities.Press, 1));
        }

        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_runs, Is.EqualTo(expected));
    }

    [Test]
    public async Task FireWebhookAsync_NameNoWorkflowHas_StartsNothing()
    {
        // Arrange
        await Start(Profile(HiddenProfile, WorkflowTriggers.Webhook, (WorkflowKeys.Hook, HookName)));

        // Act
        var result = await _host.FireWebhookAsync("other", Payload);

        // Assert
        Assert.That(result, Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task DeviceConnected_AlreadyConnectedAtStart_StartsOnce()
    {
        // Arrange and Act
        await Start(Profile(HiddenProfile, WorkflowTriggers.DeviceConnected));

        // Assert
        Assert.That(_runs, Is.EqualTo(1));
    }

    [Test]
    public async Task DeviceDisconnected_Unplugged_StartsOnce()
    {
        // Arrange
        await Start(Profile(HiddenProfile, WorkflowTriggers.DeviceDisconnected, (WorkflowKeys.Device, "fake")));

        // Act
        _device.SetConnected(false);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_runs, Is.EqualTo(1));
    }

    [Test]
    public async Task DeviceConnected_PartOfAnotherDevicesName_StartsNothing()
    {
        // Arrange and Act
        await Start(Profile(HiddenProfile, WorkflowTriggers.DeviceConnected, (WorkflowKeys.Device, "stream deck")));

        // Assert
        Assert.That(_runs, Is.Zero);
    }

    // ---------------------------------------------------------------- registering hotkeys

    private sealed class FakeBackend : IHotkeyBackend
    {
        public event Action<int>? Pressed;

        public event Action<int, string>? Failed;

        public IReadOnlyList<GlobalHotkey> Set { get; private set; } = [];

        void IHotkeyBackend.Set(IReadOnlyList<GlobalHotkey> hotkeys) => Set = hotkeys;

        public void Press(int id) => Pressed?.Invoke(id);

        public void Fail(int id, string problem) => Failed?.Invoke(id, problem);

        public void Dispose()
        {
        }
    }

    [Test]
    public void Pressed_CombinationWrittenTwoWays_IsRegisteredOnceAndReportsBoth()
    {
        // Arrange
        const string Reordered = "Alt+Ctrl+M";
        var backend = new FakeBackend();
        using var hotkeys = new GlobalHotkeys(static _ => { }, backend);
        var pressed = new List<string>();
        hotkeys.Pressed += pressed.Add;
        hotkeys.Set([HotkeyText, Reordered]);

        // Act
        backend.Press(backend.Set.Single().Id);

        // Assert
        Assert.That(pressed, Is.EqualTo(new[] { HotkeyText, Reordered }));
    }

    [TestCase("M")]
    [TestCase("Shift+M")]
    [TestCase("Ctrl+Nonsense")]
    public void Set_CombinationThatCannotBeUsed_WarnsAndRegistersNothing(string text)
    {
        // Arrange
        var warnings = new List<string>();
        var backend = new FakeBackend();
        using var hotkeys = new GlobalHotkeys(warnings.Add, backend);

        // Act
        hotkeys.Set([text]);

        // Assert
        Assert.That(backend.Set, Is.Empty);
        Assert.That(warnings, Has.Count.EqualTo(1).And.One.Contains(text));
    }

    [Test]
    public void Failed_CombinationTakenByAnotherApp_WarnsWithItsText()
    {
        // Arrange
        var warnings = new List<string>();
        var backend = new FakeBackend();
        using var hotkeys = new GlobalHotkeys(warnings.Add, backend);
        hotkeys.Set([HotkeyText]);

        // Act
        backend.Fail(backend.Set.Single().Id, "taken");

        // Assert
        Assert.That(warnings, Has.One.Contains(HotkeyText));
    }
}
