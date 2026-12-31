using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Rendering;
using DeckHost.Core.State;
using SkiaSharp;

namespace DeckHost.Tests;

/// <summary>The colored tile behind an action: which actions and controls can have it, and that they draw it.</summary>
public sealed class ColoredTileTests
{
    private const string Device = "test";
    private const string Control = "key.0";
    private const int KeySize = 112;
    private const int NearTheCorner = 12;

    private static DeckActionBase Action(string id) =>
        (DeckActionBase)SystemPluginSet.Create().SelectMany(static plugin => plugin.Actions).Single(action => action.Id == id);

    private static SKColor DrawNearTheCorner(IDeckAction action, bool withTile)
    {
        using var store = new VariableStore();
        store.Publish(VariableKeys.For(Device, Control, VariableKeys.AppearanceTile), withTile ? "true" : string.Empty);
        using var resources = new SkiaDrawingResources();
        using var bitmap = new SKBitmap(KeySize, KeySize);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        action.Render(new SkiaRenderContext(canvas, KeySize, KeySize, Device, Control, store, resources));
        canvas.Flush();
        return bitmap.GetPixel(KeySize / 2, NearTheCorner / 2);
    }

    [TestCase("builtin.show-variable")]
    [TestCase("builtin.counter")]
    [TestCase("builtin.timer")]
    [TestCase("builtin.clock")]
    [TestCase("system.info")]
    public void Render_AReadoutWithTheTileChosen_DrawsIt(string id)
    {
        // Arrange
        var action = Action(id);

        // Act
        var with = DrawNearTheCorner(action, withTile: true);
        var without = DrawNearTheCorner(action, withTile: false);

        // Assert
        Assert.That((without, with != SKColors.Black, action.HasTile), Is.EqualTo((SKColors.Black, true, true)));
    }

    [Test]
    public void CanHaveTile_AKnobThatShowsOnATouchZone_IsFalse()
    {
        // Arrange
        var knob = new PhysicalControl("encoder.0", "Knob 1", ControlType.Encoder, default, InputCapabilities.Rotate, OutputCapabilities.None) { DisplayControlId = "touch.0" };

        // Act
        var can = ControlCustomizationViewModel.CanHaveTile(knob, Item("builtin.counter"));

        // Assert
        Assert.That(can, Is.False);
    }

    [TestCase(KeySize, KeySize, true)]
    [TestCase(176, KeySize, false)]
    public void CanHaveTile_AKeyAndAWideZone_OnlyTheKeyCan(int width, int height, bool expected)
    {
        // Arrange
        var control = new PhysicalControl(Control, "Key 1", ControlType.Key, default, InputCapabilities.Press, OutputCapabilities.ColorImage, width, height);

        // Act
        var can = ControlCustomizationViewModel.CanHaveTile(control, Item("builtin.counter"));

        // Assert
        Assert.That(can, Is.EqualTo(expected));
    }

    private static ActionItemViewModel Item(string id)
    {
        var plugin = SystemPluginSet.Create().Single(plugin => plugin.Actions.Any(action => action.Id == id));
        return ActionItemViewModel.Create(plugin.Id, plugin.Name, Action(id));
    }
}
