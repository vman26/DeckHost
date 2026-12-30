using System.Globalization;
using Avalonia.Headless.NUnit;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.UiTests;

/// <summary>The Automations page: the list of workflows, their switch, removing and making them, and when they ran.</summary>
public sealed class AutomationsTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string WorkflowName = "Go live";
    private const string Hook = "doorbell";

    private static Workflow Named(string? name, string trigger = WorkflowTriggers.Down) => new()
    {
        Name = name,
        Nodes = [new WorkflowNode("t", WorkflowNodeKinds.Trigger) { Settings = new ActionSettings([new(WorkflowKeys.On, trigger), new(WorkflowKeys.Hook, Hook)]) }, new WorkflowNode("w", WorkflowNodeKinds.Wait)],
        Links = [new WorkflowLink("t", WorkflowPorts.Next, "w")],
    };

    private static void Put(TestEditor editor, string controlId, Workflow workflow) =>
        editor.Main.ApplyBinding(controlId, new ControlBinding(controlId, ProfileActionKind.Workflow, WorkflowScaffold(editor), new ControlAppearance(), []) { Workflow = workflow });

    private static ActionReference WorkflowScaffold(TestEditor editor) =>
        editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.workflow").ToActionReference();

    private static AutomationsViewModel PageOf(TestEditor editor, WorkflowRuns? runs = null) => new(editor.Main, new VariablesViewModel(editor.Host), runs);

    [AvaloniaTest]
    public async Task Rows_AWorkflowAndAKeyWithAPlainList_ShowOnlyTheWorkflow()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, FirstKey, Named(WorkflowName));
        Put(editor, SecondKey, Named("List") with { IsKeyList = true });

        // Act
        var page = PageOf(editor);

        // Assert
        Assert.That(page.Rows.Select(static row => (row.Name, row.Steps, row.StartedBy)), Is.EqualTo(new[] { (WorkflowName, "Wait 500 ms", "Key 1 on Default · " + TestEditor.EditedDevice) }));
    }

    [AvaloniaTest]
    public async Task Rows_AWebhookStartsIt_SaysThatInsteadOfTheKey()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, FirstKey, Named(WorkflowName, WorkflowTriggers.Webhook));

        // Act
        var row = PageOf(editor).Rows.Single();

        // Assert
        Assert.That(row.StartedBy, Is.EqualTo($"When webhook {Hook} is called"));
    }

    [AvaloniaTest]
    public async Task IsOn_TurnedOff_KeepsTheWorkflowAndCanBeUndone()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, FirstKey, Named(WorkflowName));

        // Act
        PageOf(editor).Rows.Single().IsOn = false;
        var off = editor.Main.SelectedProfile!.GetModel(FirstKey)!.Workflow;
        editor.Main.UndoCommand.Execute(null);

        // Assert
        Assert.That(off, Is.EqualTo(Named(WorkflowName) with { IsOff = true }));
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey)!.Workflow!.IsOff, Is.False);
    }

    [AvaloniaTest]
    public async Task Open_AWorkflowOfAnotherDevice_OpensItAndKeepsTheShownDevice()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        main.PickedDevice = main.DeviceChoices.First(static choice => choice.Id == TestEditor.OtherDevice);
        Put(editor, FirstKey, Named(WorkflowName));
        main.PickedDevice = main.DeviceChoices.First(static choice => choice.Id == TestEditor.EditedDevice);
        WorkflowEditorViewModel? opened = null;
        main.WorkflowEditorRequested += workflow => opened = workflow;

        // Act
        var page = PageOf(editor);
        page.Rows.Single().Open();
        opened!.WorkflowName = "Renamed";
        page.Refresh();

        // Assert
        Assert.That((opened.DeviceId, main.SelectedDevice!.Id, page.Rows.Single().Name), Is.EqualTo((TestEditor.OtherDevice, TestEditor.EditedDevice, "Renamed")));
    }

    [AvaloniaTest]
    public async Task Delete_ASharedWorkflow_CanBePutBack()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.SaveSharedWorkflow(Named(WorkflowName));
        var page = PageOf(editor);

        // Act
        page.Rows.Single().Delete();
        var after = page.Rows.Count;
        page.PutBackShared();

        // Assert
        Assert.That((after, page.Rows.Single().Name, page.HasDeletedShared), Is.EqualTo((0, WorkflowName, false)));
    }

    [AvaloniaTest]
    public async Task New_TheFirstKeyIsInUse_TakesTheNextOneAndOpensIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, FirstKey, Named(WorkflowName));
        WorkflowEditorViewModel? opened = null;
        editor.Main.WorkflowEditorRequested += workflow => opened = workflow;

        // Act
        PageOf(editor).New();

        // Assert
        Assert.That(opened?.Control.Id, Is.EqualTo(SecondKey));
    }

    [AvaloniaTest]
    public async Task New_EveryKeyIsInUse_SaysSoAndChangesNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, FirstKey, Named(WorkflowName));
        Put(editor, SecondKey, Named(WorkflowName));
        var page = PageOf(editor);

        // Act
        page.New();

        // Assert
        Assert.That((page.HasStatus, page.Rows.Count), Is.EqualTo((true, 2)));
    }

    [AvaloniaTest]
    public async Task LastRun_AfterARun_IsKeptForTheNextStart()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, FirstKey, Named(WorkflowName));
        await editor.Host.WhenIdleAsync();
        var path = Path.Combine(editor.Root, "workflow-runs.json");
        var never = PageOf(editor).Rows.Single().LastRun;

        // Act
        using (new WorkflowRuns(editor.Host, path))
        {
            editor.Host.SimulateInput(new DeviceInputEvent(TestEditor.EditedDevice, FirstKey, InputCapabilities.Press, 1));
            await editor.Host.WhenIdleAsync();
        }

        using var runs = new WorkflowRuns(editor.Host, path);

        // Assert
        Assert.That(never, Is.EqualTo("Never"));
        Assert.That(runs.LastRun(editor.Shown, FirstKey), Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(1)));
    }

    [TestCase(0, "Today ")]
    [TestCase(1, "Yesterday ")]
    [TestCase(9, "")]
    public void When_DaysAgo_SaysItShortly(int daysAgo, string start)
    {
        // Arrange
        var now = new DateTimeOffset(new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Local));
        var at = now.AddDays(-daysAgo);

        // Act
        var text = AutomationsViewModel.When(at, now);

        // Assert
        Assert.That(text, Is.EqualTo(start + at.LocalDateTime.ToString(daysAgo > 1 ? "d" : "t", CultureInfo.CurrentCulture)));
    }

    [AvaloniaTest]
    public async Task LayoutsChanged_AKeyIsEdited_TellsTheOpenPage()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var told = 0;
        editor.Main.LayoutsChanged += () => told++;

        // Act
        Put(editor, FirstKey, Named(WorkflowName));

        // Assert
        Assert.That(told, Is.GreaterThan(0));
    }
}
