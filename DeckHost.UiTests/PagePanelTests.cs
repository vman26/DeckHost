using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Models;

namespace DeckHost.UiTests;

/// <summary>A page or folder in Setup: its name, its look (its own or its profile's) and what can be done with it.</summary>
[NonParallelizable]
public sealed class PagePanelTests
{
    private const string Red = "#FF0000";
    private const string Blue = "#0000FF";

    private static ProfileItemViewModel SecondPage(MainViewModel main) => main.Profiles[0].PageLayouts[1];

    private static ProfileItemViewModel Folder(MainViewModel main) => main.Profiles[0].Layouts.First(static layout => layout.IsFolder);

    private static ProfileManagerViewModel PanelOf(TestEditor editor, ProfileItemViewModel layout)
    {
        editor.Main.SelectedProfile = layout;
        editor.Main.ShowPage();
        return new ProfileManagerViewModel(editor.Main, forPage: true);
    }

    [AvaloniaTest]
    public async Task ShowPage_AControlSelected_ShowsThePageInSetup()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        var window = new MainWindow { DataContext = main };
        window.Show();
        main.SelectedProfile = SecondPage(main);
        main.SelectControl(main.ControlItems[0].Control);

        // Act
        main.ShowPage();
        Dispatcher.UIThread.RunJobs();

        // Assert
        var panel = window.GetVisualDescendants().OfType<PagePanelView>().Single();
        Assert.That(panel.FindControl<TextBox>("NameBox")!.Text, Is.EqualTo("Page 2"));
        Assert.That(main.ProfileTree.Rows.Single(static row => row.IsCurrent).Layout, Is.EqualTo(SecondPage(main)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task OpenProfile_FromAPage_ShowsItsProfile()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var panel = PanelOf(editor, SecondPage(editor.Main));

        // Act
        panel.OpenProfileCommand.Execute(null);

        // Assert
        Assert.That((editor.Main.ShowsPage, editor.Main.ShowsProfile), Is.EqualTo((false, true)));
    }

    [AvaloniaTest]
    public async Task EditingName_OfAPageAndThenEmpty_GivesItANameAndTheNumberBack()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var panel = PanelOf(editor, SecondPage(editor.Main));

        // Act
        panel.EditingName = "Chat";
        var named = SecondPage(editor.Main).PageTitle;
        panel.EditingName = string.Empty;

        // Assert
        Assert.That((named, panel.EditingName), Is.EqualTo(("Chat", "Page 2")));
    }

    [AvaloniaTest]
    public async Task EditingBackgroundColor_OfAFolder_ChangesOnlyTheFolder()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        main.Profiles[0].OverridesBackground = true;
        main.Profiles[0].BackgroundColor = Red;
        var panel = PanelOf(editor, Folder(main));

        // Act
        panel.EditingOverridesBackground = true;
        panel.EditingBackgroundColor = Blue;

        // Assert
        Assert.That((main.EffectiveBackground(Folder(main))?.Color, main.EffectiveBackground(SecondPage(main))?.Color), Is.EqualTo((Blue, Red)));
    }

    [AvaloniaTest]
    public async Task EffectiveBackground_ItsProfileUsesTheDefault_IsTheDefaultToo()
    {
        // Arrange: the profile keeps a background of its own that is turned off.
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        main.DefaultBackgroundColor = Blue;
        main.Profiles[0].BackgroundColor = Red;
        main.Profiles[0].OverridesBackground = false;

        // Act
        var color = main.EffectiveBackground(SecondPage(main))?.Color;

        // Assert
        Assert.That(color, Is.EqualTo(Blue));
    }

    [AvaloniaTest]
    public async Task FirstPage_LooksLikeItsProfile_OffersNoLookOfItsOwn()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        editor.Main.Profiles[0].OverridesBackground = true;

        // Act
        var panel = PanelOf(editor, editor.Main.Profiles[0]);

        // Assert
        Assert.That((panel.CanDiffer, panel.ShowsOwnBackground, panel.Row!.CanDelete, panel.Row.CanDuplicate), Is.EqualTo((false, false, false, true)));
    }

    [AvaloniaTest]
    public async Task EditingOwnSoundLook_OfAPage_StartsLikeTheProfileAndChangesOnlyThePage()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        var profilesLook = new SoundAppParts(Border: true);
        main.Profiles[0].SoundAppLook = profilesLook;
        var panel = PanelOf(editor, SecondPage(main));

        // Act
        panel.EditingOwnSoundLook = true;
        var start = SecondPage(main).SoundAppLook;
        panel.SoundParts.Border = false;

        // Assert
        Assert.That(start, Is.EqualTo(profilesLook));
        Assert.That(SystemPluginSet.SoundApps.LookOf(SecondPage(main).Id)!.Border, Is.False);
        Assert.That(SystemPluginSet.SoundApps.LookOf(main.Profiles[0].Id), Is.EqualTo(profilesLook));
    }

    [AvaloniaTest]
    public async Task DuplicatePage_WithALookOfItsOwn_KeepsIt()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        SecondPage(main).SoundAppLook = new SoundAppParts(Border: true);

        // Act
        main.DuplicatePage(SecondPage(main));

        // Assert
        Assert.That(main.SelectedProfile!.SoundAppLook, Is.EqualTo(SecondPage(main).SoundAppLook));
    }

    [AvaloniaTest]
    public async Task Row_ALaterPage_MovesAndDeletesIt()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        main.SelectedProfile = main.Profiles[0];
        main.AddPage();
        var third = main.Profiles[0].PageLayouts[2];
        var panel = PanelOf(editor, third);

        // Act
        panel.Row!.MoveUpCommand.Execute(null);
        var number = third.PageNumber;
        panel.Row.DeleteCommand.Execute(null);

        // Assert
        Assert.That((number, main.Profiles[0].PageLayouts.Contains(third)), Is.EqualTo((2, false)));
    }
}
