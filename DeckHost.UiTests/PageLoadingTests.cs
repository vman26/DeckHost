using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>What is shown while a plugin's settings page loads, and the ✕ of a search box.</summary>
public sealed class PageLoadingTests
{
    private const double Width = 320;
    private const double Height = 400;

    private static (PageLoading Loading, Border Page, Window Window) Open()
    {
        var page = new Border();
        var loading = new PageLoading(page);
        var window = new Window { Width = Width, Height = Height, Content = loading };
        window.Show();
        loading.Start("Discord", new RelayCommand(static () => { }));
        Dispatcher.UIThread.RunJobs();
        return (loading, page, window);
    }

    private static Button OpenInBrowser(PageLoading loading) => loading.GetVisualDescendants().OfType<Button>().Single();

    [AvaloniaTest]
    public void Start_APageIsLoading_KeepsThePageOutOfSightButAlive()
    {
        // Act
        var (loading, page, window) = Open();

        // Assert
        Assert.That((loading.IsLoading, page.Bounds.Height), Is.EqualTo((true, 1d)));
        window.Close();
    }

    [AvaloniaTest]
    public void Done_ThePageIsThere_GivesItAllTheRoom()
    {
        // Arrange
        var (loading, page, window) = Open();

        // Act
        loading.Done();
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That((loading.IsLoading, page.Bounds.Height), Is.EqualTo((false, Height)));
        window.Close();
    }

    [AvaloniaTest]
    public void TakesLong_StillLoading_OffersTheBrowser()
    {
        // Arrange
        var (loading, _, window) = Open();
        var before = OpenInBrowser(loading).IsVisible;

        // Act
        loading.TakesLong();

        // Assert
        Assert.That((before, OpenInBrowser(loading).IsVisible), Is.EqualTo((false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public void SearchBox_SomethingTyped_ShowsAButtonThatClearsIt()
    {
        // Arrange
        var box = new TextBox { Classes = { "search" }, Width = Width };
        var window = new Window { Content = box };
        window.Show();
        var clear = box.GetVisualDescendants().OfType<Button>().Single();
        var whileEmpty = clear.IsVisible;
        box.Text = "timer";
        Dispatcher.UIThread.RunJobs();
        var whileTyped = clear.IsVisible;

        // Act
        clear.Command!.Execute(null);

        // Assert
        Assert.That((whileEmpty, whileTyped, box.Text), Is.EqualTo((false, true, (string?)null)).Or.EqualTo((false, true, string.Empty)));
        window.Close();
    }
}
