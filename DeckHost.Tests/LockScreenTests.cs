using DeckHost.App.Platform;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Models;
using DeckHost.Core.State;
using System.Collections.Concurrent;

namespace DeckHost.Tests;

/// <summary>While the computer is locked, the devices show the lock screen and their keys do nothing.</summary>
public sealed class LockScreenTests : IAsyncDisposable
{
    private const string PluginId = "test.plugin";
    private const string ActionId = "test.action";
    private const string Key = "key.0";
    private const string Knob = "encoder.0";
    private const uint ActionColor = 0xFF00FF00;
    private const string LockColor = "#112233";
    private static readonly (byte, byte, byte) Black = (0, 0, 0);

    private readonly FakeDevicePlugin _device = new();
    private readonly SolidAction _action = new(ActionId, ActionColor);
    private readonly VariableStore _store = new();
    private readonly ConcurrentDictionary<string, (byte, byte, byte)> _shown = new();
    private readonly DeviceHostService _host;

    public LockScreenTests()
    {
        _host = new DeviceHostService([_device], [new TestApplicationPlugin(PluginId, _action)], _store);
        _host.ControlFrameRendered += frame => _shown[frame.ControlId] = (frame.Rgba[0], frame.Rgba[1], frame.Rgba[2]);
        _host.SetProfiles([new DeviceProfile("p1", "P", FakeDevicePlugin.DeviceId,
            [Bindings.Single(Key, PluginId, ActionId), Bindings.Single(Knob, PluginId, ActionId, new RgbFeedback("00FF00", "0000FF"))])]);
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

    private Task SetLockScreenAsync(DeviceLockScreen? screen)
    {
        _host.SetLockScreen(screen);
        return _host.WhenIdleAsync();
    }

    private Task InputAsync(InputCapabilities input)
    {
        _host.ReportInput(new DeviceInputEvent(FakeDevicePlugin.DeviceId, Key, input, 1));
        return _host.WhenIdleAsync();
    }

    [Test]
    public async Task SetLockScreen_Off_ShowsBlackKeys()
    {
        // Arrange
        await StartAsync();

        // Act
        await SetLockScreenAsync(DeviceLockScreen.Off);

        // Assert
        Assert.That(_shown[Key], Is.EqualTo(Black));
    }

    [Test]
    public async Task SetLockScreen_Off_TurnsTheLightsOff()
    {
        // Arrange
        _host.SetDeviceLight(FakeDevicePlugin.DeviceId, new LightStyle("FF0000"));
        await StartAsync();

        // Act
        await SetLockScreenAsync(DeviceLockScreen.Off);

        // Assert
        Assert.That(_device.Lights.Last(), Is.EqualTo((Knob, (byte)0, (byte)0, (byte)0)));
    }

    [Test]
    public async Task SetLockScreen_ABackground_CoversTheKeys()
    {
        // Arrange
        await StartAsync();

        // Act
        await SetLockScreenAsync(new DeviceLockScreen(new ProfileBackground(LockColor), LightsOff: false));

        // Assert
        Assert.That(_shown[Key], Is.EqualTo(((byte)0x11, (byte)0x22, (byte)0x33)));
    }

    [Test]
    public async Task SetLockScreen_ABackgroundFollowingAVariable_ChangesWithIt()
    {
        // Arrange
        const string Variable = "vars.alarm";
        var layer = new BackgroundLayer(BackgroundLayerKinds.Solid) { Color = "#FF0000", Binding = new BackgroundBinding(Variable, BackgroundBindingTargets.Visible) { Min = 1 } };
        await StartAsync();
        await SetLockScreenAsync(new DeviceLockScreen(new ProfileBackground("#000000") { Layers = [layer] }, LightsOff: false));

        // Act
        _store.Publish(Variable, "1");
        await _host.WhenIdleAsync();

        // Assert
        Assert.That(_shown[Key], Is.EqualTo(((byte)0xFF, (byte)0, (byte)0)));
    }

    [Test]
    public async Task ReportInput_WhileLocked_RunsNothing()
    {
        // Arrange
        await StartAsync();
        await SetLockScreenAsync(DeviceLockScreen.Off);

        // Act
        await InputAsync(InputCapabilities.Press);
        await InputAsync(InputCapabilities.Release);

        // Assert
        Assert.That(_action.Executions, Is.Empty);
    }

    [Test]
    public async Task ReportInput_ReleaseOfAKeyHeldWhenItLocked_StillEndsThePress()
    {
        // Arrange (the key that locks the computer is let go after it locked)
        await StartAsync();
        await InputAsync(InputCapabilities.Press);
        await SetLockScreenAsync(DeviceLockScreen.Off);

        // Act
        await InputAsync(InputCapabilities.Release);

        // Assert
        Assert.That(_action.Executions.Select(static execution => execution.EventType), Is.EqualTo(new[] { InputCapabilities.Press, InputCapabilities.Release }));
    }

    [Test]
    public async Task SetLockScreen_Null_BringsTheKeysBack()
    {
        // Arrange
        await StartAsync();
        var before = _shown[Key];
        await SetLockScreenAsync(DeviceLockScreen.Off);

        // Act
        await SetLockScreenAsync(null);
        await InputAsync(InputCapabilities.Press);

        // Assert
        Assert.That(_shown[Key], Is.EqualTo(before));
        Assert.That(_action.Executions, Has.Count.EqualTo(1));
    }

    // ---------------------------------------------------------------- the setting

    [Test]
    public void ScreenFor_LockedWithDefaultSettings_TurnsOff()
    {
        // Act
        var screen = LockedDeck.ScreenFor(locked: true, new AppSettingsData());

        // Assert
        Assert.That(screen, Is.EqualTo(DeviceLockScreen.Off));
    }

    [Test]
    public void ScreenFor_LockedWithABackground_ShowsIt()
    {
        // Arrange
        var background = new ProfileBackground(LockColor);

        // Act
        var screen = LockedDeck.ScreenFor(locked: true, new AppSettingsData(WhenLocked: LockedDeckModes.Background, LockBackground: background));

        // Assert
        Assert.That(screen, Is.EqualTo(new DeviceLockScreen(background, LightsOff: false)));
    }

    [TestCase(true, LockedDeckModes.KeepOn)]
    [TestCase(false, LockedDeckModes.Off)]
    [TestCase(false, LockedDeckModes.Background)]
    public void ScreenFor_KeptOnOrUnlocked_ShowsTheKeysAsUsual(bool locked, string mode)
    {
        // Act
        var screen = LockedDeck.ScreenFor(locked, new AppSettingsData(WhenLocked: mode));

        // Assert
        Assert.That(screen, Is.Null);
    }

    [Test]
    public void LockBackground_SavedInTheSettingsFile_ComesBackWithItsLayers()
    {
        // Arrange
        var settings = new AppSettingsData(LockBackground: new ProfileBackground(LockColor) { Layers = [new BackgroundLayer(BackgroundLayerKinds.Gradient) { Color = "#FF0000" }] });

        // Act
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettingsData>(System.Text.Json.JsonSerializer.Serialize(settings))!;

        // Assert
        Assert.That(loaded.LockBackground!.Color, Is.EqualTo(LockColor));
        Assert.That(loaded.LockBackground.Layers!.Single().Color, Is.EqualTo("#FF0000"));
    }
}

/// <summary>Reading the lock state and noticing that the computer slept.</summary>
public sealed class SessionWatcherTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Poll_TheComputerLocksAndUnlocks_ReportsEachChangeOnce()
    {
        // Arrange
        bool?[] readings = [false, true, true, false];
        var next = 0;
        var changes = new List<bool>();
        using var watcher = new SessionWatcher(() => readings[next++], static () => Start);
        watcher.LockedChanged += changes.Add;

