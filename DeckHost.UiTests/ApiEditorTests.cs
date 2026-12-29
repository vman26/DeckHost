using Avalonia.Headless.NUnit;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;

namespace DeckHost.UiTests;

/// <summary>Changes the local API makes through the editor.</summary>
public sealed class ApiEditorTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string Counter = SystemPluginSet.BuiltInPluginId + ":builtin.counter";
    private const string WebRequest = SystemPluginSet.SystemControlsPluginId + ":system.http";
    private const string StepSetting = "step";
    private const string StepValue = "5";
    private const int Conflict = 409;
    private const int BadRequest = 400;

    private static ApiControlChange CounterChange => new() { Action = Counter, Settings = new Dictionary<string, string> { [StepSetting] = StepValue }, Text = "Mine" };

    private static ApiException Refusal(AsyncTestDelegate change) => Assert.ThrowsAsync<ApiException>(change)!;

    [AvaloniaTest]
    public async Task SetControlAsync_EmptyKeyOnTheShownLayout_PutsTheActionThereAndCanBeUndone()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;

        // Act
        await main.SetControlAsync(editor.Shown, FirstKey, CounterChange);
        var binding = main.SelectedProfile!.GetModel(FirstKey);
        main.Undo();

        // Assert
        Assert.That(binding!.Action.EffectiveSettings.Get(StepSetting), Is.EqualTo(StepValue));
        Assert.That(binding.Appearance.Text, Is.EqualTo("Mine"));
        Assert.That(main.SelectedProfile!.GetModel(FirstKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task SetControlAsync_KeyWithAnotherAction_IsRefusedUntilReplaceIsAsked()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        await main.SetControlAsync(editor.Shown, FirstKey, CounterChange);
        var change = new ApiControlChange { Action = SystemPluginSet.BuiltInPluginId + ":builtin.page" };

        // Act
        var refusal = Refusal(() => main.SetControlAsync(editor.Shown, FirstKey, change));
        var result = await main.SetControlAsync(editor.Shown, FirstKey, change with { Replace = true });

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(Conflict));
        Assert.That(result.Before!.Action, Is.EqualTo(Counter));
    }

    [AvaloniaTest]
    public async Task SetControlAsync_OnlyAText_KeepsTheActionAndItsSettings()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        await main.SetControlAsync(editor.Shown, FirstKey, CounterChange);

        // Act
        var result = await main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange { Text = "Other" });

        // Assert
        Assert.That(result.Control!.Settings![StepSetting], Is.EqualTo(StepValue));
        Assert.That(result.Control.Text, Is.EqualTo("Other"));
    }

    [AvaloniaTest]
    public async Task SetControlAsync_UnknownSetting_IsRefusedWithTheRealOnes()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var refusal = Refusal(() => editor.Main.SetControlAsync(editor.Shown, FirstKey, CounterChange with { Settings = new Dictionary<string, string> { ["nope"] = "1" } }));

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(BadRequest));
        Assert.That(refusal.Message, Does.Contain(StepSetting));
    }

    [AvaloniaTest]
    public async Task SetControlAsync_SecretSetting_IsHiddenAndKeptWhenSentBack()
    {
        // Arrange
        const string Headers = "headers";
        const string Secret = "Authorization: Bearer abc";
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        var set = await main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange { Action = WebRequest, Settings = new Dictionary<string, string> { [Headers] = Secret } });

        // Act
        await main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange { Settings = set.Control!.Settings });

        // Assert
        Assert.That(set.Control.Settings![Headers], Is.EqualTo(ApiText.Hidden));
        Assert.That(main.SelectedProfile!.GetModel(FirstKey)!.Action.EffectiveSettings.Get(Headers), Is.EqualTo(Secret));
    }

    [AvaloniaTest]
    public async Task SetControlAsync_FolderKey_IsRefused()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        var folder = main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.folder").Action;
        main.AssignActionToControl(main.ControlItems.First(static item => item.Id == FirstKey).Control, folder);

        // Act
        var set = Refusal(() => main.SetControlAsync(editor.Shown, FirstKey, CounterChange with { Replace = true }));
        var clear = Refusal(() => main.ClearControlAsync(editor.Shown, FirstKey));

        // Assert
        Assert.That(set.Status, Is.EqualTo(Conflict));
        Assert.That(clear.Status, Is.EqualTo(Conflict));
    }

    [AvaloniaTest]
    public async Task SetControlAsync_Workflow_IsLaidOutAndNotesALinkThatCannotBe()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var workflow = new ApiWorkflow(
            [
                new ApiWorkflowNode("n1", WorkflowNodeKinds.Trigger, new Dictionary<string, string> { [WorkflowKeys.On] = WorkflowTriggers.Webhook, [WorkflowKeys.Hook] = "door" }),
                new ApiWorkflowNode("n2", WorkflowNodeKinds.Action, Action: Counter),
            ],
            [new ApiWorkflowLink("n1", "n2"), new ApiWorkflowLink("n2", "n1")]);

        // Act
        var result = await editor.Main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange { Workflow = workflow });
        await editor.Host.WhenIdleAsync();
        var (listening, started) = await editor.Host.FireWebhookAsync("door", string.Empty);

        // Assert
        var saved = editor.Main.SelectedProfile!.GetModel(FirstKey)!.Workflow!;
        Assert.That(saved.Find("n2")!.X, Is.GreaterThan(saved.Find("n1")!.X));
        Assert.That(result.Note, Does.Contain("n2.next → n1"));
        Assert.That((listening, started), Is.EqualTo((1, 1)));
    }

    [AvaloniaTest]
    public async Task SetControlAsync_WorkflowWithoutATrigger_IsRefused()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var workflow = new ApiWorkflow([new ApiWorkflowNode("n1", WorkflowNodeKinds.Action, Action: Counter)], []);

        // Act
        var refusal = Refusal(() => editor.Main.SetControlAsync(editor.Shown, FirstKey, new ApiControlChange { Workflow = workflow }));

        // Assert
        Assert.That(refusal.Status, Is.EqualTo(BadRequest));
    }

    [AvaloniaTest]
    public async Task CreateProfileAsync_ForAnotherDevice_ReachesTheHostAndTakesKeys()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;

        // Act
        var profile = await main.CreateProfileAsync(TestEditor.OtherDevice, "Editing");
        await main.SetControlAsync(profile.Id, SecondKey, CounterChange);
        await editor.Host.WhenIdleAsync();

        // Assert
        var stored = editor.Host.Profiles.Single(layout => layout.Id == profile.Id);
        Assert.That(stored.DeviceId, Is.EqualTo(TestEditor.OtherDevice));
        Assert.That(stored.Bindings.Single().ControlId, Is.EqualTo(SecondKey));
        Assert.That((await main.GetLayoutAsync(profile.Id)).Shown, Is.False);
    }

    [AvaloniaTest]
    public async Task AddPageAsync_ToTheEditedProfile_KeepsTheEditorWhereItIs()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var shown = editor.Shown;

        // Act
        var page = await editor.Main.AddPageAsync(shown, null);
        await editor.Main.SetControlAsync(page.Id, FirstKey, CounterChange);

        // Assert
        Assert.That(editor.Shown, Is.EqualTo(shown));
        Assert.That(page.Parent, Is.EqualTo(shown));
        Assert.That(editor.Main.FindLayout(page.Id)!.GetModel(FirstKey), Is.Not.Null);
    }

    [AvaloniaTest]
    public async Task GetActionsAsync_Always_LeavesOutFoldersAndMultiActions()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var actions = await editor.Main.GetActionsAsync();

        // Assert
        Assert.That(actions.Select(static action => action.Id), Has.Some.EqualTo(Counter).And.None.EndsWith("builtin.folder").And.None.EndsWith("builtin.workflow"));
    }

    [AvaloniaTest]
    public async Task SetControl_TextGivenAsASetting_SaysWhereTheTextGoes()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var change = new ApiControlChange { Action = Counter, Settings = new Dictionary<string, string> { ["text"] = "Coffee" } };

        // Act
        var problem = Assert.ThrowsAsync<ApiException>(() => editor.Main.SetControlAsync(editor.Shown, FirstKey, change));

        // Assert
        Assert.That(problem!.Message, Does.Contain("next to 'action'"));
    }
}
