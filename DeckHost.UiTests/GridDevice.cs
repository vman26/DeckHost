using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.UiTests;

/// <summary>A 5×2 grid of keys that shows nothing.</summary>
internal sealed class GridDevice : IDevicePlugin, IDeviceOutput
{
    public const string DeviceId = "test.grid";
    public const int Keys = 10;

    public string Id => DeviceId;

    public string Name => "Test deck";

    public IReadOnlyCollection<DeviceDefinition> Devices { get; } =
    [
        new DeviceDefinition(DeviceId, "Test deck",
            [.. Enumerable.Range(0, Keys).Select(static index => new PhysicalControl($"key.{index}", $"Key {index + 1}", ControlType.Key,
                new Rect(index % 5 * 110, index / 5 * 110, 100, 100), InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage | OutputCapabilities.Text, 72, 72))], true),
    ];

    public IDeviceOutput Output => this;

    public event EventHandler? DevicesChanged
    {
        add { }
        remove { }
    }

    public Task InitializeAsync(IDevicePluginContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    public bool TryPushImage(string deviceId, string controlId, ReadOnlySpan<byte> rgba, int width, int height, out string? error)
    {
        error = null;
        return true;
    }

    public bool TrySetLight(string deviceId, string controlId, byte red, byte green, byte blue, out string? error)
    {
        error = null;
        return true;
    }

    public void Clear(string deviceId)
    {
    }

    public void Dispose()
    {
    }
}
