using Avalonia.Headless.NUnit;
using DeckHost.App.ViewModels;

namespace DeckHost.UiTests;

/// <summary>The list on the left: which rows it shows, collapsing them, and renaming, copying and deleting from it.</summary>
public sealed class ProfileTreeTests
{
    private const string FirstKey = "key.0";

    private static string[] Names(MainViewModel main) => [.. main.ProfileTree.Rows.Select(static row => row.Name)];

    private static ProfileTreeRowViewModel Row(MainViewModel main, string name) => main.ProfileTree.Rows.First(row => row.Name == name);

    /// <summary>One profile called Work with two pages, a folder called Tools on the first; the first page is shown.</summary>
    internal static async Task<TestEditor> OpenWork()
    {
        var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        foreach (var other in main.Profiles.Skip(1).ToList())
        {
            main.DeleteProfile(other);
        }

        var root = main.Profiles[0];
        main.SelectedProfile = root;
        main.RenameLayout(root, "Work", isPage: false);
        main.AddPage();
        main.SelectedProfile = root;
        var folder = main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.folder").Action;
        main.AssignActionToControl(main.ControlItems.First(static item => item.Id == FirstKey).Control, folder);
        main.RenameLayout(root.Layouts.First(static layout => layout.IsFolder), "Tools", isPage: false);
        return editor;
    }

    [AvaloniaTest]
    public async Task Rows_ProfileBeingEdited_ShowsItsPagesAndTheirFolders()
    {
        // Arrange, Act
        await using var editor = await OpenWork();

        // Assert
        Assert.That(Names(editor.Main), Is.EqualTo(new[] { "Work", "Page 1", "Tools", "Page 2", "New page" }));
    }

    [AvaloniaTest]
    public async Task Rows_AnotherProfile_IsCollapsedUntilItIsOpened()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        var games = main.CreateProfile("Games");
        var before = Row(main, "Games").IsExpanded;

        // Act
        main.SelectedProfile = games;

