using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>The ready-made setups on top of the action list.</summary>
public sealed class ReadyMadeTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string Swipe = "touch.swipe";
    private const string PlayPause = "media.playpause";
    private const string PreviousTrack = "media.previous";
    private const string Media = "Media";
    private const string Work = "Work";
    private const string NothingLikeThis = "zzz";

    private static ReadyMadeItemViewModel Item(MainViewModel main, string name) => main.ReadyMade.Items.Single(item => item.Name == name);

    private static string? ActionOn(MainViewModel main, string controlId) => ActionOn(main.SelectedProfile!, controlId);

    private static string? ActionOn(ProfileItemViewModel layout, string controlId) => layout.GetModel(controlId)?.Action.ActionId;

    private static void Place(MainViewModel main, string controlId, string actionId) => main.PlaceAction(
        main.ControlItems.First(item => item.Id == controlId).Control,
        main.ActionGroups.SelectMany(static group => group.Actions).First(action => action.Id == actionId).Action);

    [AvaloniaTest]
    public async Task Put_KeyInUse_KeepsItAndOffersUndo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        Place(main, FirstKey, "builtin.clock");

        // Act
        Item(main, Media).PutCommand.Execute(null);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ActionOn(main, FirstKey), Is.EqualTo("builtin.clock"));
            Assert.That(ActionOn(main, SecondKey), Is.EqualTo(PlayPause));
            Assert.That(main.HasUndoOffer, Is.True);
        }
    }

    [AvaloniaTest]
    public async Task Put_ActionAlreadyOnThePage_IsNotAddedTwice()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        Place(main, FirstKey, PlayPause);

        // Act
        Item(main, Media).PutCommand.Execute(null);

        // Assert
        Assert.That(ActionOn(main, SecondKey), Is.EqualTo(PreviousTrack));
    }

    [AvaloniaTest]
    public async Task Put_FullPage_GoesOnANewPageWithItsName()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        Item(main, Media).PutCommand.Execute(null);
        var work = Item(main, Work);
        var neededNewPage = work.NeedsNewPage;

        // Act
        work.PutCommand.Execute(null);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(neededNewPage, Is.True);
            Assert.That(main.SelectedProfile!.PageTitle, Is.EqualTo(Work));
            Assert.That(ActionOn(main, FirstKey), Is.EqualTo("system.hotkey"));
            Assert.That(ActionOn(main.Profiles[0], FirstKey), Is.EqualTo(PlayPause));
        }
    }

    [AvaloniaTest]
    [TestCase(false, "media.track-swipe")]
    [TestCase(true, null)]
    public async Task Put_SwipeZone_StaysFreeForTurningPagesWhenThereAreMore(bool morePages, string? expected)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        var main = editor.Main;
        if (morePages)
        {
            main.AddPage();
        }

        // Act
        Item(main, Media).PutCommand.Execute(null);

        // Assert
        Assert.That(ActionOn(main, Swipe), Is.EqualTo(expected));
    }

    [AvaloniaTest]
    public async Task IsOpen_OpeningAnother_ClosesTheFirst()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var media = Item(editor.Main, Media);
        media.IsOpen = true;

        // Act
        Item(editor.Main, Work).IsOpen = true;

        // Assert
        Assert.That(media.IsOpen, Is.False);
    }

    [AvaloniaTest]
    [TestCase("work", true)]
    [TestCase("ready", true)]
    [TestCase(NothingLikeThis, false)]
    public async Task SearchText_ShowsItOnlyWhenItMatches(string words, bool shown)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        editor.Main.SearchText = words;

        // Assert
        Assert.That(editor.Main.ReadyMade.IsShown, Is.EqualTo(shown));
    }

    [AvaloniaTest]
    public async Task SearchText_Cleared_FoldsItUpAgain()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.SearchText = Work;
        var openedBySearch = editor.Main.ReadyMade.IsExpanded;

        // Act
        editor.Main.SearchText = string.Empty;

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(openedBySearch, Is.True);
            Assert.That(editor.Main.ReadyMade.IsExpanded, Is.False);
        }
    }

    [AvaloniaTest]
    public async Task OpenReadyMade_FromTheSearch_ShowsItOpenInTheActions()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = new MainWindow { DataContext = editor.Main, Width = 1200, Height = 800 };
        window.Show();
        editor.Main.SearchText = NothingLikeThis;

        // Act
        window.OpenReadyMade();
        Dispatcher.UIThread.RunJobs();

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(window.FindControl<Control>("ReadyMadeArea")!.IsEffectivelyVisible, Is.True);
            Assert.That(editor.Main.ReadyMade.IsExpanded, Is.True);
        }

        window.Close();
    }
}
