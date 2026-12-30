using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.Tests;

/// <summary>The one list of what a control does, and what it is saved as.</summary>
public sealed class KeyListTests
{
    private const int SomeDelayMilliseconds = 250;
    private const InputCapabilities KeyInputs = InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.LongPress;
    private const InputCapabilities KnobInputs = KeyInputs | InputCapabilities.Rotate;

    private static readonly KeyListStep A = new(Bindings.Reference("p", "a"));
    private static readonly KeyListStep B = new(Bindings.Reference("p", "b"), SomeDelayMilliseconds);
    private static readonly KeyListStep C = new(Bindings.Reference("p", "c"));
    private static readonly KeyListStep Reset = new(Bindings.Reference("p", "a"), AsLongPress: true);

    private static ControlBinding Binding(ProfileActionKind kind, KeyList list, InputCapabilities inputs = KeyInputs) =>
        new("key.0", kind, kind == ProfileActionKind.Single ? list.Press[0].Action : Bindings.Reference("builtin", "scaffold"), new ControlAppearance(),
            kind is ProfileActionKind.Single or ProfileActionKind.Workflow ? [] : list.ToSteps(kind))
        {
            Workflow = kind == ProfileActionKind.Workflow ? list.ToWorkflow(inputs) : null,
        };

    private static IEnumerable<TestCaseData> Lists()
    {
        yield return new TestCaseData(ProfileActionKind.Single, new KeyList { Press = [A] }).SetArgDisplayNames("one action");
        yield return new TestCaseData(ProfileActionKind.MultiAction, new KeyList { Press = [A, B, C] }).SetArgDisplayNames("steps");
        yield return new TestCaseData(ProfileActionKind.MultiActionSwitch, new KeyList { Press = [A], SecondPress = [B, C], TakesTurns = true }).SetArgDisplayNames("turns");
        yield return new TestCaseData(ProfileActionKind.KeyLogic, new KeyList { Press = [A], PressTwice = [B], Hold = [C] }).SetArgDisplayNames("key logic");
        yield return new TestCaseData(ProfileActionKind.Workflow, new KeyList { Press = [A, B] }).SetArgDisplayNames("workflow: steps");
        yield return new TestCaseData(ProfileActionKind.Workflow, new KeyList { Press = [A], PressTwice = [B, C], Hold = [Reset] }).SetArgDisplayNames("workflow: everything");
        yield return new TestCaseData(ProfileActionKind.Workflow, new KeyList { Press = [A], SecondPress = [B], TakesTurns = true, Hold = [C] }).SetArgDisplayNames("workflow: turns and hold");
        yield return new TestCaseData(ProfileActionKind.Workflow, new KeyList { SecondPress = [B], TakesTurns = true, Hold = [C] }).SetArgDisplayNames("workflow: an empty turn");
        yield return new TestCaseData(ProfileActionKind.Workflow, new KeyList { Hold = [C] }).SetArgDisplayNames("workflow: only hold");
    }

    [TestCaseSource(nameof(Lists))]
    public void Of_ABindingMadeFromAList_IsTheSameList(ProfileActionKind kind, KeyList list)
    {
        // Arrange
        var binding = Binding(kind, list);

        // Act
        var read = KeyList.Of(binding);

        // Assert
        Assert.That(read, Is.EqualTo(list));
    }

    [Test]
    public void Of_AKnobsWorkflow_ReadsPressAndTurnsAsOneRow()
    {
        // Arrange
        var list = new KeyList { Press = [A, B], Hold = [C] };

        // Act
        var read = KeyList.Of(Binding(ProfileActionKind.Workflow, list, KnobInputs));

        // Assert
        Assert.That(read, Is.EqualTo(list));
    }

    [Test]
    public void Of_AWorkflowThatGotACondition_IsNoList()
    {
        // Arrange
        var binding = Binding(ProfileActionKind.Workflow, new KeyList { Press = [A, B] });
        var workflow = binding.Workflow!;
        var edited = binding with { Workflow = workflow with { Nodes = [.. workflow.Nodes, new WorkflowNode("n9", WorkflowNodeKinds.If)] } };

        // Act
        var read = KeyList.Of(edited);

        // Assert
        Assert.That(read, Is.Null);
    }

