using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>A knob and its screen in Setup: two controls that belong together, and the profile's own settings.</summary>
public sealed class LinkedControlTests
{
    private const string Knob = "encoder.0";
    private const string Screen = "touch.0";
    private const string OtherKnob = "encoder.1";
    private const string Swipe = "touch.swipe";
    private const string Volume = "media.volume-knob";
    private const string Clock = "builtin.clock";

    private static ControlItemViewModel Item(TestEditor editor, string id) => editor.Main.ControlItems.First(item => item.Id == id);

    private static void Put(TestEditor editor, string controlId, string actionId) =>
        editor.Main.PlaceAction(Item(editor, controlId).Control, editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(action => action.Id == actionId).Action);

    private static ControlPlaceViewModel Select(TestEditor editor, string controlId)
    {
        editor.Main.SelectedControl = Item(editor, controlId);
        return editor.Main.Editor!.Place!;
    }

    [AvaloniaTest]
    public async Task SelectedControl_AKnob_MarksItsScreenOnly()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);

        // Act
        Select(editor, Knob);

        // Assert
        Assert.That(editor.Main.ControlItems.Where(static item => item.IsLinked).Select(static item => item.Id), Is.EqualTo(new[] { Screen }));
    }

    [AvaloniaTest]
    public async Task IsScreenPicked_OnAKnob_SelectsTheScreen()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        var place = Select(editor, OtherKnob);

        // Act
        place.IsScreenPicked = true;

        // Assert
        Assert.That((editor.Main.SelectedControl!.Id, Item(editor, OtherKnob).IsLinked), Is.EqualTo(("touch.1", true)));
    }

    [AvaloniaTest]
    public async Task ShowsKnob_ScreenWithoutAnAction_IsTrueAndNothingIsAsked()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        Put(editor, Knob, Volume);

        // Act
        var place = Select(editor, Screen);

        // Assert
        Assert.That((place.ShowsKnob, place.AsksForAction, place.CanTry, place.CanShowStrip), Is.EqualTo((true, false, true, false)));
    }

    [AvaloniaTest]
    public async Task ShowsOwn_ChosenOnAnEmptyScreen_AsksWhatItShouldDo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        Put(editor, Knob, Volume);
        var place = Select(editor, Screen);

        // Act
        place.ShowsOwn = true;

        // Assert
        Assert.That((place.ShowsKnob, place.AsksForAction, editor.Main.CanUndo), Is.EqualTo((false, true, true)));
        Assert.That(editor.Main.SelectedProfile!.GetModel(Screen), Is.Null);
    }

    [AvaloniaTest]
    public async Task ShowsKnob_ChosenOnAScreenWithAnAction_ClearsItInOneUndoStep()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        Put(editor, Knob, Volume);
        Put(editor, Screen, Clock);
        var place = Select(editor, Screen);
        place.KeepsStrip = false;

        // Act
        place.ShowsKnob = true;
        var cleared = editor.Main.SelectedProfile!.GetModel(Screen) is null;
        var shown = editor.Main.SelectedProfile.GetModel(Knob)!.Appearance.ShowOnLinkedDisplay;
        var offered = editor.Main.HasUndoOffer;
        editor.Main.Undo();

        // Assert
        Assert.That((cleared, shown, offered), Is.EqualTo((true, true, true)));
        Assert.That(editor.Main.SelectedProfile.GetModel(Screen)!.Action.ActionId, Is.EqualTo(Clock));
        Assert.That(editor.Main.SelectedProfile.GetModel(Knob)!.Appearance.ShowOnLinkedDisplay, Is.False);
    }

    [AvaloniaTest]
    public async Task KeepsStrip_TurnedOff_HidesTheKnobAndKeepsBothActions()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        Put(editor, Knob, Volume);
        Put(editor, Screen, Clock);
        var place = Select(editor, Screen);
        var offered = place.CanShowStrip;

        // Act
        place.KeepsStrip = false;

        // Assert
        var knob = editor.Main.SelectedProfile!.GetModel(Knob)!;
        Assert.That((offered, knob.Action.ActionId, knob.Appearance.ShowOnLinkedDisplay), Is.EqualTo((true, Volume, false)));
        Assert.That(editor.Main.SelectedProfile.GetModel(Screen)!.Action.ActionId, Is.EqualTo(Clock));
    }

    [AvaloniaTest]
    public async Task Swipe_WithoutAnAction_SaysThatItTurnsPages()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);

        // Act
        var place = Select(editor, Swipe);

        // Assert
        Assert.That((place.ShowsSwipeHint, place.AsksForAction, place.CanTry, Item(editor, Swipe).CardText), Is.EqualTo((true, false, true, "Swipe: pages")));
    }

    [AvaloniaTest]
    public async Task ShowProfile_AControlSelected_ShowsTheProfileInSetup()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        var window = new MainWindow { DataContext = editor.Main };
        window.Show();
        Select(editor, Knob);

        // Act
        editor.Main.ShowProfile();
        Dispatcher.UIThread.RunJobs();

        // Assert
        var panel = window.GetVisualDescendants().OfType<ProfilePanelView>().Single();
        Assert.That(panel.FindControl<TextBox>("NameBox")!.Text, Is.EqualTo(editor.Main.SelectedRootProfile!.Name));
        Assert.That(editor.Main.ProfileTree.Rows.Where(static row => row.IsCurrent).Select(static row => row.Kind), Is.EqualTo(new[] { ProfileTreeKind.Profile }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task SelectedControl_AfterTheProfile_TakesThePanelBack()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        var window = new MainWindow { DataContext = editor.Main };
        window.Show();
        editor.Main.ShowProfile();
        Dispatcher.UIThread.RunJobs();

        // Act
        Select(editor, Knob);
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That(window.GetVisualDescendants().OfType<ProfilePanelView>(), Is.Empty);
        Assert.That(window.GetVisualDescendants().OfType<ControlCustomizationView>().Count(), Is.EqualTo(1));
        window.Close();
    }

    [AvaloniaTest]
    public async Task DuplicateProfile_InThePanel_ShowsTheCopy()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var manager = new ProfileManagerViewModel(editor.Main);
        var before = editor.Main.SelectedRootProfile!;

        // Act
        manager.DuplicateProfileCommand.Execute(null);

        // Assert
        Assert.That(manager.EditingProfile, Is.SameAs(editor.Main.SelectedRootProfile).And.Not.SameAs(before));
        manager.Detach();
    }

    [AvaloniaTest]
    public async Task DeleteProfile_InThePanel_DeletesAtOnceAndOffersUndo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var manager = new ProfileManagerViewModel(editor.Main);
        manager.DuplicateProfileCommand.Execute(null);
        var count = editor.Main.Profiles.Count;

        // Act
        manager.DeleteProfileCommand.Execute(null);

        // Assert
        Assert.That((editor.Main.Profiles.Count, editor.Main.HasUndoOffer, manager.EditingProfile == editor.Main.SelectedRootProfile), Is.EqualTo((count - 1, true, true)));
        manager.Detach();
    }
}
