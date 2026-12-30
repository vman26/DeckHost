using Avalonia.Headless.NUnit;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace DeckHost.UiTests;

/// <summary>What Sound App keys show on a profile with a look of its own.</summary>
[NonParallelizable]
public sealed class SoundAppLookTests
{
    [AvaloniaTest]
    public async Task EditingOwnSoundLook_TurnedOnAndChanged_ReachesTheProfilesPagesOnly()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var other = editor.Main.CreateProfile("Other");
        var profile = editor.Main.SelectedRootProfile!;
        editor.Main.AddPage();
        var manager = new ProfileManagerViewModel(editor.Main) { EditingProfile = profile };

        // Act
        manager.EditingOwnSoundLook = true;
        manager.SoundParts.Border = !manager.SoundParts.Border;

        // Assert
        var looks = SystemPluginSet.SoundApps;
        Assert.That(looks.LookOf(profile.Id), Is.Not.Null.And.EqualTo(profile.SoundAppLook));
        Assert.That(looks.LookOf(profile.Layouts[0].Id), Is.EqualTo(profile.SoundAppLook));
        Assert.That(looks.LookOf(other.Id), Is.Null);
    }

    [AvaloniaTest]
    public async Task EditingOwnSoundLook_TurnedOff_FollowsTheSettingsAgain()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var profile = editor.Main.SelectedRootProfile!;
        profile.SoundAppLook = new SoundAppParts(Border: true);
        var manager = new ProfileManagerViewModel(editor.Main) { EditingProfile = profile };

        // Act
        manager.EditingOwnSoundLook = false;

        // Assert
        Assert.That(SystemPluginSet.SoundApps.LookOf(profile.Id), Is.Null);
    }

    [AvaloniaTest]
    public async Task CreateProfile_ACopy_KeepsTheLook()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var profile = editor.Main.SelectedRootProfile!;
        profile.SoundAppLook = new SoundAppParts(Border: true);

        // Act
        var copy = editor.Main.CreateProfile("Copy", profile);

        // Assert
        Assert.That(copy.SoundAppLook, Is.EqualTo(profile.SoundAppLook));
    }

    [AvaloniaTest]
    public async Task IsSoundApp_SelectedKey_OnlyTrueForTheSoundAppAction()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var key = editor.Main.ControlItems.First();

        // The list of actions leaves Sound App out on macOS, but a profile from another computer can have it.
        ControlBinding With(string pluginId, string actionId) => new(key.Id, ProfileActionKind.Single, new ActionReference(pluginId, string.Empty, actionId, string.Empty, InputCapabilities.None, OutputCapabilities.None), new ControlAppearance(), []);
        editor.Main.SelectControl(key.Control);

        // Act
        editor.Main.ApplyBinding(key.Id, With(SystemPluginSet.BuiltInPluginId, "builtin.counter"));
        var counter = editor.Main.Editor!.IsSoundApp;
        editor.Main.ApplyBinding(key.Id, With(SystemPluginSet.MediaPluginId, SoundAppAction.ActionId));
        var soundApp = editor.Main.Editor!.IsSoundApp;

        // Assert
        Assert.That(counter, Is.False);
        Assert.That(soundApp, Is.True);
    }
}