    [Test]
    public void Of_AWorkflowMadeByHand_IsNoListEvenWhenItLooksLikeOne()
    {
        // Arrange
        var binding = Binding(ProfileActionKind.Workflow, new KeyList { Press = [A, B] });

        // Act
        var read = KeyList.Of(binding with { Workflow = binding.Workflow! with { IsKeyList = false } });

        // Assert
        Assert.That(read, Is.Null);
    }

    [Test]
    public void ToWorkflow_AnyList_ShowsItsFirstActionOnTheControl()
    {
        // Arrange
        var list = new KeyList { Press = [A], Hold = [C] };

        // Act
        var shown = WorkflowDisplay.ShownNode(list.ToWorkflow(KeyInputs));

        // Assert
        Assert.That(shown?.Action, Is.EqualTo(A.Action));
    }

    [TestCase(true, WorkflowTriggers.Tap)]
    [TestCase(false, WorkflowTriggers.Down)]
    public void ToWorkflow_APress_WaitsForTheReleaseOnlyWhenHoldingDoesSomething(bool withHold, string expected)
    {
        // Arrange
        var list = new KeyList { Press = [A, C], Hold = withHold ? [B] : [] };

        // Act
        var triggers = WorkflowEngine.TriggersOf(list.ToWorkflow(KeyInputs));

        // Assert
        Assert.That(triggers.First(), Is.EqualTo(expected));
    }

    private static IEnumerable<TestCaseData> Kinds()
    {
        var one = new KeyList { Press = [A] };
        var steps = new KeyList { Press = [A, C] };
        var turns = new KeyList { Press = [A], SecondPress = [C], TakesTurns = true };
        var hold = new KeyList { Press = [A], Hold = [C] };
        yield return new TestCaseData(null, one, ProfileActionKind.Single).SetArgDisplayNames("nothing, one action");
        yield return new TestCaseData(ProfileActionKind.Workflow, one, ProfileActionKind.Single).SetArgDisplayNames("workflow, back to one action");
        yield return new TestCaseData(ProfileActionKind.Single, steps, ProfileActionKind.Workflow).SetArgDisplayNames("one action, a second step");
        yield return new TestCaseData(ProfileActionKind.Single, turns, ProfileActionKind.MultiActionSwitch).SetArgDisplayNames("one action, turns");
        yield return new TestCaseData(ProfileActionKind.Single, hold, ProfileActionKind.Workflow).SetArgDisplayNames("one action, hold");
        yield return new TestCaseData(ProfileActionKind.MultiAction, one, ProfileActionKind.MultiAction).SetArgDisplayNames("Multi Action, one step left");
        yield return new TestCaseData(ProfileActionKind.MultiAction, turns, ProfileActionKind.MultiActionSwitch).SetArgDisplayNames("Multi Action, turns");
        yield return new TestCaseData(ProfileActionKind.MultiAction, hold, ProfileActionKind.KeyLogic).SetArgDisplayNames("Multi Action, hold");
        yield return new TestCaseData(ProfileActionKind.MultiActionSwitch, turns with { Hold = [B] }, ProfileActionKind.Workflow).SetArgDisplayNames("switch, hold");
        yield return new TestCaseData(ProfileActionKind.MultiActionSwitch, steps, ProfileActionKind.MultiAction).SetArgDisplayNames("switch, no turns");
        yield return new TestCaseData(ProfileActionKind.KeyLogic, one, ProfileActionKind.KeyLogic).SetArgDisplayNames("Key Logic, only a press");
        yield return new TestCaseData(ProfileActionKind.KeyLogic, turns, ProfileActionKind.MultiActionSwitch).SetArgDisplayNames("Key Logic, turns");
    }

    [TestCaseSource(nameof(Kinds))]
    public void KindFrom_WhatTheControlWas_KeepsItWhileItCan(ProfileActionKind? before, KeyList list, ProfileActionKind expected)
    {
        // Act
        var kind = list.KindFrom(before);

        // Assert
        Assert.That(kind, Is.EqualTo(expected));
    }
}
