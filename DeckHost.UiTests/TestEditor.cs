using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.Profiles;
using DeckHost.Core.State;
using DeckHost.Core.StreamDeck;

namespace DeckHost.UiTests;

/// <summary>The editor with a running host, two devices of two keys each and DeckHost's own actions.</summary>
internal sealed class TestEditor(MainViewModel main, DeviceHostService host, VariableStore store, PluginCatalog catalog, string root, StreamDeckRuntime? streamDeck = null) : IAsyncDisposable
{
    public const string EditedDevice = "test.edited";
    public const string OtherDevice = "test.other";

    public MainViewModel Main { get; } = main;

    public DeviceHostService Host { get; } = host;

    public PluginCatalog Catalog { get; } = catalog;

    /// <summary>A folder of its own, deleted with it.</summary>
    public string Root { get; } = root;

    public string Shown => Main.SelectedProfile!.Id;

    /// <param name="saves">Keeps the profiles in a file in <see cref="Root"/>, so there is something to back up.</param>
    /// <param name="withKnobs">Adds two knobs that show themselves on two touch zones, and a swipe over those zones.</param>
    /// <param name="withStreamDeck">Stream Deck plugins can be installed.</param>
    public static async Task<TestEditor> OpenAsync(bool saves = false, bool withKnobs = false, bool withStreamDeck = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "deckhost-editor-" + Guid.NewGuid().ToString("N"));
        var store = new VariableStore();
        var devices = new TwoDevices(withKnobs);
        var streamDeck = withStreamDeck ? new StreamDeckRuntime(Path.Combine(root, "data"), Path.Combine(root, "logs"), static (_, _) => { }) : null;
        var catalog = new PluginCatalog(root, [devices], SystemPluginSet.Create(), SystemPluginSet.RequiredPluginIds, streamDeck);
        var host = new DeviceHostService([devices], catalog.EnabledApplicationPlugins, store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        return new TestEditor(saves ? new MainViewModel(host, catalog, new ProfileStore(Path.Combine(root, "profiles.json"))) : new MainViewModel(host, catalog), host, store, catalog, root, streamDeck);
    }

    public async ValueTask DisposeAsync()
    {
        Main.Dispose();
        await Host.DisposeAsync();
        store.Dispose();
        Catalog.Dispose();
        streamDeck?.Dispose();
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class TwoDevices(bool withKnobs) : IDevicePlugin, IDeviceOutput
    {
        public string Id => "test.two";

        public string Name => "Two devices";

        public IReadOnlyCollection<DeviceDefinition> Devices { get; } = [Device(EditedDevice, withKnobs ? Knobs() : []), Device(OtherDevice, [])];

        private static DeviceDefinition Device(string id, IEnumerable<PhysicalControl> more) => new(id, id,
            [.. Enumerable.Range(0, 2).Select(static index => new PhysicalControl($"key.{index}", $"Key {index + 1}", ControlType.Key,
                new Rect(index * 10, 0, 10, 10), InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.LongPress, OutputCapabilities.ColorImage | OutputCapabilities.Text, 8, 8)),
                .. more],
            true);

        private static IEnumerable<PhysicalControl> Knobs() =>
        [
            .. Enumerable.Range(0, 2).Select(static index => new PhysicalControl($"touch.{index}", $"Touch {index + 1}", ControlType.TouchSurface,
                new Rect(index * 20, 12, 20, 10), InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage | OutputCapabilities.Text, 16, 8)),
            new PhysicalControl("touch.swipe", "Swipe", ControlType.TouchSurface, new Rect(0, 23, 40, 4), InputCapabilities.Swipe, OutputCapabilities.None),
            .. Enumerable.Range(0, 2).Select(static index => new PhysicalControl($"encoder.{index}", $"Knob {index + 1}", ControlType.Encoder,
                new Rect(index * 20, 30, 10, 10), InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.Rotate, OutputCapabilities.None)
            {
                DisplayControlId = $"touch.{index}",
            }),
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
}
