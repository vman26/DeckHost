using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Models;
using DeckHost.Core.State;

namespace DeckHost.Tests;

/// <summary>A device nobody uses goes dark, and the press that wakes it does nothing else.</summary>
public sealed class SleepTests : IAsyncDisposable
{
    private const string PluginId = "test.plugin";
    private const string ActionId = "test.action";
    private const string Key = "key.0";
    private const string OtherKey = "key.1";
    private const string Knob = "encoder.0";
    private const int DimPercent = 20;
    private const int Full = 100;
    private const byte DimmedBlue = 0xFF * DimPercent / Full;
    private static readonly TimeSpan DimAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Longer = SleepAfter + TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Shorter = SleepAfter - TimeSpan.FromMinutes(1);
    private static readonly (string, byte, byte, byte) DarkKnob = (Knob, 0, 0, 0);

    private readonly FakeDevicePlugin _device = new();
    private readonly SolidAction _action = new(ActionId, 0xFF00FF00);
    private readonly VariableStore _store = new();
    private readonly DeviceProfile _profile = new("p1", "P", FakeDevicePlugin.DeviceId,
        [Bindings.Single(Key, PluginId, ActionId), Bindings.Single(Knob, PluginId, ActionId, new RgbFeedback("00FF00", "0000FF"))]);
    private readonly DeviceHostService _host;

    public SleepTests()
    {
        _host = new DeviceHostService([_device], [new TestApplicationPlugin(PluginId, _action)], _store);
        _host.SetProfiles([_profile]);
        _host.SetIdleBehavior(new IdleBehavior(DimAfter, DimPercent, SleepAfter));
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _store.Dispose();
    }

    private async Task StartAsync()
    {
        await _host.StartAsync(CancellationToken.None);
        await _host.WhenIdleAsync();
    }

    /// <summary>Lets the host look as if this much time passed, with nothing sent before it left in the lists.</summary>
    private Task PassAsync(TimeSpan time)
    {
        _device.PushedImages.Clear();
        _device.Lights.Clear();
        return _host.RefreshLiveControlsAsync(DateTimeOffset.UtcNow + time);
    }

    private async Task StartAsleepAsync()
    {
        await StartAsync();
        await PassAsync(Longer);
        _device.PushedImages.Clear();
        _device.Lights.Clear();
    }

    private Task InputAsync(InputCapabilities input, string controlId = Key)
    {
        _host.ReportInput(new DeviceInputEvent(FakeDevicePlugin.DeviceId, controlId, input, 1));
        return _host.WhenIdleAsync();
    }

    [Test]
    public async Task RefreshLiveControls_UnusedLongEnough_TurnsKeysAndLightsOff()
    {
        // Arrange
        await StartAsync();

        // Act
        await PassAsync(Longer);

        // Assert
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
        Assert.That(_device.Lights, Is.EqualTo(new[] { DarkKnob }));
    }

    [Test]
    public async Task RefreshLiveControls_UsedRecently_StaysOn()
    {
        // Arrange
        await StartAsync();

        // Act
        await PassAsync(Shorter);

        // Assert
        Assert.That(_device.PushedImages, Is.Empty);
    }

    [Test]
    public async Task RefreshLiveControls_SleepOff_StaysOn()
    {
        // Arrange
        await StartAsync();
        _host.SetIdleBehavior(IdleBehavior.AlwaysOn);

        // Act
        await PassAsync(Longer);

        // Assert
        Assert.That(_device.PushedImages, Is.Empty);
    }

