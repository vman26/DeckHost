using Avalonia.Headless.NUnit;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;

namespace DeckHost.UiTests;

/// <summary>The ready-made layouts for one app.</summary>
public sealed class AppStarterLayoutTests
{
    private const int KeysOnASmallDeck = 10;

    private static ReadyMadeItemViewModel Item(MainViewModel main, string id) => main.ReadyMade.Items.Single(item => item.Name == StarterLayouts.Apps.Single(starter => starter.Id == id).Name);

    [AvaloniaTest]
    public void Apps_EachKey_HasAKnownShortcutAndIcon() => Assert.That(StarterLayouts.Apps, Has.All.Matches<StarterLayout>(static starter =>
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(starter.Keys, Has.Count.GreaterThanOrEqualTo(KeysOnASmallDeck), starter.Id);
            Assert.That(starter.Programs, Is.Not.Empty, starter.Id);
            Assert.That(starter.Keys.Where(static key => key.Settings?.GetValueOrDefault("keys") is { } keys && !Hotkey.TryParse(keys, out _, out _)), Is.Empty);
            Assert.That(starter.Keys.Select(static key => key.Icon).OfType<string>().Where(static icon => ReadyMadeIcons.PathOf(icon).Length == 0), Is.Empty);
        }

        return true;
    }));

    [AvaloniaTest]
    public async Task MakeProfile_App_OpensWithIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var main = editor.Main;
        var before = main.Profiles.Count;

        // Act
        Item(main, "photoshop").MakeProfileCommand.Execute(null);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(main.Profiles, Has.Count.EqualTo(before + 1));
            Assert.That(main.SelectedProfile!.AutoSwitchApps, Does.Contain("Photoshop"));
            Assert.That(main.SelectedProfile.GetModel("key.0")!.Appearance.Text, Is.Not.Empty);
        }
    }

    [AvaloniaTest]
    public async Task Fitting_EmptyPage_OffersOnlyTheEverydayOnes()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Assert
        Assert.That(editor.Main.ReadyMade.Fitting.Select(static item => item.Name).Intersect(StarterLayouts.Apps.Select(static starter => starter.Name)), Is.Empty);
    }
}
