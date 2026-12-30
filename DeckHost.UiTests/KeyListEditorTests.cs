using Avalonia.Headless.NUnit;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.UiTests;

/// <summary>"What it does" as one list in Setup: adding, taking turns, dropping an action on a place, and what it is saved as.</summary>
public sealed class KeyListEditorTests
{
    private const string Key = "key.0";
    private const string OtherKey = "key.1";
    private const string Knob = "encoder.0";
    private const string Mute = "system.mic-mute";
    private const string Next = "media.next";
    private const string Lock = "system.lock";
    private const string Counter = "builtin.counter";
    private const string Folder = "builtin.folder";
    private const string Volume = "media.volume-knob";

    private static IDeckAction Action(TestEditor editor, string id) =>
        editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(action => action.Id == id).Action;

    private static ControlCustomizationViewModel Put(TestEditor editor, string controlId, string actionId)
    {
        var control = editor.Main.ControlItems.First(item => item.Id == controlId);
        editor.Main.PlaceAction(control.Control, Action(editor, actionId));
        return editor.Main.Editor!;
    }

    private static ControlBinding? Saved(TestEditor editor, string controlId = Key) => editor.Main.SelectedProfile!.GetModel(controlId);

    private static IEnumerable<string> Names(ControlCustomizationViewModel setup, KeyRow row) => setup.RowOf(row).Steps.Select(static step => step.Action.Id);

    [AvaloniaTest]
    public async Task Editor_APlainAction_IsAListWithThatActionUnderPress()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var setup = Put(editor, Key, Mute);

