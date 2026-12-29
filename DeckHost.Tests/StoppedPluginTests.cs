using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.Tests;

/// <summary>A control whose plugin crashed and stays stopped: how it's found and what its card says.</summary>
public sealed class StoppedPluginTests
{
    private const string PluginId = "com.elgato.discord";
    private const string OtherPlugin = "other.plugin";
    private static readonly StoppedPlugin Discord = new(PluginId, "Discord", "Discord stopped 4 times in a row.");

    [Test]
    public void Find_AnActionOfTheStoppedPlugin_IsThatPlugin()
    {
        // Arrange
        var binding = Bindings.Single("key.0", PluginId, "mute");

        // Act
        var found = StoppedPluginViewModel.Find(binding, [Discord]);

        // Assert
        Assert.That(found, Is.EqualTo(Discord));
    }

    [Test]
    public void Find_AMultiActionWithAStepOfTheStoppedPlugin_IsThatPlugin()
    {
        // Arrange
        var step = new MultiActionStep(0, Bindings.Reference(PluginId, "mute"));
        var binding = Bindings.Single("key.0", OtherPlugin, "multi") with { ActionKind = ProfileActionKind.MultiAction, Steps = [step] };

        // Act
        var found = StoppedPluginViewModel.Find(binding, [Discord]);

        // Assert
        Assert.That(found, Is.EqualTo(Discord));
    }

    [Test]
    public void Find_AnActionOfAPluginThatRuns_IsNull()
    {
        // Arrange
        var binding = Bindings.Single("key.0", OtherPlugin, "mute");

        // Act
        var found = StoppedPluginViewModel.Find(binding, [Discord]);

        // Assert
        Assert.That(found, Is.Null);
    }

    [Test]
    public void Message_AStoppedPlugin_SaysWhatHappened()
    {
        // Act
        var card = new StoppedPluginViewModel(Discord, null);

        // Assert
        Assert.That((card.Title, card.Message), Is.EqualTo(("Discord stopped working", Discord.Problem)));
    }

    [Test]
    public void ToolTipText_AControlOfAStoppedPlugin_SaysHowToRestartIt()
    {
        // Arrange
        var control = new PhysicalControl("key.0", "Key 1", ControlType.Key, new Rect(0, 0, 10, 10), InputCapabilities.Press, OutputCapabilities.ColorImage);
        var action = ActionItemViewModel.Create(PluginId, "Discord", new RecordingAction("mute"));
        var item = new ControlItemViewModel(control) { AssignedBinding = new ControlBindingViewModel(Bindings.Single("key.0", PluginId, "mute"), action, []) };

        // Act
        item.StoppedPlugin = "Discord";

        // Assert
        Assert.That(item.ToolTipText, Does.Contain("Discord stopped working; select the control to restart it."));
    }
}
