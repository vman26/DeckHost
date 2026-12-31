using Avalonia.Headless.NUnit;
using DeckHost.App.ViewModels;

namespace DeckHost.UiTests;

/// <summary>The list behind Undo and Redo: what it shows, and taking several steps at once.</summary>
public sealed class UndoListTests
{
    private const string Key = "key.0";
    private const string OtherKey = "key.1";
    private const string Mute = "system.mic-mute";
    private const string Next = "media.next";
    private const string Lock = "system.lock";

    private static void Put(TestEditor editor, string controlId, string actionId) =>
        editor.Main.PlaceAction(
            editor.Main.ControlItems.First(item => item.Id == controlId).Control,
            editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(action => action.Id == actionId).Action);

    private static string? On(TestEditor editor, string controlId) => editor.Main.SelectedProfile!.GetModel(controlId)?.Action.ActionId;

    /// <summary>Mute on the first key, Next on the second, then Lock instead of Mute, a minute apart.</summary>
    private static async Task<TestEditor> OpenWithThreeStepsAsync()
    {
        var editor = await TestEditor.OpenAsync();
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        editor.Main.UndoClock = () => now;
        Put(editor, Key, Mute);
        now += TimeSpan.FromMinutes(1);
        Put(editor, OtherKey, Next);
        now += TimeSpan.FromMinutes(1);
        Put(editor, Key, Lock);
        return editor;
    }

    [AvaloniaTest]
    public async Task UndoSteps_AfterThreeChanges_ListsTheNewestFirstWithItsAge()
    {
        // Arrange
        await using var editor = await OpenWithThreeStepsAsync();

        // Act
        var steps = editor.Main.UndoSteps().Steps;

        // Assert
        Assert.That(steps.Select(static step => (step.Count, step.When)), Is.EqualTo(new[] { (1, "now"), (2, "1 min"), (3, "2 min") }));
        Assert.That(steps[1].Text, Does.StartWith("Putting").And.EndsWith("on Key 2"));
    }

    [AvaloniaTest]
    public async Task Mark_AStep_MarksEverythingUpToIt()
    {
        // Arrange
        await using var editor = await OpenWithThreeStepsAsync();
        var list = editor.Main.UndoSteps();

        // Act
        list.Mark(list.Steps[1]);

        // Assert
        Assert.That(list.Steps.Select(static step => step.IsMarked), Is.EqualTo(new[] { true, true, false }));
        Assert.That(list.Summary, Is.EqualTo("Undo 2 steps"));
    }

    [AvaloniaTest]
    public async Task Take_AStepOfTheUndoList_UndoesEverythingUpToIt()
    {
        // Arrange
        await using var editor = await OpenWithThreeStepsAsync();
        var list = editor.Main.UndoSteps();

        // Act
        list.Take(list.Steps[1]);

        // Assert
        Assert.That((On(editor, Key), On(editor, OtherKey)), Is.EqualTo((Mute, (string?)null)));
        Assert.That(editor.Main.RedoSteps().Steps, Has.Count.EqualTo(2));
    }

    [AvaloniaTest]
    public async Task Take_TheLastStepOfTheRedoList_BringsEverythingBack()
    {
        // Arrange
        await using var editor = await OpenWithThreeStepsAsync();
        editor.Main.Undo(3);
        var list = editor.Main.RedoSteps();

        // Act
        list.Take(list.Steps[^1]);

        // Assert
        Assert.That((On(editor, Key), On(editor, OtherKey)), Is.EqualTo((Lock, Next)));
        Assert.That(editor.Main.CanRedo, Is.False);
    }
}