        // Act
        foreach (var _ in readings)
        {
            watcher.Poll();
        }

        // Assert
        Assert.That(changes, Is.EqualTo(new[] { true, false }));
    }

    [Test]
    public void Poll_TheLockStateCanNoLongerBeRead_CountsAsUnlocked()
    {
        // Arrange
        bool? reading = true;
        using var watcher = new SessionWatcher(() => reading, static () => Start);
        watcher.Poll();

        // Act
        reading = null;
        watcher.Poll();

        // Assert
        Assert.That(watcher.IsLocked, Is.False);
    }

    [TestCase(3, 0)]
    [TestCase(600, 1)]
    public void Poll_TimeBetweenTwoReadings_WokeOnlyAfterALongGap(int seconds, int expected)
    {
        // Arrange
        var now = Start;
        var woke = 0;
        using var watcher = new SessionWatcher(static () => false, () => now);
        watcher.Woke += () => woke++;
        watcher.Poll();

        // Act
        now += TimeSpan.FromSeconds(seconds);
        watcher.Poll();

        // Assert
        Assert.That(woke, Is.EqualTo(expected));
    }

    [TestCase("yes\n", true)]
    [TestCase("no\n", false)]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void ParseLockedHint_LoginctlOutput_IsTheLockState(string? output, bool? expected)
    {
        // Act
        var locked = SessionWatcher.ParseLockedHint(output);

        // Assert
        Assert.That(locked, Is.EqualTo(expected));
    }

    [TestCase(0, true)]
    [TestCase(1, false)]
    [TestCase(-1, null)]
    public void ParseSessionInfo_WindowsSessionFlags_AreTheLockState(int flags, bool? expected)
    {
        // Arrange (level 1, padding, session id, session state, flags)
        int[] fields = [1, 0, 2, 0, flags, 0];

        // Act
        var locked = SessionWatcher.ParseSessionInfo(System.Runtime.InteropServices.MemoryMarshal.AsBytes<int>(fields));

        // Assert
        Assert.That(locked, Is.EqualTo(expected));
    }
}