        // Assert
        Assert.That((setup.IsList, setup.IsOneAction), Is.EqualTo((true, true)));
        Assert.That(setup.Rows.Where(static row => row.IsVisible).Select(static row => row.Title), Is.EqualTo(new[] { "Press", "Press twice", "Hold" }));
        Assert.That(Names(setup, KeyRow.Press), Is.EqualTo(new[] { Mute }));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_HoldNextToAPlainAction_KeepsShowingThatAction()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Hold, Action(editor, Next));

        // Assert
        var list = KeyList.Of(Saved(editor)!)!;
        Assert.That((list.Press[0].Action.ActionId, list.Hold[0].Action.ActionId), Is.EqualTo((Mute, Next)));
        Assert.That(WorkflowDisplay.ForDrawing(Saved(editor)!).Action.ActionId, Is.EqualTo(Mute));
    }

    [AvaloniaTest]
    public async Task Editor_AKeySelectedAgain_ShowsTheSameList()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Lock));
        editor.Main.PlaceOnKey(KeyPlace.PressTwice, Action(editor, Next));

        // Act
        editor.Main.SelectedControl = editor.Main.ControlItems.First(static item => item.Id == OtherKey);
        editor.Main.SelectedControl = editor.Main.ControlItems.First(static item => item.Id == Key);
        var setup = editor.Main.Editor!;

        // Assert
        Assert.That((setup.IsList, setup.IsWorkflow, setup.ShowsReleaseHint), Is.EqualTo((true, false, true)));
        Assert.That(Names(setup, KeyRow.Press), Is.EqualTo(new[] { Mute, Lock }));
        Assert.That(Names(setup, KeyRow.PressTwice), Is.EqualTo(new[] { Next }));
    }

    [AvaloniaTest]
    public async Task RemoveStep_TheOnlyOtherStep_MakesItAPlainActionAgain()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Hold, Action(editor, Next));

        // Act
        setup.RowOf(KeyRow.Hold).Steps[0].RemoveCommand.Execute(null);

        // Assert
        Assert.That((Saved(editor)!.ActionKind, Saved(editor)!.Action.ActionId), Is.EqualTo((ProfileActionKind.Single, Mute)));
    }

    [AvaloniaTest]
    public async Task RemoveStep_TheLastAction_EmptiesTheControlAndOffersUndo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);

        // Act
        setup.Steps[0].RemoveCommand.Execute(null);

        // Assert
        Assert.That(Saved(editor), Is.Null);
        Assert.That(editor.Main.UndoOffer, Is.Not.Empty);
    }

    [AvaloniaTest]
    public async Task TakesTurns_TurnedOn_PutsTheLaterStepsInTheSecondPress()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Next));

        // Act
        setup.TakesTurns = true;

        // Assert
        Assert.That(Saved(editor)!.ActionKind, Is.EqualTo(ProfileActionKind.MultiActionSwitch));
        Assert.That(Saved(editor)!.Steps.Select(static step => (step.Action.ActionId, step.Group)), Is.EqualTo(new[] { (Mute, StepGroups.First), (Next, StepGroups.Second) }));
        Assert.That(setup.RowOf(KeyRow.SecondPress).HasTitleField, Is.True);
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_PressWhenThereIsOne_ReplacesOnlyThatAndCanBeUndone()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Hold, Action(editor, Next));

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Press, Action(editor, Lock));
        var replaced = KeyList.Of(Saved(editor)!)!;
        editor.Main.UndoCommand.Execute(null);

        // Assert
        Assert.That((replaced.Press[0].Action.ActionId, replaced.Hold[0].Action.ActionId), Is.EqualTo((Lock, Next)));
        Assert.That(KeyList.Of(Saved(editor)!)!.Press[0].Action.ActionId, Is.EqualTo(Mute));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_HoldOnAnEmptyKey_LeavesThePressEmpty()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.RemoveAssignment(Key);
        editor.Main.SelectedControl = editor.Main.ControlItems.First(static item => item.Id == Key);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Hold, Action(editor, Lock));

        // Assert
        var setup = editor.Main.Editor!;
        Assert.That((setup.RowOf(KeyRow.Press).IsEmpty, Names(setup, KeyRow.Hold).Single()), Is.EqualTo((true, Lock)));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_PressTwiceOnACounter_KeepsResettingWhenHeld()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Counter);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.PressTwice, Action(editor, Next));

        // Assert
        var hold = KeyList.Of(Saved(editor)!)!.Hold;
        Assert.That(hold.Select(static step => (step.Action.ActionId, step.AsLongPress)), Is.EqualTo(new[] { (Counter, true) }));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_HoldOnAKnob_KeepsTurning()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        Put(editor, Knob, Volume);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.PressTwice, Action(editor, Next));

        // Assert
        Assert.That(WorkflowEngine.TriggersOf(Saved(editor, Knob)!.Workflow), Is.SupersetOf(new[] { WorkflowTriggers.Tap, WorkflowTriggers.RotateLeft, WorkflowTriggers.RotateRight }));
        Assert.That(editor.Main.Editor!.RowOf(KeyRow.Press).Title, Is.EqualTo("Turn or press"));
    }

    [AvaloniaTest]
    public async Task Editor_AFolderKey_WorksAlone()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var setup = Put(editor, Key, Folder);

        // Assert
        Assert.That((setup.IsList, setup.WorksAlone, setup.IsFolder), Is.EqualTo((false, true, true)));
    }

    // ---------------------------------------------------------------- picking and dragging

    [AvaloniaTest]
    public async Task Pick_AfterAddUnderHold_PutsTheActionThere()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);
        setup.RowOf(KeyRow.Hold).AddCommand.Execute(null);
        var picking = editor.Main.IsPicking;

        // Act
        var picked = editor.Main.Pick(Action(editor, Lock));

        // Assert
        Assert.That((picking, picked, editor.Main.IsPicking), Is.EqualTo((true, true, false)));
        Assert.That(Names(setup, KeyRow.Hold), Is.EqualTo(new[] { Lock }));
    }

    [AvaloniaTest]
    public async Task DraggedAction_OverAKeyInUse_OffersEveryPlace()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);

        // Act
        editor.Main.DraggedAction = editor.Main.FindActionItem(Action(editor, Next));
        var places = editor.Main.DropPlaces.Select(static place => (place.Place, place.HasNow)).ToList();
        editor.Main.DraggedAction = null;

        // Assert
        Assert.That(places, Is.EqualTo(new[] { (KeyPlace.Press, true), (KeyPlace.Then, false), (KeyPlace.PressTwice, false), (KeyPlace.Hold, false) }));
        Assert.That(editor.Main.HasDropPlaces, Is.False);
    }

    [AvaloniaTest]
    public async Task DraggedAction_OverAFolderKey_OnlyOffersToReplaceIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Folder);

        // Act
        editor.Main.DraggedAction = editor.Main.FindActionItem(Action(editor, Next));

        // Assert
        Assert.That(editor.Main.DropPlaces.Select(static place => place.Place), Is.EqualTo(new[] { KeyPlace.Press }));
    }

    [AvaloniaTest]
    public async Task PlaceAction_OnAKeyWithSteps_ReplacesThemAndOffersUndo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Next));

        // Act
        Put(editor, Key, Lock);

        // Assert
        Assert.That((Saved(editor)!.ActionKind, Saved(editor)!.Action.ActionId), Is.EqualTo((ProfileActionKind.Single, Lock)));
        Assert.That(editor.Main.UndoOffer, Is.Not.Empty);
    }
}