    [Test]
    public async Task Render_WhileAsleep_SendsNothingButKeepsTheEditorsPicture()
    {
        // Arrange
        await StartAsleepAsync();
        var drawnBefore = _action.Renders.Count;

        // Act
        _host.Redraw(FakeDevicePlugin.DeviceId);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_action.Renders, Has.Count.GreaterThan(drawnBefore));
        Assert.That(_device.PushedImages, Is.Empty);
    }

    [Test]
    public async Task ReportInput_WhileAsleep_BringsKeysAndLightsBackWithoutRunningAnything()
    {
        // Arrange
        await StartAsleepAsync();

        // Act
        await InputAsync(InputCapabilities.Press);
        await InputAsync(InputCapabilities.LongPress);
        await InputAsync(InputCapabilities.Release);

        // Assert
        Assert.That(_action.Executions, Is.Empty);
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
        Assert.That(_device.Lights, Is.EqualTo(new[] { (Knob, (byte)0, (byte)0, (byte)0xFF) }));
    }

    [Test]
    public async Task ReportInput_TheNextPressAfterWaking_RunsTheAction()
    {
        // Arrange
        await StartAsleepAsync();
        await InputAsync(InputCapabilities.Press);
        await InputAsync(InputCapabilities.Release);

        // Act
        await InputAsync(InputCapabilities.Press);

        // Assert
        Assert.That(_action.Executions.Select(static execution => execution.EventType), Is.EqualTo(new[] { InputCapabilities.Press }));
    }

    [Test]
    public async Task ReportInput_ReleaseOfAKeyHeldSinceBeforeItSlept_EndsThePress()
    {
        // Arrange (push to talk, held longer than the time to sleep)
        await StartAsync();
        await InputAsync(InputCapabilities.Press);
        await PassAsync(Longer);

        // Act
        await InputAsync(InputCapabilities.Release);

        // Assert
        Assert.That(_action.Executions.Select(static execution => execution.EventType), Is.EqualTo(new[] { InputCapabilities.Press, InputCapabilities.Release }));
    }

    [Test]
    public async Task SimulateInput_WhileAsleep_WakesAndRunsTheAction()
    {
        // Arrange (the editor and the desktop deck still show the keys)
        await StartAsleepAsync();

        // Act
        _host.SimulateInput(new DeviceInputEvent(FakeDevicePlugin.DeviceId, Key, InputCapabilities.Press, 1));
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_action.Executions, Has.Count.EqualTo(1));
        Assert.That(_device.PushedImages, Is.Not.Empty);
    }

    [Test]
    public async Task SetProfiles_TheSameLayoutsWhileAsleep_StaysDark()
    {
        // Arrange (what the app sends when another profile follows the app in front)
        await StartAsleepAsync();

        // Act
        _host.SetProfiles([_profile with { Bindings = [.. _profile.Bindings] }]);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.PushedImages, Is.Empty);
    }

    [Test]
    public async Task SetProfiles_AnEditedLayoutWhileAsleep_Wakes()
    {
        // Arrange
        await StartAsleepAsync();

        // Act
        _host.SetProfiles([_profile with { Bindings = [Bindings.Single(OtherKey, PluginId, ActionId)] }]);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
    }

    [Test]
    public async Task SetLockScreen_UnlockedWhileAsleep_Wakes()
    {
        // Arrange
        await StartAsleepAsync();
        _host.SetLockScreen(DeviceLockScreen.Off);
        await _host.WhenIdleAsync();
        _device.PushedImages.Clear();

        // Act
        _host.SetLockScreen(null);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
    }

    [Test]
    public async Task WakeDevices_WhileAsleep_Wakes()
    {
        // Arrange
        await StartAsleepAsync();

        // Act
        _host.WakeDevices();
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
    }

    [Test]
    public async Task RedrawDevices_WhileAsleep_TurnsTheScreenOffAgain()
    {
        // Arrange
        await StartAsleepAsync();

        // Act
        _host.RedrawDevices();
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
        Assert.That(_device.Lights, Is.EqualTo(new[] { DarkKnob }));
    }

    [Test]
    public async Task RequestRedraw_WhileAsleep_TurnsTheScreenOffAgain()
    {
        // Arrange (the N4 Pro shows its idle screen over the keys while it saves it)
        await StartAsleepAsync();

        // Act
        _device.Context!.RequestRedraw(FakeDevicePlugin.DeviceId);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.PushedImages, Is.EquivalentTo(new[] { Key, OtherKey }));
        Assert.That(_device.Lights, Is.EqualTo(new[] { DarkKnob }));
    }

    [Test]
    public async Task SetConnected_PluggedInAgain_IsAwake()
    {
        // Arrange
        await StartAsleepAsync();
        _device.SetConnected(false);
        await _host.WhenIdleAsync();

        // Act
        _device.SetConnected(true);
        await _host.WhenIdleAsync();
        await InputAsync(InputCapabilities.Press);

        // Assert
        Assert.That(_action.Executions, Has.Count.EqualTo(1));
    }

    // ---------------------------------------------------------------- dimming and the backlight

    [TestCase(1, new int[0])]
    [TestCase(3, new[] { DimPercent })]
    [TestCase(6, new[] { 0 })]
    public async Task RefreshLiveControls_UnusedForAWhile_DimsThenTurnsTheBacklightOff(int minutes, int[] expected)
    {
        // Arrange
        await StartAsync();

        // Act
        await PassAsync(TimeSpan.FromMinutes(minutes));

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(expected));
    }

    [Test]
    public async Task RefreshLiveControls_LongEnoughToDim_DimsTheLightsAndKeepsTheKeys()
    {
        // Arrange
        await StartAsync();

        // Act
        await PassAsync(Shorter);

        // Assert
        Assert.That(_device.Lights, Is.EqualTo(new[] { (Knob, (byte)0, (byte)0, DimmedBlue) }));
        Assert.That(_device.PushedImages, Is.Empty);
    }

    [Test]
    public async Task ReportInput_WhileDimmed_BrightensAndRunsTheAction()
    {
        // Arrange
        await StartAsync();
        await PassAsync(Shorter);

        // Act
        await InputAsync(InputCapabilities.Press);

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(new[] { DimPercent, Full }));
        Assert.That(_action.Executions, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ReportInput_WhileAsleep_TurnsTheBacklightOn()
    {
        // Arrange
        await StartAsleepAsync();

        // Act
        await InputAsync(InputCapabilities.Press);

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(new[] { 0, Full }));
    }

    [Test]
    public async Task SetLockScreen_Off_TurnsTheBacklightOffUntilUnlocked()
    {
        // Arrange
        await StartAsync();

        // Act
        _host.SetLockScreen(DeviceLockScreen.Off);
        _host.SetLockScreen(null);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(new[] { 0, Full }));
    }

    [Test]
    public async Task SetLockScreen_ABackgroundWithABrightness_SetsTheBacklight()
    {
        // Arrange
        const int LockBacklight = 40;
        await StartAsync();

        // Act
        _host.SetLockScreen(new DeviceLockScreen(new ProfileBackground(), LightsOff: false, LockBacklight));
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(new[] { LockBacklight }));
    }

    [Test]
    public async Task SetConnected_PluggedInAgainAfterSleeping_GetsItsBacklightBack()
    {
        // Arrange
        await StartAsleepAsync();
        _device.SetConnected(false);
        await _host.WhenIdleAsync();

        // Act
        _device.SetConnected(true);
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(new[] { 0, Full }));
    }

    [Test]
    public async Task DisposeAsync_WhileAsleep_LeavesTheBacklightOn()
    {
        // Arrange
        await StartAsleepAsync();

        // Act
        await _host.DisposeAsync();

        // Assert
        Assert.That(_device.Backlights, Is.EqualTo(new[] { 0, Full }));
    }

    // ---------------------------------------------------------------- the setting

    [TestCase(0, null)]
    [TestCase(-1, null)]
    [TestCase(10, 10)]
    public void IdleBehavior_FromTheSavedMinutes_IsATimeOrNever(int minutes, int? expected)
    {
        // Arrange
        var settings = new AppSettingsData(SleepAfterMinutes: minutes, DimAfterMinutes: minutes);

        // Act
        var idle = settings.IdleBehavior;

        // Assert
        Assert.That((idle.DimAfter?.TotalMinutes, idle.SleepAfter?.TotalMinutes), Is.EqualTo(((double?)expected, (double?)expected)));
    }

    [TestCase(10, 5, true)]
    [TestCase(5, 5, true)]
    [TestCase(5, 10, false)]
    public void IdleHintFor_TurningOffBeforeDimming_SaysSo(int dimAfter, int sleepAfter, bool expected)
    {
        // Act
        var hint = AppSettingsViewModel.IdleHintFor(dimAfter, sleepAfter);

        // Assert
        Assert.That(hint.StartsWith("It turns off before it would dim", StringComparison.Ordinal), Is.EqualTo(expected));
    }

    [TestCase(0, "Never")]
    [TestCase(1, "After 1 minute")]
    [TestCase(15, "After 15 minutes")]
    [TestCase(60, "After 1 hour")]
    public void SleepText_Minutes_ReadsNaturally(int minutes, string expected)
    {
        // Act
        var text = AppSettingsViewModel.SleepText(minutes);

        // Assert
        Assert.That(text, Is.EqualTo(expected));
    }
}
