using Avalonia.Headless.NUnit;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;

namespace DeckHost.UiTests;

/// <summary>The action list's checkbox: only actions made for the selected control.</summary>
public sealed class ActionFilterTests : IDisposable
{
    private const string Key = "key.0";
    private const string Knob = "encoder.0";
    private const string DialAction = "test.dial";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "deckhost-filter-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [AvaloniaTest]
    [TestCase(false, Key, true)]
    [TestCase(true, Key, false)]
    [TestCase(true, Knob, true)]
    public async Task OnlyCompatibleActions_APluginsDialAction_IsHiddenOnlyForAKeyWithTheFilterOn(bool filter, string controlId, bool listed)
    {
        // Arrange
        using var store = new VariableStore();
        var device = new KeyAndKnobDevice();
        using var catalog = new PluginCatalog(_root, [device], [.. SystemPluginSet.Create(), new DialPlugin()], SystemPluginSet.RequiredPluginIds);
        await using var host = new DeviceHostService([device], catalog.EnabledApplicationPlugins, store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        using var main = new MainViewModel(host, catalog);
        main.OnlyCompatibleActions = filter;

        // Act
        main.SelectedControl = main.ControlItems.First(item => item.Id == controlId);

        // Assert
        var shown = main.ActionGroups.SelectMany(static group => group.Actions).Any(static action => action.Id == DialAction);
        Assert.That(shown, Is.EqualTo(listed));
    }

    private sealed class DialPlugin : IApplicationPlugin
    {
        public string Id => "test.dials";

        public string Name => "Dials";

        public IReadOnlyCollection<IDeckAction> Actions { get; } = [new DialOnlyAction()];
    }

    private sealed class DialOnlyAction : IDeckAction, IPlacementAdvice
    {
        public string Id => DialAction;

        public string Name => "Dial";

        public InputCapabilities RequiredInputs => InputCapabilities.None;

        public OutputCapabilities RequiredOutputs => OutputCapabilities.None;

        public string? AdviceFor(PhysicalControl control) => IsMadeFor(control) ? null : "Made for dials.";

        public bool IsMadeFor(PhysicalControl control) => control.Type == ControlType.Encoder;

        public void Execute(ActionContext context)
        {
        }

        public void Render(IRenderContext context)
        {
        }
    }

    private sealed class KeyAndKnobDevice : IDevicePlugin, IDeviceOutput
    {
        public string Id => "test.key-and-knob";

        public string Name => "Key and knob";

        public IReadOnlyCollection<DeviceDefinition> Devices { get; } =
        [
            new DeviceDefinition("test.key-and-knob", "Key and knob",
            [
                new PhysicalControl(Key, "Key 1", ControlType.Key, new Rect(0, 0, 10, 10),
                    InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage | OutputCapabilities.Text, 8, 8),
                new PhysicalControl(Knob, "Knob", ControlType.Encoder, new Rect(0, 10, 10, 10),
                    InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.Rotate, OutputCapabilities.None),
            ], true),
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
