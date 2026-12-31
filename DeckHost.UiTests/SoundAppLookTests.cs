using Avalonia.Headless.NUnit;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.UiTests;

/// <summary>What keys with sound apps show on a profile with a look of its own.</summary>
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

    // The list of actions leaves App Volume out on macOS, but a profile from another computer can have it.
    private static ControlBinding With(string controlId, string actionId, params (string Key, string Value)[] settings) =>
        new(controlId, ProfileActionKind.Single, new ActionReference(SystemPluginSet.MediaPluginId, string.Empty, actionId, string.Empty, InputCapabilities.None, OutputCapabilities.None)
        {
            Settings = new ActionSettings(settings.ToDictionary(static value => value.Key, static value => value.Value)),
        }, new ControlAppearance(), []);

    private static ControlCustomizationViewModel Show(TestEditor editor, string actionId, params (string Key, string Value)[] settings)
    {
        var key = editor.Main.ControlItems.First();
        editor.Main.SelectControl(key.Control);
        editor.Main.ApplyBinding(key.Id, With(key.Id, actionId, settings));
        return editor.Main.Editor!;
    }

    private static ChoiceSettingField Choice(ControlCustomizationViewModel setup, string key) =>
        setup.ActionSettings!.Fields.OfType<ChoiceSettingField>().First(field => field.Definition.Key == key);

    [AvaloniaTest]
    public async Task Setup_AppVolumeThatFillsItself_LeavesNoRoomForOtherActions()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var setup = Show(editor, AppVolumeAction.ActionId, (AppVolumeAction.TargetKey, AppVolumeAction.AnyApp));

        // Assert
        Assert.That((setup.IsSoundApp, setup.WorksAlone, setup.CanConvertToWorkflow), Is.EqualTo((true, true, false)));
        Assert.That(setup.Rows.Where(static row => row.IsVisible).Select(static row => (row.Id, row.CanAdd)), Is.EqualTo(new[] { (KeyRow.Press, false) }));
    }

    [AvaloniaTest]
    public async Task Setup_ChoosingOneApp_MakesRoomForOtherActionsAgain()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Show(editor, AppVolumeAction.ActionId, (AppVolumeAction.TargetKey, AppVolumeAction.AnyApp));

        // Act
        Choice(setup, AppVolumeAction.TargetKey).Value = AppVolumeAction.ChosenApp;

        // Assert
        Assert.That((setup.IsSoundApp, setup.WorksAlone, setup.CanConvertToWorkflow), Is.EqualTo((false, false, true)));
        Assert.That(setup.Rows.Count(static row => row.IsVisible), Is.EqualTo(3));
    }

    [AvaloniaTest]
    public async Task Setup_AStepIsAdded_NoLongerOffersToFillItself()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Show(editor, AppVolumeAction.ActionId, (AppVolumeAction.TargetKey, AppVolumeAction.ChosenApp));
        var before = Choice(setup, AppVolumeAction.TargetKey).Options.Count;
        var next = editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "media.next");

        // Act
        setup.InsertStep(next.Action, KeyRow.Hold);

        // Assert
        var options = setup.RowOf(KeyRow.Press).Steps[0].Settings!.Fields.OfType<ChoiceSettingField>().First(static field => field.Definition.Key == AppVolumeAction.TargetKey).Options;
        Assert.That(options.Select(static option => option.Value), Does.Not.Contain(AppVolumeAction.AnyApp).And.Exactly(before - 1).Items);
    }

    [AvaloniaTest]
    public async Task Setup_FromOneAppToThePickedOne_ForgetsTheVolumeKeys()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var setup = Show(editor, AppVolumeAction.ActionId, (AppVolumeAction.AppKey, "a"), (AppVolumeAction.PressKey, AppVolumeAction.PressVolumeKeys));

        // Act
        Choice(setup, AppVolumeAction.TargetKey).Value = AppVolumeAction.PickedApp;

        // Assert
        Assert.That(Choice(setup, AppVolumeAction.PressKey).Value, Is.EqualTo(AppVolumeAction.PressMute));
    }

    [AvaloniaTest]
    public async Task ApplyBinding_AKeyMadeWithSoundApp_IsAppVolumeThatFillsItself()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();

        // Act
        var setup = Show(editor, OldSoundApp.ActionId);

        // Assert
        var saved = editor.Main.SelectedProfile!.GetModel(setup.ControlId)!.Action;
        Assert.That((saved.ActionId, saved.EffectiveSettings.Get(AppVolumeAction.TargetKey)), Is.EqualTo((AppVolumeAction.ActionId, AppVolumeAction.AnyApp)));
        Assert.That(setup.IsSoundApp, Is.True);
    }

    [AvaloniaTest]
    [Platform(Exclude = "MacOsX", Reason = "macOS has no volume per app, so the action isn't listed there")]
    public async Task PlaceAction_AppVolumeOnAnEmptyKey_FillsItself()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var key = editor.Main.ControlItems.First();
        var action = editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == AppVolumeAction.ActionId);

        // Act
        editor.Main.PlaceAction(key.Control, action.Action);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(key.Id)!.Action.EffectiveSettings.Get(AppVolumeAction.TargetKey), Is.EqualTo(AppVolumeAction.AnyApp));
    }

    [TestCase(AppVolumeAction.AnyApp, AppVolumeAction.PressLevel, "")]
    [TestCase(AppVolumeAction.ChosenApp, AppVolumeAction.PressVolumeKeys, "app press")]
    [TestCase(AppVolumeAction.PickedApp, AppVolumeAction.PressLevel, "press step level")]
    public void Fields_ForAnApp_OnlyShowsWhatSaysSomething(string target, string press, string expected)
    {
        // Arrange
        var action = new AppVolumeAction(new SoundAppDeck(), DeckHost.App.Platform.SoundAppOptionsStore.Shared);
        var settings = new ActionSettings(new Dictionary<string, string> { [AppVolumeAction.TargetKey] = target, [AppVolumeAction.PressKey] = press });

        // Act
        var editor = new SettingsEditorViewModel(action.Settings, settings);

        // Assert
        string[] own = [AppVolumeAction.AppKey, AppVolumeAction.PressKey, AppVolumeAction.StepKey, AppVolumeAction.LevelKey];
        Assert.That(string.Join(' ', editor.Fields.Where(field => field.IsVisible && own.Contains(field.Definition.Key)).Select(static field => field.Definition.Key)), Is.EqualTo(expected));
    }
}
