using System.Text.Json.Nodes;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using DeckHost.Core.Profiles;

namespace DeckHost.Tests;

/// <summary>What the local API can tell without changing anything: dry runs, uses of a variable, plugin settings.</summary>
public sealed class ApiLookingTests
{
    private const string Device = "device";
    private const string Layout = "layout";
    private const string Key = "key.0";
    private const string Variable = "key7_count";
    private const string VariableSetting = "variable";

    private static readonly ActionReference Shutdown = new("p", "P", "shutdown", "Shut down", InputCapabilities.None, OutputCapabilities.None);

    private static ActionSettings Settings(params (string Key, string Value)[] settings) => new(settings.ToDictionary(static pair => pair.Key, static pair => pair.Value));

    private static WorkflowNode Node(string id, string kind, params (string Key, string Value)[] settings) => new(id, kind) { Settings = Settings(settings) };

    private static ControlBinding On(string control, Workflow workflow) =>
        new(control, ProfileActionKind.Workflow, new ActionReference("p", "P", "workflow", "Workflow", InputCapabilities.None, OutputCapabilities.None), new ControlAppearance(), []) { Workflow = workflow };

    /// <summary>Pressed → count + 1 → over 2? → shut down.</summary>
    private static Workflow CountThenShutDown => new()
    {
        Nodes =
        [
            Node("when", WorkflowNodeKinds.Trigger, (WorkflowKeys.On, WorkflowTriggers.Tap)),
            Node("add", WorkflowNodeKinds.SetVariable, (WorkflowKeys.Name, Variable), (WorkflowKeys.Operation, WorkflowKeys.Add), (WorkflowKeys.Value, "1")),
            Node("wait", WorkflowNodeKinds.Wait, (WorkflowKeys.Milliseconds, "600000")),
            Node("over", WorkflowNodeKinds.If, (WorkflowKeys.Check, WorkflowKeys.CheckExpression), (WorkflowKeys.Expression, $"[{Variable}] > 2")),
            new("off", WorkflowNodeKinds.Action) { Action = Shutdown },
        ],
        Links = [new("when", WorkflowPorts.Next, "add"), new("add", WorkflowPorts.Next, "wait"), new("wait", WorkflowPorts.Next, "over"), new("over", WorkflowPorts.Yes, "off")],
    };

    private static ApiTestResult Try(ControlBinding binding, string input, params KeyValuePair<string, object?>[] variables) =>
        DryRun.Run(new DeviceProfile(Layout, "Work", Device, [binding]), binding, input, variables, static _ => null);

    [Test]
    public void DryRun_WorkflowPressed_SaysWhatWouldRunAndChange()
    {
        // Act
        var result = Try(On(Key, CountThenShutDown), ApiInputs.Press, new KeyValuePair<string, object?>(VariableKeys.UserVariable(Variable), "2"));

        // Assert
        Assert.That(result.Actions, Is.EqualTo(new[] { new ApiTestAction("p:shutdown", "Shut down", ApiInputs.Press) }));
        Assert.That(result.Variables, Is.EqualTo(new[] { new ApiTestVariable(Variable, WorkflowKeys.ScopeGlobal, "2", "3") }));
    }

    [Test]
    public void DryRun_ConditionNotMet_RunsNoAction()
    {
        // Act
        var result = Try(On(Key, CountThenShutDown), ApiInputs.Press);

        // Assert
        Assert.That(result.Actions, Is.Empty);
    }

    [Test]
    public void DryRun_InputTheWorkflowDoesNotListenTo_SaysWhatItWaitsFor()
    {
        // Act
        var result = Try(On(Key, CountThenShutDown), ApiInputs.TurnLeft);

        // Assert
        Assert.That(result.Note, Does.Contain(WorkflowTriggers.Tap));
        Assert.That(result.Steps, Is.Empty);
    }

    [Test]
    public void DryRun_PlainAction_SaysThatItWouldGetTheInput()
    {
        // Arrange
        var binding = new ControlBinding(Key, ProfileActionKind.Single, Shutdown, new ControlAppearance(), []);

        // Act
        var result = Try(binding, ApiInputs.Hold);

        // Assert
        Assert.That(result.Actions, Is.EqualTo(new[] { new ApiTestAction("p:shutdown", "Shut down", ApiInputs.Hold) }));
    }

    [Test]
    public void DryRun_SwitchAtItsSecondSet_RunsThatSet()
    {
        // Arrange
        var first = Shutdown with { ActionId = "first" };
        var second = Shutdown with { ActionId = "second" };
        var binding = new ControlBinding(Key, ProfileActionKind.MultiActionSwitch, Shutdown, new ControlAppearance(),
            [new MultiActionStep(0, first) { Group = StepGroups.First }, new MultiActionStep(1, second) { Group = StepGroups.Second }]);

        // Act
        var result = Try(binding, ApiInputs.Press, new KeyValuePair<string, object?>(VariableKeys.For(Device, Key, VariableKeys.SwitchState), StepGroups.Second));

        // Assert
        Assert.That(result.Actions.Select(static action => action.Action), Is.EqualTo(new[] { "p:second" }));
    }

