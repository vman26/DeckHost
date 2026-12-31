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

    // ---------------------------------------------------------------- actions that do two things

    private const string Timer = "builtin.timer";
    private const string Launch = "system.launch";
    private const string Minutes = "minutes";

    private static IEnumerable<(string, bool)> Things(IReadOnlyList<KeyListStep> steps) => steps.Select(static step => (step.Action.ActionId, step.AsLongPress));

    private static void Select(TestEditor editor, string controlId) =>
        editor.Main.SelectedControl = editor.Main.ControlItems.First(item => item.Id == controlId);

    [AvaloniaTest]
    public async Task Editor_ANewTimer_ShowsWhatPressAndHoldDo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var setup = Put(editor, Key, Timer);

        // Assert
        Assert.That(setup.Steps.Select(static step => (step.Row, step.Name)), Is.EqualTo(new[] { (KeyRow.Press, "Timer: Start or pause"), (KeyRow.Hold, "Timer: Reset") }));
        Assert.That((setup.IsOneAction, setup.ShowsReleaseHint, Saved(editor)!.ActionKind), Is.EqualTo((true, false, ProfileActionKind.Single)));
    }

    [AvaloniaTest]
    public async Task RemoveStep_TheResetOfATimer_LeavesHoldingWithoutOne()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Timer);

        // Act
        setup.RowOf(KeyRow.Hold).Steps[0].RemoveCommand.Execute(null);
        Select(editor, OtherKey);
        Select(editor, Key);

        // Assert
        Assert.That(WorkflowEngine.TriggersOf(Saved(editor)!.Workflow), Is.EqualTo(new[] { WorkflowTriggers.Down }));
        Assert.That(editor.Main.Editor!.RowOf(KeyRow.Hold).IsEmpty, Is.True);
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_ATimerBackUnderHold_IsTheResetAgain()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Timer);
        setup.RowOf(KeyRow.Hold).Steps[0].RemoveCommand.Execute(null);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Hold, Action(editor, Timer));

        // Assert
        Assert.That(Saved(editor)!.ActionKind, Is.EqualTo(ProfileActionKind.Single));
        Assert.That(editor.Main.Editor!.RowOf(KeyRow.Hold).Steps[0].DoesSecond, Is.True);
    }

    [AvaloniaTest]
    public async Task DoesSecond_ChosenForPressTwice_ResetsThere()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Timer);
        editor.Main.PlaceOnKey(KeyPlace.PressTwice, Action(editor, Timer));

        // Act
        editor.Main.Editor!.RowOf(KeyRow.PressTwice).Steps[0].DoesSecond = true;

        // Assert
        Assert.That(Things(KeyList.Of(Saved(editor)!)!.PressTwice), Is.EqualTo(new[] { (Timer, true) }));
    }

    [AvaloniaTest]
    public async Task Settings_OfATimerWithSteps_ArePassedToItsReset()
    {
        // Arrange
        const string NewMinutes = "25";
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Timer);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Next));

        // Act
        setup.Steps[0].Settings!.Fields.First(static field => field.Definition.Key == Minutes).Value = NewMinutes;

        // Assert
        var list = KeyList.Of(Saved(editor)!)!;
        Assert.That(list.Hold.Concat(list.Press.Take(1)).Select(static step => step.Action.EffectiveSettings.Get(Minutes)), Is.All.EqualTo(NewMinutes));
        Assert.That(Things(list.Hold), Is.EqualTo(new[] { (Timer, true) }));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_AnotherActionInPlaceOfATimer_TakesItsResetAlong()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Timer);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Press, Action(editor, Mute));

        // Assert
        Assert.That((Saved(editor)!.ActionKind, Saved(editor)!.Action.ActionId), Is.EqualTo((ProfileActionKind.Single, Mute)));
    }

    [AvaloniaTest]
    public async Task RemoveStep_TheTimerItself_EmptiesTheControl()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Timer);

        // Act
        setup.RowOf(KeyRow.Press).Steps[0].RemoveCommand.Execute(null);

        // Assert
        Assert.That(Saved(editor), Is.Null);
    }

    [AvaloniaTest]
    public async Task ApplyBinding_LaunchAppThatClosedWhenHeld_ShowsClosingUnderHold()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Launch);
        var old = Saved(editor)!;
        var settings = old.Action.EffectiveSettings.With("holdToClose", "true").With("path", "/usr/bin/spotify");

        // Act
        editor.Main.ApplyBinding(Key, old with { Action = old.Action with { Settings = settings } });
        Select(editor, OtherKey);
        Select(editor, Key);

        // Assert
        Assert.That(editor.Main.Editor!.Steps.Select(static step => (step.Row, step.Name)), Is.EqualTo(new[] { (KeyRow.Press, "Launch App"), (KeyRow.Hold, "Close spotify") }));
    }

    private const string Spotify = "/usr/bin/spotify";
    private const string Firefox = "/usr/bin/firefox";

    private static SettingFieldViewModel ProgramOf(MultiActionStepEditorViewModel step) => step.Settings!.Fields.First(static field => field.Definition.Key == "path");

    private static string SavedToClose(TestEditor editor) => KeyList.Of(Saved(editor)!)!.Hold[0].Action.EffectiveSettings.Get("path");

    /// <summary>A key that starts Spotify, with Launch App added under Hold.</summary>
    private static ControlCustomizationViewModel PutStartAndClose(TestEditor editor)
    {
        var setup = Put(editor, Key, Launch);
        ProgramOf(setup.Steps[0]).Value = Spotify;
        editor.Main.PlaceOnKey(KeyPlace.Hold, Action(editor, Launch));
        return editor.Main.Editor!;
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_LaunchAppUnderHold_ClosesTheAppTheKeyStarts()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var close = PutStartAndClose(editor).RowOf(KeyRow.Hold).Steps[0];

        // Assert
        Assert.That((close.Name, close.ClosesLinkedProgram, SavedToClose(editor)), Is.EqualTo(("Close spotify", true, Spotify)));
    }

    [AvaloniaTest]
    public async Task Program_ChangedAfterSelectingTheKeyAgain_ChangesWhatIsClosedToo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        PutStartAndClose(editor);
        Select(editor, OtherKey);
        Select(editor, Key);

        // Act: cleared first, as when typing another one
        var program = ProgramOf(editor.Main.Editor!.RowOf(KeyRow.Press).Steps[0]);
        program.Value = string.Empty;
        program.Value = Firefox;

        // Assert
        Assert.That(SavedToClose(editor), Is.EqualTo(Firefox));
    }

    [AvaloniaTest]
    public async Task Program_ChosenForTheStepThatCloses_StaysWhenTheOtherChanges()
    {
        // Arrange
        const string Another = "/usr/bin/gimp";
        await using var editor = await TestEditor.OpenAsync();
        var setup = PutStartAndClose(editor);
        ProgramOf(setup.RowOf(KeyRow.Hold).Steps[0]).Value = Firefox;

        // Act
        ProgramOf(setup.RowOf(KeyRow.Press).Steps[0]).Value = Another;

        // Assert
        Assert.That(SavedToClose(editor), Is.EqualTo(Firefox));
    }

    [AvaloniaTest]
    public async Task RemoveStep_TheOneThatStarts_KeepsWhatTheOtherCloses()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = PutStartAndClose(editor);

        // Act
        setup.RowOf(KeyRow.Press).Steps[0].RemoveCommand.Execute(null);

        // Assert
        Assert.That((SavedToClose(editor), ProgramOf(setup.Steps[0]).Value), Is.EqualTo((Spotify, Spotify)));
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

    // ---------------------------------------------------------------- a key of the deck, dragged onto another one

    /// <summary>Holds a key of the shown layout over <see cref="Key"/>.</summary>
    private static DraggedKey Hold(TestEditor editor, string controlId = OtherKey)
    {
        var layout = editor.Main.SelectedProfile!;
        var dragged = new DraggedKey(layout, controlId, layout.GetBinding(controlId)!);
        editor.Main.SelectedControl = editor.Main.ControlItems.First(static item => item.Id == Key);
        editor.Main.DraggedKey = dragged;
        return dragged;
    }

    [AvaloniaTest]
    public async Task DraggedKey_HeldOverAKeyInUse_OffersToSwitchAndEveryWayToRunIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        Put(editor, OtherKey, Next);

        // Act
        Hold(editor);

        // Assert
        Assert.That(editor.Main.DropPlaces.Select(static place => place.Place), Is.EqualTo(new[] { KeyPlace.Switch, KeyPlace.Press, KeyPlace.PressTwice, KeyPlace.Hold }));
    }

    [AvaloniaTest]
    public async Task DraggedKey_WithSeveralSteps_OnlyOffersToSwitch()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        Put(editor, OtherKey, Next);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Lock));

        // Act
        Hold(editor);

        // Assert
        Assert.That(editor.Main.DropPlaces.Select(static place => place.Place), Is.EqualTo(new[] { KeyPlace.Switch }));
    }

    [AvaloniaTest]
    public async Task DraggedKey_OverItself_OffersNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);

        // Act
        Hold(editor, Key);

        // Assert
        Assert.That(editor.Main.HasDropPlaces, Is.False);
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_ADraggedKeyUnderPress_AddsItAsAStepAndEmptiesItsOwnKey()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        Put(editor, OtherKey, Next);
        var dragged = Hold(editor);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Press, dragged, copy: false);

        // Assert
        Assert.That(KeyList.Of(Saved(editor)!)!.Press.Select(static step => step.Action.ActionId), Is.EqualTo(new[] { Mute, Next }));
        Assert.That(Saved(editor, OtherKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_ADraggedKeyWithCtrl_StaysOnItsOwnKeyToo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        Put(editor, OtherKey, Next);
        var dragged = Hold(editor);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Hold, dragged, copy: true);

        // Assert
        Assert.That(KeyList.Of(Saved(editor)!)!.Hold[0].Action.ActionId, Is.EqualTo(Next));
        Assert.That(Saved(editor, OtherKey)?.Action.ActionId, Is.EqualTo(Next));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_ADraggedKey_IsOneStepToUndo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        Put(editor, OtherKey, Next);
        var dragged = Hold(editor);
        editor.Main.PlaceOnKey(KeyPlace.PressTwice, dragged, copy: false);

        // Act
        editor.Main.Undo();

        // Assert
        Assert.That((Saved(editor)?.Action.ActionId, Saved(editor, OtherKey)?.Action.ActionId), Is.EqualTo((Mute, Next)));
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_ADraggedKeyFromAnotherPage_LeavesThatPage()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, OtherKey, Next);
        var first = editor.Main.SelectedProfile!;
        var dragged = new DraggedKey(first, OtherKey, first.GetBinding(OtherKey)!);
        editor.Main.AddPage();
        Put(editor, Key, Mute);
        editor.Main.DraggedKey = dragged;

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Hold, dragged, copy: false);

        // Assert
        Assert.That(KeyList.Of(Saved(editor)!)!.Hold[0].Action.ActionId, Is.EqualTo(Next));
        Assert.That(first.GetModel(OtherKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task PlaceOnKey_Switch_TradesPlaces()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, Mute);
        Put(editor, OtherKey, Next);
        var dragged = Hold(editor);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Switch, dragged, copy: false);

        // Assert
        Assert.That((Saved(editor)?.Action.ActionId, Saved(editor, OtherKey)?.Action.ActionId), Is.EqualTo((Next, Mute)));
    }

    // ---------------------------------------------------------------- a delay between two steps

    [AvaloniaTest]
    public async Task SetDelay_OnTheNextStep_IsSavedWithIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Next));

        // Act
        setup.Steps[1].SetDelayCommand.Execute(null);
        setup.Steps[1].Delay = 2;

        // Assert
        Assert.That(KeyList.Of(Saved(editor)!)!.Press[1].DelayMs, Is.EqualTo(2000));
        Assert.That((setup.Steps[1].ShowsDelay, setup.Steps[1].CanSetDelay), Is.EqualTo((true, false)));
    }

    [AvaloniaTest]
    public async Task RemoveDelay_OnAStepWithOne_RunsItRightAway()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Next));
        setup.Steps[1].SetDelayCommand.Execute(null);

        // Act
        setup.Steps[1].RemoveDelayCommand.Execute(null);

        // Assert
        Assert.That(KeyList.Of(Saved(editor)!)!.Press[1].DelayMs, Is.Zero);
        Assert.That(setup.Steps[1].ShowsDelay, Is.False);
    }

    [AvaloniaTest]
    public async Task OffersDelayBetween_OnTheFirstStep_IsFalse()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Put(editor, Key, Mute);

        // Act
        editor.Main.PlaceOnKey(KeyPlace.Then, Action(editor, Next));

        // Assert
        Assert.That(setup.Steps.Select(static step => step.OffersDelayBetween), Is.EqualTo(new[] { false, true }));
    }
}
