using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Models;
using DeckHost.Core.State;
using DeckHost.Core.Workflows;

namespace DeckHost.Tests;

/// <summary>Turning a plain action into a workflow that does the same, and a workflow control showing one of its actions.</summary>
public class WorkflowFromActionTests
{
    private const string CounterId = "builtin.counter";
    private const string TimerId = "builtin.timer";
    private const string ClockId = "builtin.clock";
    private const string FolderId = "builtin.folder";
    private const string HotkeyTriggerRelease = "release";

    private const InputCapabilities KnobInputs = InputCapabilities.Rotate | InputCapabilities.Press | InputCapabilities.Release;
    private const InputCapabilities KeyInputs = InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.LongPress;

    private static ActionItemViewModel BuiltIn(string actionId)
    {
        var plugin = SystemPluginSet.Create().First(candidate => candidate.Actions.Any(action => action.Id == actionId));
        return ActionItemViewModel.Create(plugin.Id, plugin.Name, plugin.Actions.First(action => action.Id == actionId));
    }

    private static ActionReference CounterReference() =>
        new(SystemPluginSet.BuiltInPluginId, "Built-ins", CounterId, "Counter", InputCapabilities.None, OutputCapabilities.Text);

    [TestCase(CounterId)]
    [TestCase(TimerId)]
    [TestCase(ClockId)]
    [TestCase("system.info")]
    [TestCase("media.volume-knob")]
    public void CanBeWorkflowStep_AReadoutThatIsNoMultiActionStep_IsTrue(string actionId)
    {
        // Arrange
        var action = BuiltIn(actionId);

        // Act
        var canBeNode = action.CanBeWorkflowStep;

        // Assert
        Assert.That(canBeNode, Is.True);
    }

    [TestCase(FolderId)]
    [TestCase("builtin.folder-back")]
    [TestCase("builtin.multi-action")]
    [TestCase("builtin.workflow")]
    public void CanBeWorkflowStep_AFolderOrAScaffold_IsFalse(string actionId)
    {
        // Arrange
        var action = BuiltIn(actionId);

        // Act
        var canBeNode = action.CanBeWorkflowStep;

        // Assert
        Assert.That(canBeNode, Is.False);
    }

    [Test]
    public void WorkflowEntries_ACounterOnAKnob_StartsOnAPressAndOnTurnsBothWays()
    {
        // Arrange
        var counter = BuiltIn(CounterId);

        // Act
        var triggers = counter.WorkflowEntries(ActionSettings.Empty, KnobInputs).Select(static entry => entry.Trigger);

        // Assert
        Assert.That(triggers, Is.EqualTo(new[] { WorkflowTriggers.Down, WorkflowTriggers.RotateLeft, WorkflowTriggers.RotateRight }));
    }

    [Test]
    public void WorkflowEntries_ACounterOnAKey_ResetsOnAHoldAsALongPress()
    {
        // Arrange
        var counter = BuiltIn(CounterId);

        // Act
        var entries = counter.WorkflowEntries(ActionSettings.Empty, KeyInputs);

        // Assert
        Assert.That(entries, Is.EqualTo(new[] { new WorkflowEntry(WorkflowTriggers.Down), new WorkflowEntry(WorkflowTriggers.Hold, AsLongPress: true) }));
    }

    [Test]
    public void WorkflowEntries_AnActionSetToRunOnRelease_StartsWhenReleased()
    {
        // Arrange
        var hotkey = BuiltIn("system.hotkey");
        var settings = new ActionSettings([new(DeckActionBase.TriggerKey, HotkeyTriggerRelease)]);

        // Act
        var entry = Expect.Single(hotkey.WorkflowEntries(settings, KeyInputs));

        // Assert
        Assert.That(entry, Is.EqualTo(new WorkflowEntry(WorkflowTriggers.Up)));
    }

    [Test]
    public void FromAction_TwoEntries_LinksATriggerToTheActionOnEachRow()
    {
        // Arrange
        var entries = new[] { new WorkflowEntry(WorkflowTriggers.Down), new WorkflowEntry(WorkflowTriggers.Hold, AsLongPress: true) };

        // Act
        var workflow = WorkflowConverter.FromAction(CounterReference(), entries, show: false);

        // Assert
        var held = Expect.Single(workflow.Nodes, node => node.Kind == WorkflowNodeKinds.Trigger && node.EffectiveSettings.Get(WorkflowKeys.On) == WorkflowTriggers.Hold);
        var link = Expect.Single(workflow.LinksFrom(held.Id, WorkflowPorts.Next));
        Assert.That(workflow.Find(link.To)!.EffectiveSettings.Get(WorkflowKeys.RunAs), Is.EqualTo(WorkflowKeys.RunAsLongPress));
    }

