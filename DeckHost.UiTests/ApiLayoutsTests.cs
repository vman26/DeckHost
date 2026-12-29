using System.Net.Http;
using System.Text.Json;
using Avalonia.Headless.NUnit;
using DeckHost.App.Assistant;
using DeckHost.App.Mcp;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using DeckHost.Core.Icons;
using ModelContextProtocol.Protocol;

namespace DeckHost.UiTests;

/// <summary>The local API's changes to layouts, places, parts of a workflow, variables and backups, in the real editor.</summary>
public sealed class ApiLayoutsTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string Counter = SystemPluginSet.BuiltInPluginId + ":builtin.counter";
    private const string Clock = SystemPluginSet.BuiltInPluginId + ":builtin.clock";
    private const string RunCommand = SystemPluginSet.SystemControlsPluginId + ":system.command";
    private const string Variable = "taps";
    private const int Conflict = 409;
    private const int BadRequest = 400;

    private static ApiControlChange Put(string action) => new() { Action = action };

    private static ApiException Refusal(AsyncTestDelegate change) => Assert.ThrowsAsync<ApiException>(change)!;

    private static ApiControlChange CountingWorkflow => new()
    {
        Workflow = new ApiWorkflow(
            [
                new ApiWorkflowNode("when", WorkflowNodeKinds.Trigger, new Dictionary<string, string> { [WorkflowKeys.On] = WorkflowTriggers.Down }),
                new ApiWorkflowNode("add", WorkflowNodeKinds.SetVariable, new Dictionary<string, string> { [WorkflowKeys.Name] = Variable, [WorkflowKeys.Operation] = WorkflowKeys.Add, [WorkflowKeys.Value] = "1" }),
            ],
            [new ApiWorkflowLink("when", "add")]),
    };

    private static InProcessDeckApi ApiOf(TestEditor editor, ApiIcons? icons = null) =>
        new(new LocalApi(editor.Host, editor.Main, static () => new LocalApiSettings(), "1.0", icons));

    private static string TextOf(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    // ---------------------------------------------------------------- layouts

    [AvaloniaTest]
    public async Task ChangeLayoutAsync_NameAndPosition_RenamesAndMovesTheProfile()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var first = editor.Shown;
        var second = await editor.Main.CreateProfileAsync(TestEditor.EditedDevice, "Games");

        // Act
        await editor.Main.ChangeLayoutAsync(second.Id, new ApiLayoutChange("Play", 1));

        // Assert
        Assert.That(editor.Main.Profiles.Select(static profile => (profile.Id, profile.Name)).First(), Is.EqualTo((second.Id, "Play")));
        Assert.That(editor.Main.Profiles[1].Id, Is.EqualTo(first));
    }

    [AvaloniaTest]
    public async Task ChangeLayoutAsync_SecondPageToPageThree_ChangesTheOrder()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var second = await editor.Main.AddPageAsync(editor.Shown, "B");
        var third = await editor.Main.AddPageAsync(editor.Shown, "C");

        // Act
        await editor.Main.ChangeLayoutAsync(second.Id, new ApiLayoutChange(null, 3));

        // Assert
        Assert.That(editor.Main.SelectedProfile!.PageLayouts.Select(static page => page.Id), Is.EqualTo(new[] { editor.Shown, third.Id, second.Id }));
    }

    [AvaloniaTest]
    public async Task ChangeLayoutAsync_NameThatIsTaken_IsRefused()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var second = await editor.Main.CreateProfileAsync(TestEditor.EditedDevice, "Games");

        // Act
        var refusal = Refusal(() => editor.Main.ChangeLayoutAsync(second.Id, new ApiLayoutChange(editor.Main.SelectedProfile!.Name, null)));

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(Conflict));
    }

    [AvaloniaTest]
    public async Task CopyLayoutAsync_ProfileOfAnotherDeviceWithAPage_CopiesBoth()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var profile = await editor.Main.CreateProfileAsync(TestEditor.OtherDevice, "Games");
        var page = await editor.Main.AddPageAsync(profile.Id, "Two");
        await editor.Main.SetControlAsync(page.Id, SecondKey, Put(Clock));

        // Act
        var copy = await editor.Main.CopyLayoutAsync(profile.Id, null);
        await editor.Host.WhenIdleAsync();

        // Assert
        var copiedPage = editor.Host.Profiles.Single(layout => layout.ParentId == copy.Id);
        Assert.That(copy.Name, Is.EqualTo("Games 2"));
        Assert.That(copiedPage.Id, Is.Not.EqualTo(page.Id));
        Assert.That(copiedPage.Bindings.Select(static binding => binding.ControlId), Is.EqualTo(new[] { SecondKey }));
    }

    [AvaloniaTest]
    public async Task CopyLayoutAsync_Page_MakesAnotherPageOfTheProfile()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var page = await editor.Main.AddPageAsync(editor.Shown, "Two");
        await editor.Main.SetControlAsync(page.Id, FirstKey, Put(Clock));

        // Act
        var copy = await editor.Main.CopyLayoutAsync(page.Id, "Three");

        // Assert
        var copied = editor.Main.SelectedProfile!.PageLayouts[^1];
        Assert.That((copied.Id, copied.Name, copied.BindingCount), Is.EqualTo((copy.Id, "Three", 1)));
    }

    [AvaloniaTest]
    public async Task DeleteLayoutAsync_LastProfile_IsRefused()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        foreach (var other in editor.Main.Profiles.Where(profile => profile.Id != editor.Shown).ToList())
        {
            await editor.Main.DeleteLayoutAsync(other.Id);
        }

        // Act
        var refusal = Refusal(() => editor.Main.DeleteLayoutAsync(editor.Shown));

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(Conflict));
    }

    [AvaloniaTest]
    public async Task DeleteLayoutAsync_ProfileWhosePageIsShown_ShowsAnotherProfile()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var deleted = editor.Main.SelectedProfile!;
        editor.Main.AddPage();

        // Act
        await editor.Main.DeleteLayoutAsync(deleted.Id);

        // Assert
        Assert.That(editor.Main.Profiles, Does.Not.Contain(deleted));
        Assert.That(editor.Main.Profiles, Does.Contain(editor.Main.SelectedProfile));
    }

    [AvaloniaTest]
    public async Task DeleteLayoutAsync_Folder_TakesItsKeyOffToo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var folder = MakeFolder(editor.Main);

        // Act
        await editor.Main.DeleteLayoutAsync(folder.Id);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey), Is.Null);
        Assert.That(editor.Main.SelectedProfile.Layouts, Is.Empty);
    }

    [AvaloniaTest]
    public async Task ChangeLayoutAsync_FolderName_IsOnItsKeyToo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var folder = MakeFolder(editor.Main);

        // Act
        await editor.Main.ChangeLayoutAsync(folder.Id, new ApiLayoutChange("Lights", null));

        // Assert
        Assert.That(folder.Name, Is.EqualTo("Lights"));
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey)!.Action.EffectiveSettings.Get(FolderAction.NameKey), Is.EqualTo("Lights"));
    }

    private static ProfileItemViewModel MakeFolder(MainViewModel main)
    {
        var folder = main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.folder").Action;
        main.AssignActionToControl(main.ControlItems.First(static item => item.Id == FirstKey).Control, folder);
        return main.SelectedProfile!.Layouts.Single();
    }

    [AvaloniaTest]
    public async Task RestoreBackupAsync_AfterADelete_BringsTheProfileBack()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(saves: true);
        var games = await editor.Main.CreateProfileAsync(TestEditor.EditedDevice, "Games");
        await editor.Main.SetControlAsync(games.Id, SecondKey, Put(Clock));
        await editor.Main.DeleteLayoutAsync(games.Id);
        var backup = (await editor.Main.GetBackupsAsync())[0];

        // Act
        await editor.Main.RestoreBackupAsync(backup.Name);

        // Assert
        var restored = editor.Main.Profiles.Single(static profile => profile.Name == "Games");
        Assert.That(restored.GetModel(SecondKey), Is.Not.Null);
    }

    // ---------------------------------------------------------------- moving

    [AvaloniaTest]
    public async Task MoveControlAsync_OntoATakenKey_SwapsInOneUndoStep()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter));
        await editor.Main.SetControlAsync(editor.Shown, SecondKey, Put(Clock));

        // Act
        var result = await editor.Main.MoveControlAsync(editor.Shown, FirstKey, new ApiMove(SecondKey));
        var swapped = (result.Source!.Action, result.Target!.Action);
        await editor.Main.UndoAsync(redo: false);

        // Assert
        Assert.That(result.Swapped, Is.True);
        Assert.That(swapped, Is.EqualTo((Clock, Counter)));
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey)!.Action.ActionId, Is.EqualTo("builtin.counter"));
    }

    [AvaloniaTest]
    public async Task MoveControlAsync_CopyToAnotherDevice_KeepsTheOriginal()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var there = await editor.Main.CreateProfileAsync(TestEditor.OtherDevice, "There");
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter));

        // Act
        var result = await editor.Main.MoveControlAsync(editor.Shown, FirstKey, new ApiMove(null, there.Id, Copy: true));

        // Assert
        Assert.That((result.Source!.Action, result.Target!.Action), Is.EqualTo((Counter, Counter)));
    }

    [AvaloniaTest]
    public async Task MoveControlAsync_CopyOverATakenKey_IsRefusedUntilReplaceIsAsked()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter));
        await editor.Main.SetControlAsync(editor.Shown, SecondKey, Put(Clock));
        var copy = new ApiMove(SecondKey, Copy: true);

        // Act
        var refusal = Refusal(() => editor.Main.MoveControlAsync(editor.Shown, FirstKey, copy));
        var result = await editor.Main.MoveControlAsync(editor.Shown, FirstKey, copy with { Replace = true });

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(Conflict));
        Assert.That(result.Target!.Action, Is.EqualTo(Counter));
    }

    // ---------------------------------------------------------------- parts of a workflow

    [AvaloniaTest]
    public async Task EditWorkflowAsync_AddsANode_LeavesTheOthersWhereTheyAre()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, CountingWorkflow);
        var before = editor.Main.SelectedProfile!.GetModel(FirstKey)!.Workflow!;
        var moved = before with { Nodes = [.. before.Nodes.Select(static node => node with { Y = node.Y + 300 })] };
        editor.Main.ApplyWorkflow(editor.Shown, FirstKey, moved);

        // Act
        await editor.Main.EditWorkflowAsync(editor.Shown, FirstKey, new ApiWorkflowEdit
        {
            Nodes = [new ApiWorkflowNode("rest", WorkflowNodeKinds.Wait, new Dictionary<string, string> { [WorkflowKeys.Milliseconds] = "50" })],
            Links = [new ApiWorkflowLink("add", "rest")],
        });

        // Assert
        var after = editor.Main.SelectedProfile.GetModel(FirstKey)!.Workflow!;
        Assert.That(after.Nodes.Take(2).Select(static node => (node.Id, node.X, node.Y)), Is.EqualTo(moved.Nodes.Select(static node => (node.Id, node.X, node.Y))));
        Assert.That(after.Find("rest")!.X, Is.GreaterThan(after.Find("add")!.X));
    }

    [AvaloniaTest]
    public async Task EditWorkflowAsync_OneSettingOfANode_KeepsItsOtherSettings()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, CountingWorkflow);

        // Act
        await editor.Main.EditWorkflowAsync(editor.Shown, FirstKey, new ApiWorkflowEdit { Nodes = [new ApiWorkflowNode("add", null, new Dictionary<string, string> { [WorkflowKeys.Value] = "5" })] });

        // Assert
        var settings = editor.Main.SelectedProfile!.GetModel(FirstKey)!.Workflow!.Find("add")!.EffectiveSettings;
        Assert.That((settings.Get(WorkflowKeys.Name), settings.Get(WorkflowKeys.Value)), Is.EqualTo((Variable, "5")));
    }

    [AvaloniaTest]
    public async Task EditWorkflowAsync_RemovesItsOnlyTrigger_IsRefused()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, CountingWorkflow);

        // Act
        var refusal = Refusal(() => editor.Main.EditWorkflowAsync(editor.Shown, FirstKey, new ApiWorkflowEdit { RemoveNodes = ["when"] }));

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(BadRequest));
    }

    // ---------------------------------------------------------------- look

    [AvaloniaTest]
    public async Task SetControlAsync_Look_ChangesOnlyWhatIsGiven()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter) with { Look = new ApiLook { TextSize = 20, Bold = true, TileFrom = "#112233" } });

        // Act
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange { Look = new ApiLook { TextPosition = "top", TextSize = 0 } });

        // Assert
        var appearance = editor.Main.SelectedProfile!.GetModel(FirstKey)!.Appearance;
        Assert.That(appearance.TextStyle, Is.EqualTo(new TextStyle(Bold: true, Vertical: TextVerticalAlignment.Top)));
        Assert.That(appearance.Tile!.From, Is.EqualTo("#112233"));
    }

    [TestCase(@"\\server\share\picture.png")]
    [TestCase("//server/share/picture.png")]
    [TestCase("picture.png")]
    [TestCase("/etc/passwd")]
    [AvaloniaTest]
    public async Task SetControlAsync_ImageThatIsNoPictureHere_IsRefused(string image)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var refusal = Refusal(() => editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter) with { Look = new ApiLook { Image = image } }));

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(BadRequest));
    }

    [AvaloniaTest]
    public async Task SetControl_IconOutsideTheLibrary_IsNotFound()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var outside = Path.Combine(editor.Root, "outside.svg");
        Directory.CreateDirectory(editor.Root);
        await File.WriteAllTextAsync(outside, "<svg/>");
        using var http = new HttpClient();
        var api = ApiOf(editor, new ApiIcons(new IconLibrary(Path.Combine(editor.Root, "icons")), new IconifyClient(http)));

        // Act
        var result = await api.CallAsync(HttpMethod.Put, $"layouts/{editor.Shown}/controls/{FirstKey}", new { action = Counter, look = new { icon = "../outside.svg" } });

        // Assert
        Assert.That(result.IsError, Is.True);
        Assert.That(TextOf(result), Does.Contain("There is no icon"));
    }

    // ---------------------------------------------------------------- variables and values

    [AvaloniaTest]
    public async Task DeleteVariable_StillUsed_IsRefusedUntilForced()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var api = ApiOf(editor);
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, CountingWorkflow);
        await api.CallAsync(HttpMethod.Put, $"variables/{Variable}", new { value = "1" });

        // Act
        var refused = await api.CallAsync(HttpMethod.Delete, $"variables/{Variable}");
        var forced = await api.CallAsync(HttpMethod.Delete, $"variables/{Variable}?force=true");

        // Assert
        Assert.That(TextOf(refused), Does.Contain(FirstKey));
        Assert.That(forced.IsError, Is.Not.True);
        Assert.That(editor.Host.Variables().Select(static info => info.Key), Does.Not.Contain(VariableKeys.UserVariable(Variable)));
    }

    [AvaloniaTest]
    public async Task SetVariable_ControlScope_IsListedWithItsControl()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var api = ApiOf(editor);

        // Act
        var result = await api.CallAsync(HttpMethod.Put, $"variables/{Variable}?scope=control&device={TestEditor.EditedDevice}&control={FirstKey}", new { value = "1" });

        // Assert
        var variable = JsonSerializer.Deserialize<ApiVariable>(TextOf(result), JsonSerializerOptions.Web);
        Assert.That(variable, Is.EqualTo(new ApiVariable(Variable, "1", "number", true, WorkflowKeys.ScopeControl, null, TestEditor.EditedDevice, FirstKey)));
    }

    [AvaloniaTest]
    public async Task ReadControl_CounterThatKeepsItsCountInAVariable_GivesBoth()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var api = ApiOf(editor);
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter) with { Settings = new Dictionary<string, string> { ["variable"] = Variable } });
        await api.CallAsync(HttpMethod.Put, $"variables/{Variable}", new { value = "41" });
        await api.CallAsync(HttpMethod.Post, $"devices/{TestEditor.EditedDevice}/controls/{FirstKey}/input");
        await editor.Host.WhenIdleAsync();

        // Act
        var values = await api.CallAsync(HttpMethod.Get, $"devices/{TestEditor.EditedDevice}/controls/{FirstKey}/values");

        // Assert
        Assert.That(TextOf(values), Does.Contain("\"counter\":\"42\""));
        Assert.That(editor.Host.Variables().Single(static info => info.Key == VariableKeys.UserVariable(Variable)).Value, Is.EqualTo("42"));
    }

    [AvaloniaTest]
    public async Task RunLog_AfterAWorkflowRan_HasItsSteps()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var api = ApiOf(editor);
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, CountingWorkflow);
        await api.CallAsync(HttpMethod.Post, $"devices/{TestEditor.EditedDevice}/controls/{FirstKey}/input");
        await editor.Host.WhenIdleAsync();

        // Act
        var log = await api.CallAsync(HttpMethod.Get, $"workflow-runs?control={FirstKey}");

        // Assert
        var steps = JsonSerializer.Deserialize<List<ApiRunStep>>(TextOf(log), JsonSerializerOptions.Web)!;
        Assert.That(steps.Select(static step => step.Kind), Is.EqualTo(new[] { "started", "node", "finished" }));
    }

    // ---------------------------------------------------------------- Ask DeckHost

    private static async Task<AssistantQuestion?> QuestionFor(TestEditor editor, string tool, object input)
    {
        var gate = new AssistantGate(ApiOf(editor), editor.Main.ControlName, editor.Main.LayoutTitle);
        return await gate.QuestionForAsync(tool, JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(static property => property.Name, static property => property.Value));
    }

    [AvaloniaTest]
    public async Task Gate_NewSettingsForACommandNode_AsksFirst()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange
        {
            Workflow = new ApiWorkflow([new ApiWorkflowNode("when", WorkflowNodeKinds.Trigger), new ApiWorkflowNode("run", WorkflowNodeKinds.Action, null, RunCommand)], [new ApiWorkflowLink("when", "run")]),
        });

        // Act
        var question = await QuestionFor(editor, "edit_workflow", new { layout = editor.Shown, control = FirstKey, nodes = new[] { new { id = "run", actionSettings = new { command = "format" } } } });

        // Assert
        Assert.That(question!.Details, Does.Contain("format"));
    }

    [AvaloniaTest]
    public async Task Gate_NewWaitForANode_DoesNotAsk()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, CountingWorkflow);

        // Act
        var question = await QuestionFor(editor, "edit_workflow", new { layout = editor.Shown, control = FirstKey, nodes = new[] { new { id = "add", settings = new { value = "2" } } } });

        // Assert
        Assert.That(question, Is.Null);
    }

    [AvaloniaTest]
    public async Task Gate_DeleteLayout_AsksWithItsName()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var question = await QuestionFor(editor, "delete_layout", new { layout = editor.Shown });

        // Assert
        Assert.That(question!.Text, Does.Contain(editor.Main.SelectedProfile!.Name));
    }

    [AvaloniaTest]
    public async Task TakeBack_CopyRenameAndMove_LeavesTheDeckAsItWas()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, Put(Counter));
        var names = editor.Main.Profiles.Select(static profile => profile.Name).ToList();
        var log = new DeckChangeLog();
        var logged = editor.Main.EditorFor(() => log);
        await logged.CopyLayoutAsync(editor.Shown, "Copy");
        await logged.ChangeLayoutAsync(editor.Shown, new ApiLayoutChange("Other", null));
        await logged.MoveControlAsync(editor.Shown, FirstKey, new ApiMove(SecondKey));

        // Act
        var left = editor.Main.TakeBack(log);

        // Assert
        Assert.That(left, Is.Zero);
        Assert.That(editor.Main.Profiles.Select(static profile => profile.Name), Is.EqualTo(names));
        Assert.That((editor.Main.SelectedProfile!.GetModel(FirstKey) is not null, editor.Main.SelectedProfile!.GetModel(SecondKey) is null), Is.EqualTo((true, true)));
    }
}