        // Assert
        Assert.That((before, Row(main, "Games").IsExpanded, Row(main, "Work").IsExpanded), Is.EqualTo((false, true, false)));
    }

    [AvaloniaTest]
    public async Task IsLayoutHidden_ASettingsPageIsShown_MarksNoRow()
    {
        // Arrange
        await using var editor = await OpenWork();

        // Act
        editor.Main.ProfileTree.IsLayoutHidden = true;

        // Assert
        Assert.That(editor.Main.ProfileTree.Rows.Where(static row => row.IsCurrent || row.ContainsCurrent), Is.Empty);
        Assert.That(Row(editor.Main, "Work").IsShownProfile, Is.True, "it is still on the device");
    }

    [AvaloniaTest]
    public async Task Rows_AFolderInACollapsedPageIsShown_OpensTheWayToItAndClosesItAgain()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        var tree = main.ProfileTree;
        var other = main.CreateProfile("Games");
        main.SelectedProfile = other;
        tree.CollapseAll();
        var folder = main.Profiles[0].Layouts.First(static layout => layout.IsFolder);

        // Act
        main.SelectedProfile = folder;
        var inFolder = Names(main);
        main.SelectedProfile = other;

        // Assert
        Assert.That(inFolder, Is.SupersetOf(new[] { "Page 1", "Tools" }));
        Assert.That(Row(main, "Work").IsExpanded, Is.False);
        Assert.That(tree.Folded, Has.Count.GreaterThan(0), "what the user collapsed is kept");
    }

    [AvaloniaTest]
    public async Task SetExpanded_ALevelAboveWhatIsShown_StaysCollapsedWhileThere()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        main.SelectedProfile = main.Profiles[0].Layouts.First(static layout => layout.IsFolder);

        // Act
        main.ProfileTree.SetExpanded(Row(main, "Work"), false);

        // Assert
        Assert.That(Row(main, "Work").ContainsCurrent, Is.True);
        Assert.That(Row(main, "Work").IsExpanded, Is.False);
    }

    [AvaloniaTest]
    public async Task FollowsShown_TurnedOff_LeavesTheListAsTheUserLeftIt()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        main.SelectedProfile = main.CreateProfile("Games");
        main.ProfileTree.CollapseAll();
        main.ProfileTree.FollowsShown = false;

        // Act
        main.SelectedProfile = main.Profiles[0].Layouts.First(static layout => layout.IsFolder);

        // Assert
        Assert.That(Row(main, "Work").IsExpanded, Is.False);
    }

    [AvaloniaTest]
    public async Task CollapseAll_PageShown_MarksItsProfile()
    {
        // Arrange
        await using var editor = await OpenWork();

        // Act
        editor.Main.ProfileTree.CollapseAll();

        // Assert
        Assert.That((Names(editor.Main), Row(editor.Main, "Work").ContainsCurrent), Is.EqualTo((new[] { "Work" }, true)).Using<(string[], bool)>(static (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2 == b.Item2));
    }

    [AvaloniaTest]
    public async Task ExpandAll_AfterCollapseAll_ShowsEveryLevelAgain()
    {
        // Arrange
        await using var editor = await OpenWork();
        editor.Main.ProfileTree.CollapseAll();

        // Act
        editor.Main.ProfileTree.ToggleAll();

        // Assert
        Assert.That(Names(editor.Main), Is.EqualTo(new[] { "Work", "Page 1", "Tools", "Page 2", "New page" }));
    }

    [AvaloniaTest]
    public async Task LoadFolded_FromAnEarlierSession_KeepsWhatWasCollapsed()
    {
        // Arrange
        await using var editor = await OpenWork();
        editor.Main.ProfileTree.SetExpanded(Row(editor.Main, "Page 1"), false);
        var remembered = new Dictionary<string, bool>(editor.Main.ProfileTree.Folded);
        using var next = new ProfileTreeViewModel(editor.Main);

        // Act
        next.LoadFolded(remembered);

        // Assert
        Assert.That(next.Rows.Select(static row => row.Name), Is.EqualTo(new[] { "Work", "Page 1", "Page 2", "New page" }));
    }

    [AvaloniaTest]
    public async Task EndRename_PageGetsAName_ShowsItInTheListAndAboveTheDevice()
    {
        // Arrange
        await using var editor = await OpenWork();
        var row = Row(editor.Main, "Page 2");
        row.Open();
        row.StartRename();
        row.NewName = "Chat";

        // Act
        row.EndRename(keep: true);

        // Assert
        Assert.That((row.Name, editor.Main.ShownLayoutName, editor.Main.Profiles[0].PageLayouts[1].ToModel().PageName), Is.EqualTo(("Chat", "Chat", "Chat")));
    }

    [AvaloniaTest]
    public async Task EndRename_PageNameCleared_GoesBackToItsNumber()
    {
        // Arrange
        await using var editor = await OpenWork();
        var page = editor.Main.Profiles[0].PageLayouts[1];
        editor.Main.RenameLayout(page, "Chat", isPage: true);

        // Act
        editor.Main.RenameLayout(page, " ", isPage: true);

        // Assert
        Assert.That((page.PageTitle, page.PageName), Is.EqualTo(("Page 2", (string?)null)));
    }

    [AvaloniaTest]
    public async Task EndRename_FirstPage_LeavesTheProfileNameAlone()
    {
        // Arrange
        await using var editor = await OpenWork();

        // Act
        editor.Main.RenameLayout(editor.Main.Profiles[0], "Main", isPage: true);

        // Assert
        Assert.That(Names(editor.Main), Is.EqualTo(new[] { "Work", "Main", "Tools", "Page 2", "New page" }));
    }

    [AvaloniaTest]
    public async Task DeletePage_ThenUndo_PutsItBackInItsPlace()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        main.AddPage();
        var before = main.Profiles[0].PageLayouts.Select(static page => page.Id).ToArray();
        main.DeletePage(main.Profiles[0].PageLayouts[1]);
        var offered = main.HasUndoOffer;

        // Act
        main.Undo();

        // Assert
        Assert.That((offered, main.HasUndoOffer, main.Profiles[0].PageLayouts.Select(static page => page.Id).SequenceEqual(before)), Is.EqualTo((true, false, true)));
    }

    [AvaloniaTest]
    public async Task DeleteProfile_ThenUndo_BringsItBackWithItsPagesAndFolders()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        main.SelectedProfile = main.CreateProfile("Games");
        Row(main, "Work").SetExpanded(true);
        Row(main, "Work").Delete();
        var gone = Names(main);

        // Act
        main.Undo();

        // Assert
        Assert.That((gone.Contains("Work"), Names(main).Take(4).SequenceEqual(["Work", "Page 1", "Tools", "Page 2"])), Is.EqualTo((false, true)));
    }

    [AvaloniaTest]
    public async Task DeleteFolder_ThenUndo_BringsBackTheFolderAndItsKey()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        Row(main, "Tools").Delete();
        var after = (Names(main).Contains("Tools"), main.SelectedProfile!.GetModel(FirstKey) is null);

        // Act
        main.Undo();

        // Assert
        Assert.That((after, Names(main).Contains("Tools"), main.SelectedProfile!.GetModel(FirstKey) is not null), Is.EqualTo(((false, true), true, true)));
    }

    [AvaloniaTest]
    public async Task DuplicatePage_WithAFolder_CopiesTheFolderToo()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;

        // Act
        Row(main, "Page 1").Duplicate();

        // Assert
        var folders = main.Profiles[0].Layouts.Where(static layout => layout.IsFolder).ToList();
        Assert.That((main.Profiles[0].PageLayouts.Count, folders.Count, folders[1].ParentLayout == main.SelectedProfile), Is.EqualTo((3, 2, true)));
    }

    [AvaloniaTest]
    public async Task MoveDown_SecondPageOfThree_ChangesPlacesWithTheThird()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        main.RenameLayout(main.Profiles[0].PageLayouts[1], "Chat", isPage: true);
        main.AddPage();

        // Act
        Row(main, "Chat").MoveDown();

        // Assert
        Assert.That(main.Profiles[0].PageLayouts.Select(static page => page.PageTitle), Is.EqualTo(new[] { "Page 1", "Page 2", "Chat" }));
    }

    [AvaloniaTest]
    public async Task Open_NewPage_AddsAPageAndAsksForItsName()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;

        // Act
        Row(main, "New page").Open();

        // Assert
        Assert.That(Names(main), Is.EqualTo(new[] { "Work", "Page 1", "Tools", "Page 2", "Page 3", "New page" }));
        Assert.That((main.ShownLayoutName, Row(main, "Page 3").IsRenaming), Is.EqualTo(("Page 3", true)));
    }

    [AvaloniaTest]
    public async Task Open_NewPageOfAnotherProfile_AddsItToThatProfile()
    {
        // Arrange
        await using var editor = await OpenWork();
        var main = editor.Main;
        var games = main.CreateProfile("Games");
        main.ProfileTree.SetExpanded(Row(main, "Games"), true);

        // Act
        main.ProfileTree.Rows.Last(static row => row.IsNewPage).Open();

        // Assert
        Assert.That((games.PageLayouts.Count, main.Profiles[0].PageLayouts.Count, main.SelectedRootProfile), Is.EqualTo((2, 2, games)));
    }

    [AvaloniaTest]
    public async Task StartRenameAndDelete_NewPageRow_DoNothing()
    {
        // Arrange
        await using var editor = await OpenWork();
        var row = Row(editor.Main, "New page");
        var before = Names(editor.Main);

        // Act
        row.StartRename();
        row.Delete();

        // Assert
        Assert.That((row.IsRenaming, row.CanDelete), Is.EqualTo((false, false)));
        Assert.That(Names(editor.Main), Is.EqualTo(before));
    }

    [AvaloniaTest]
    public async Task ShownLayoutPath_FolderShown_SaysTheProfileAndThePage()
    {
        // Arrange
        await using var editor = await OpenWork();

        // Act
        Row(editor.Main, "Tools").Open();

        // Assert
        Assert.That(editor.Main.ShownLayoutPath + editor.Main.ShownLayoutName, Is.EqualTo("Work  ›  Page 1  ›  Tools"));
    }
}