    [Test]
    public void ShownNode_FromActionWithShow_IsTheFirstActionNode()
    {
        // Arrange
        var workflow = WorkflowConverter.FromAction(CounterReference(), [new(WorkflowTriggers.Down), new(WorkflowTriggers.RotateLeft)], show: true);

        // Act
        var shown = WorkflowDisplay.ShownNode(workflow);

        // Assert
        Assert.That(shown, Is.SameAs(workflow.Nodes.First(static node => node.Kind == WorkflowNodeKinds.Action)));
    }

    [Test]
    public void ForDrawing_AWorkflowWithoutAShownNode_IsTheBindingItself()
    {
        // Arrange
        var binding = WorkflowBinding(WorkflowConverter.FromAction(CounterReference(), [new(WorkflowTriggers.Down)], show: false));

        // Act
        var drawn = WorkflowDisplay.ForDrawing(binding);

        // Assert
        Assert.That(drawn, Is.SameAs(binding));
    }

    [Test]
    public async Task Rotate_ACounterTurnedIntoAWorkflowOnAKnob_CountsTheTurns()
    {
        // Arrange
        var (host, store, _) = await StartWithACounterWorkflowOnTheKnob();
        await using var _ = host;
        using var __ = store;

        // Act
        TurnKnob(host, 1);
        TurnKnob(host, 1);
        TurnKnob(host, -1);
        await host.WhenIdleAsync();

        // Assert
        Assert.That(store.TryGetValue<int>(VariableKeys.For(StripDevicePlugin.DeviceId, StripDevicePlugin.KnobId, VariableKeys.Counter), out var count), Is.True);
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public async Task Rotate_ACounterWorkflowShownOnTheKnob_RedrawsTheTouchZoneWithTheNewCount()
    {
        // Arrange
        var (host, store, frames) = await StartWithACounterWorkflowOnTheKnob();
        await using var _ = host;
        using var __ = store;
        var before = frames[StripDevicePlugin.ZoneId].Rgba;

        // Act
        TurnKnob(host, 1);
        await host.WhenIdleAsync();

        // Assert
        Assert.That(before.AsSpan().SequenceEqual(frames[StripDevicePlugin.ZoneId].Rgba), Is.False, "the zone shows the new count");
    }

    [Test]
    public async Task RunWorkflow_ACounterNodeRunAsALongPress_ResetsTheCount()
    {
        // Arrange
        var store = new VariableStore();
        var host = new DeviceHostService([new StripDevicePlugin()], SystemPluginSet.Create(), store);
        await using var _ = host;
        using var __ = store;
        var key = VariableKeys.For(StripDevicePlugin.DeviceId, StripDevicePlugin.KnobId, VariableKeys.Counter);
        var workflow = WorkflowConverter.FromAction(CounterReference(), [new(WorkflowTriggers.Down, AsLongPress: true)], show: false);
        host.SetProfiles([new DeviceProfile("p", "P", StripDevicePlugin.DeviceId, [WorkflowBinding(workflow)])]);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        store.Publish(key, 5);

        // Act
        host.SimulateInput(new DeviceInputEvent(StripDevicePlugin.DeviceId, StripDevicePlugin.KnobId, InputCapabilities.Press, 1));
        await host.WhenIdleAsync();

        // Assert
        Assert.That(store.TryGetValue<int>(key, out var count) ? count : -1, Is.Zero);
    }

    private static ControlBinding WorkflowBinding(Workflow workflow) =>
        new(StripDevicePlugin.KnobId, ProfileActionKind.Workflow,
            new ActionReference(SystemPluginSet.BuiltInPluginId, "Built-ins", WorkflowAction.ActionId, "Workflow", InputCapabilities.None, OutputCapabilities.None),
            new ControlAppearance(), [])
        {
            Workflow = workflow,
        };

    private static async Task<(DeviceHostService Host, VariableStore Store, System.Collections.Concurrent.ConcurrentDictionary<string, ControlFrame> Frames)> StartWithACounterWorkflowOnTheKnob()
    {
        var store = new VariableStore();
        var host = new DeviceHostService([new StripDevicePlugin()], SystemPluginSet.Create(), store);
        var frames = new System.Collections.Concurrent.ConcurrentDictionary<string, ControlFrame>();
        host.ControlFrameRendered += frame => frames[frame.ControlId] = frame;
        var entries = BuiltIn(CounterId).WorkflowEntries(ActionSettings.Empty, KnobInputs);
        var workflow = WorkflowConverter.FromAction(CounterReference(), entries, show: true);
        host.SetProfiles([new DeviceProfile("p", "P", StripDevicePlugin.DeviceId, [WorkflowBinding(workflow)])]);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        return (host, store, frames);
    }

    private static void TurnKnob(DeviceHostService host, int steps) =>
        host.SimulateInput(new DeviceInputEvent(StripDevicePlugin.DeviceId, StripDevicePlugin.KnobId, InputCapabilities.Rotate, steps));
}