    [Test]
    public void DryRun_UnknownInput_IsRefused()
    {
        // Act
        var refusal = Assert.Throws<ApiException>(() => Try(On(Key, CountThenShutDown), "smash"));

        // Assert
        Assert.That(refusal!.Message, Does.Contain(ApiInputs.Press));
    }

    private static IReadOnlyList<ApiVariableUse> UsesOf(string key, params ControlBinding[] bindings) =>
        VariableUses.Find(key, [new DeviceProfile(Layout, "Work", Device, bindings)], [], static _ => [VariableSetting]);

    [Test]
    public void FindUses_WorkflowThatAddsAndChecks_FindsBothNodes()
    {
        // Act
        var uses = UsesOf(VariableKeys.UserVariable(Variable.ToUpperInvariant()), On(Key, CountThenShutDown));

        // Assert
        Assert.That(uses.Select(static use => (use.Control, use.Node, use.Sets)), Is.EqualTo(new[] { (Key, "add", true), (Key, "over", false) }));
    }

    [Test]
    public void FindUses_SameNameInAnotherScope_IsNotAUse()
    {
        // Act
        var uses = UsesOf(VariableKeys.ProfileVariable(Layout, Variable), On(Key, CountThenShutDown));

        // Assert
        Assert.That(uses, Is.Empty);
    }

    [Test]
    public void FindUses_ProfileVariableInAnExpression_IsFound()
    {
        // Arrange
        var workflow = new Workflow { Nodes = [Node("pick", WorkflowNodeKinds.Switch, (WorkflowKeys.Expression, $"[profile:{Variable}] % 3"))] };

        // Act
        var uses = UsesOf(VariableKeys.ProfileVariable(Layout, Variable), On(Key, workflow));

        // Assert
        Assert.That(uses.Select(static use => use.Node), Is.EqualTo(new[] { "pick" }));
    }

    [Test]
    public void FindUses_SettingThatDoesNotCount_IsNotAUse()
    {
        // Arrange: the name is left over from when the node checked a variable.
        var workflow = new Workflow { Nodes = [Node("if", WorkflowNodeKinds.If, (WorkflowKeys.Check, WorkflowKeys.CheckTime), (WorkflowKeys.Name, Variable))] };

        // Act
        var uses = UsesOf(VariableKeys.UserVariable(Variable), On(Key, workflow));

        // Assert
        Assert.That(uses, Is.Empty);
    }

    [Test]
    public void FindUses_ActionWithAVariableSetting_IsFound()
    {
        // Arrange
        var action = Shutdown with { Settings = Settings((VariableSetting, Variable)) };

        // Act
        var uses = UsesOf(VariableKeys.UserVariable(Variable), new ControlBinding(Key, ProfileActionKind.Single, action, new ControlAppearance(), []));

        // Assert
        Assert.That(uses.Select(static use => use.Control), Is.EqualTo(new[] { Key }));
    }

    [Test]
    public void FindUses_SharedWorkflow_SaysWhichOne()
    {
        // Act
        var uses = VariableUses.Find(VariableKeys.UserVariable(Variable), [], [new ApiSharedWorkflowSource("Count", CountThenShutDown)], static _ => []);

        // Assert
        Assert.That(uses.Select(static use => use.SharedWorkflow), Is.EqualTo(new[] { "Count", "Count" }));
    }

    [TestCase("""{"accessToken":"abc"}""", """{"accessToken":"(hidden)"}""")]
    [TestCase("""{"entity":"light.desk","nested":{"password":"x"}}""", """{"entity":"light.desk","nested":{"password":"(hidden)"}}""")]
    [TestCase("""{"url":"https://me:pass@home.local"}""", """{"url":"(hidden)"}""")]
    [TestCase("""{"data":"{\"apiKey\":\"x\",\"on\":true}"}""", """{"data":{"apiKey":"(hidden)","on":true}}""")]
    [TestCase("""{"password":""}""", """{"password":""}""")]
    public void HideSecrets_PluginSettings_KeepsTheRest(string settings, string expected)
    {
        // Act
        var visible = ApiSecrets.Hide(JsonNode.Parse(settings)!.AsObject());

        // Assert
        Assert.That(JsonNode.DeepEquals(visible, JsonNode.Parse(expected)), Is.True, visible.ToJsonString());
    }

    [Test]
    public void BackUpNow_Twice_KeepsBothNextToTodaysBackup()
    {
        // Arrange
        var folder = Directory.CreateTempSubdirectory("deckhost-backups-").FullName;
        var store = new ProfileStore(Path.Combine(folder, "profiles.json"));
        store.Save(new ProfileDocument(ProfileDocument.CurrentVersion, null, []));
        store.BackUp();

        // Act
        var first = store.BackUpNow();
        Thread.Sleep(2);
        var second = store.BackUpNow();

        // Assert
        Assert.That(store.ListBackups().Select(static file => file.Name), Is.SupersetOf(new[] { first!.Name, second!.Name }));
        Assert.That(store.ListBackups(), Has.Count.EqualTo(3));
        Directory.Delete(folder, recursive: true);
    }
}
