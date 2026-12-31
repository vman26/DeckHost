using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>Pages next to the list on the left, windows over them, and the ways back.</summary>
public sealed class PageNavigationTests
{
    private sealed class WidePage : UserControl, IWidePage;

    private static MainWindow Open(MainViewModel? main = null)
    {
        var window = new MainWindow { DataContext = main, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(MainWindow window, string name)
        where T : Control => window.FindControl<T>(name)!;

    private static (bool Layout, bool Page, bool Window) Shown(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        return (Part<Control>(window, "Workspace").IsVisible, Part<Control>(window, "PageHost").IsVisible, Part<Control>(window, "WindowLayer").IsVisible);
    }

    [AvaloniaTest]
    public void OpenPage_FromTheLayout_IsAWindowOverIt()
    {
        // Arrange
        var window = Open();

        // Act
        window.OpenPage("Update", new TextBlock());

        // Assert
        Assert.That(Shown(window), Is.EqualTo((true, false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public void OpenPage_ThatNeedsTheRoom_IsAPageWithAWayToCloseIt()
    {
        // Arrange
        var window = Open();

        // Act
        window.OpenPage("Workflow", new WidePage());

        // Assert
        Assert.That(Shown(window), Is.EqualTo((false, true, false)));
        Assert.That(Part<Button>(window, "PageClose").IsVisible, Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public void OpenPage_FromSettings_LeavesSettingsAsItWas()
    {
        // Arrange
        var window = Open();
        window.OpenAppSettings();
        var settings = Part<ContentControl>(window, "PageContent").Content;

        // Act
        window.OpenPage("Device", new TextBlock());
        var under = Part<ContentControl>(window, "PageContent").Content;
        window.StepBack();

        // Assert
        Assert.That(under, Is.SameAs(settings));
        Assert.That(Shown(window), Is.EqualTo((false, true, false)));
        Assert.That(Part<Button>(window, "PageClose").IsVisible, Is.False, "the list on the left leaves it");
        window.Close();
    }

    [AvaloniaTest]
    public void OpenAppSettings_AWindowIsOpenOverIt_ShowsSettings()
    {
        // Arrange
        var window = Open();
        window.OpenAppSettings();
        window.OpenPage("Device", new TextBlock());

        // Act
        window.OpenAppSettings();

        // Assert
        Assert.That(Shown(window), Is.EqualTo((false, true, false)));
        window.Close();
    }

    [AvaloniaTest]
    public void WindowLayer_ClickBesideTheWindow_ClosesIt()
    {
        // Arrange
        var window = Open();
        window.OpenPage("Update", new TextBlock { Text = "small" });
        Dispatcher.UIThread.RunJobs();
        var beside = Part<Control>(window, "WindowLayer").TranslatePoint(new Point(4, 4), window)!.Value;

        // Act
        window.MouseDown(beside, MouseButton.Left);

        // Assert
        Assert.That(Shown(window), Is.EqualTo((true, false, false)));
        window.Close();
    }

    [AvaloniaTest]
    public void WindowPanel_ClickInTheWindow_KeepsIt()
    {
        // Arrange
        var window = Open();
        window.OpenPage("Update", new TextBlock { Text = "small" });
        Dispatcher.UIThread.RunJobs();
        var inside = Part<Control>(window, "WindowPanel").TranslatePoint(new Point(20, 10), window)!.Value;

        // Act
        window.MouseDown(inside, MouseButton.Left);

        // Assert
        Assert.That(Shown(window).Window, Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task MouseBack_WindowPageAndFolder_ClosesThemOneByOne()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        main.SelectedProfile = main.Profiles.SelectMany(static profile => profile.Layouts).First(static layout => layout.IsFolder);
        var window = Open(main);
        window.OpenAppSettings();
        window.OpenPage("Device", new TextBlock());
        var steps = new List<(bool Window, bool Page, bool Folder)>();

        // Act
        for (var step = 0; step < 3; step++)
        {
            window.MouseDown(new Point(600, 400), MouseButton.XButton1);
            var (_, page, over) = Shown(window);
            steps.Add((over, page, main.IsInFolder));
        }

        // Assert
        Assert.That(steps, Is.EqualTo(new[] { (false, true, true), (false, false, true), (false, false, false) }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task Escape_InAFolderOnTheLayout_LeavesTheFolder()
    {
        // Arrange
        await using var editor = await ProfileTreeTests.OpenWork();
        var main = editor.Main;
        main.SelectedProfile = main.Profiles.SelectMany(static profile => profile.Layouts).First(static layout => layout.IsFolder);
        var window = Open(main);

        // Act
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

        // Assert
        Assert.That(main.IsInFolder, Is.False);
        window.Close();
    }

    [AvaloniaTest]
    public void GoHome_WithAPageAndAWindowOpen_ShowsTheLayout()
    {
        // Arrange
        var window = Open();
        window.OpenPage("First", new WidePage());
        window.OpenPage("Second", new TextBlock());

        // Act
        window.GoHome();

        // Assert
        Assert.That(Shown(window), Is.EqualTo((true, false, false)));
        window.Close();
    }
}
