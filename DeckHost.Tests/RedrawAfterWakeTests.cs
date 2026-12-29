using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.State;
using DeckHost.Device.MiraBox;

namespace DeckHost.Tests;

/// <summary>A device that lost power while the computer slept gets everything again.</summary>
public sealed class RedrawAfterWakeTests : IDisposable
{
    private const string Key = "usb-key";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "deckhost-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Test]
    public async Task RedrawDevices_NothingChanged_SendsEveryImageAndLightAgain()
    {
        // Arrange
        using var store = new VariableStore();
        var device = new FakeDevicePlugin();
        await using var host = new DeviceHostService([device], [], store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        device.PushedImages.Clear();
        device.Lights.Clear();

        // Act
        host.RedrawDevices();
        await host.WhenIdleAsync();

        // Assert
        Assert.That(device.PushedImages, Is.EquivalentTo(new[] { "key.0", "key.1" }));
        Assert.That(device.Lights.Select(static light => light.ControlId), Has.Member("encoder.0"));
    }

    [TestCase(false, 0)]
    [TestCase(true, 1)]
    public void AssignSessions_TheSameDeviceAgain_ConnectsOnlyWhenItWasPluggedIn(bool pluggedIn, int expected)
    {
        // Arrange
        using var plugin = new MiraBoxDevicePlugin(_directory);
        var device = new MiraBoxDeviceInfo(Key, MiraBoxModels.N4Pro.OriginType, 0x5548, 0x1008, "123", "1.0", 800, 480, 112, 112, 1, 15, false, 0, 0, 0, 0, true, 4);
        plugin.AssignSessions([device], new HashSet<string>(), []);
        var changes = new List<(string DeviceId, string State, string Message)>();

        // Act
        plugin.AssignSessions([device], pluggedIn ? new HashSet<string> { Key } : [], changes);

        // Assert
        Assert.That(changes.Count(static change => change.State == "Connected"), Is.EqualTo(expected));
    }
}
