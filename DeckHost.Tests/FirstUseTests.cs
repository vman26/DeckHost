using Avalonia.Controls;
using DeckHost.App.Platform;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace DeckHost.Tests;

/// <summary>The first close to the tray: DeckHost says once that it keeps running.</summary>
public class TrayCloseNoticeTests
{
    private static readonly AppSettingsData TrayOn = new(CloseToTray: true);

    [Test]
    public void Decide_FirstCloseToTheTray_AsksFirst()
    {
        // Arrange
        var settings = TrayOn;

        // Act
        var outcome = TrayCloseNotice.Decide(WindowCloseReason.WindowClosing, exiting: false, settings);

        // Assert
        Assert.That(outcome, Is.EqualTo(WindowCloseOutcome.AskFirst));
    }

    [Test]
    public void Decide_NoticeShownBefore_HidesToTheTraySilently()
    {
        // Arrange
        var settings = TrayOn with { TrayNoticeShown = true };

        // Act
        var outcome = TrayCloseNotice.Decide(WindowCloseReason.WindowClosing, exiting: false, settings);

        // Assert
        Assert.That(outcome, Is.EqualTo(WindowCloseOutcome.HideToTray));
    }

    [Test]
    public void Decide_CloseToTrayOff_Closes()
    {
        // Arrange
        var settings = new AppSettingsData(CloseToTray: false);

        // Act
        var outcome = TrayCloseNotice.Decide(WindowCloseReason.WindowClosing, exiting: false, settings);

        // Assert
        Assert.That(outcome, Is.EqualTo(WindowCloseOutcome.Close));
    }

    [TestCase(WindowCloseReason.OSShutdown, false)]
    [TestCase(WindowCloseReason.ApplicationShutdown, false)]
    [TestCase(WindowCloseReason.WindowClosing, true)]
    public void Decide_ShutdownOrExiting_ClosesWithoutAsking(WindowCloseReason reason, bool exiting)
    {
        // Arrange
        var settings = TrayOn;

        // Act
        var outcome = TrayCloseNotice.Decide(reason, exiting, settings);

        // Assert
        Assert.That(outcome, Is.EqualTo(WindowCloseOutcome.Close));
    }

    [Test]
    public void Answer_KeepRunning_RemembersTheNoticeAndKeepsTheTray()
    {
        // Arrange
        var settings = TrayOn;

        // Act
        var answered = TrayCloseNotice.Answer(settings, keepRunning: true);

        // Assert
        Assert.That(answered, Is.EqualTo(TrayOn with { TrayNoticeShown = true }));
    }

    [Test]
    public void Answer_Quit_RemembersTheNoticeAndTurnsCloseToTrayOff()
    {
        // Arrange
        var settings = TrayOn;

        // Act
        var answered = TrayCloseNotice.Answer(settings, keepRunning: false);

        // Assert
        Assert.That(answered, Is.EqualTo(TrayOn with { TrayNoticeShown = true, CloseToTray = false }));
    }
}

/// <summary>Where the welcome guide puts its card.</summary>
public class GuidePlacementTests
{
    private const double Gap = 12;
    private static readonly Avalonia.Size Window = new(1440, 920);
    private static readonly Avalonia.Size Card = new(380, 260);

    [Test]
    public void Beside_APartOnTheRight_GoesLeftOfIt()
    {
        // Arrange
        var list = new Avalonia.Rect(1120, 160, 320, 200);

        // Act
        var place = GuidePlacement.Beside(list, Card, Window, Gap);

        // Assert
        Assert.That(place, Is.EqualTo(new Avalonia.Point(list.X - Gap - Card.Width, list.Y)));
    }

    [Test]
    public void Beside_APartOnTheLeft_GoesRightOfIt()
    {
        // Arrange
        var device = new Avalonia.Rect(10, 60, 220, 54);

        // Act
        var place = GuidePlacement.Beside(device, Card, Window, Gap);

        // Assert
        Assert.That(place, Is.EqualTo(new Avalonia.Point(device.Right + Gap, device.Y)));
    }

    [Test]
    public void Beside_APartAtTheBottom_StaysInsideTheWindow()
    {
        // Arrange
        var settings = new Avalonia.Rect(10, 840, 220, 36);

        // Act
        var place = GuidePlacement.Beside(settings, Card, Window, Gap);

        // Assert
        Assert.That(place.Y, Is.EqualTo(Window.Height - Card.Height - Gap));
    }

    [Test]
    public void Beside_ALargePartWithoutRoomOnEitherSide_CoversTheSideWithMostRoom()
    {
        // Arrange
        var device = new Avalonia.Rect(260, 180, 780, 580);

        // Act
        var place = GuidePlacement.Beside(device, Card, Window, Gap);

        // Assert
        Assert.That(place.X, Is.EqualTo(Window.Width - Card.Width - Gap));
    }

    [Test]
    public void OverTheBottomOf_TheDevice_IsInTheMiddleAtItsBottom()
    {
        // Arrange
        var device = new Avalonia.Rect(260, 180, 700, 580);

        // Act
        var place = GuidePlacement.OverTheBottomOf(device, Card, Window, Gap);

        // Assert
        Assert.That(place, Is.EqualTo(new Avalonia.Point(device.Center.X - Card.Width / 2, device.Bottom - Gap - Card.Height)));
    }
}

/// <summary>The empty layout's hint: "Drag an action here", until the first binding.</summary>
public class EmptyDeckHintTests
{
    private static ControlItemViewModel Key(string id) => new(new PhysicalControl(id, id, ControlType.Key, new Rect(0, 0, 10, 10),
        InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage | OutputCapabilities.Text, 112, 112));

    [Test]
    public void IsEmptyDeck_NoControlHasABinding_IsTrue()
    {
        // Arrange
        var controls = new[] { Key("key.0"), Key("key.1") };

        // Act
        var empty = MainViewModel.IsEmptyDeck(controls);

        // Assert
        Assert.That(empty, Is.True);
    }

    [Test]
    public void IsEmptyDeck_OneControlHasABinding_IsFalse()
    {
        // Arrange
        var play = SystemPluginSet.Create()
            .SelectMany(plugin => plugin.Actions.Select(action => ActionItemViewModel.Create(plugin.Id, plugin.Name, action)))
            .First(action => action.Name == "Play / Pause");
        var bound = Key("key.1");
        bound.AssignedBinding = new ControlBindingViewModel(
            new ControlBinding(bound.Id, ProfileActionKind.Single, play.ToActionReference(), new ControlAppearance(), []), play, []);
        var controls = new[] { Key("key.0"), bound };

        // Act
        var empty = MainViewModel.IsEmptyDeck(controls);

        // Assert
        Assert.That(empty, Is.False);
    }

    [Test]
    public void IsEmptyDeck_NoControls_IsFalse()
    {
        // Arrange
        var controls = Array.Empty<ControlItemViewModel>();

        // Act
        var empty = MainViewModel.IsEmptyDeck(controls);

        // Assert
        Assert.That(empty, Is.False);
    }
}
