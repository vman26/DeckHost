using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.UiTests;

/// <summary>The Settings page: its list, its search, and device settings that apply by themselves.</summary>
public sealed class SettingsPageTests
{
    private const string DeviceId = "test.device";
    private const string DeviceName = "Test deck";
    private const string DeviceWords = "Vibration";
    private const string Brightness = "brightness";

    private static SettingsPage Device(string id = DeviceId, string name = DeviceName) =>
        new(SettingsPage.Device(id), name, "Devices", static () => new TextBlock(), static () => DeviceWords);

    private static (AppSettingsView View, Window Window) Open(params SettingsPage[] devices)
    {
        var view = new AppSettingsView(devices, []) { DataContext = new AppSettingsViewModel() };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        return (view, window);
    }

    private static void Search(AppSettingsView view, string words)
    {
        view.FindControl<TextBox>("SearchBox")!.Text = words;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void ShownPages_WithoutASearch_AreTheDevicesAndEverySection()
    {
        // Act
        var (view, window) = Open(Device());

        // Assert
        Assert.That(view.ShownPages.Select(static page => page.Key), Is.EqualTo(new[]
        {
            SettingsPage.Device(DeviceId), SettingsPage.Look, SettingsPage.Start, SettingsPage.Sleep, SettingsPage.Sound,
            SettingsPage.Api, SettingsPage.Editing, SettingsPage.Developer, SettingsPage.Help,
        }));
        Assert.That(view.CurrentKey, Is.EqualTo(SettingsPage.Device(DeviceId)));
        window.Close();
    }

    [TestCase("theme", SettingsPage.Look)]
    [TestCase("tray", SettingsPage.Start)]
    [TestCase("debug panel", SettingsPage.Developer)]
    [TestCase("vibration", "device:" + DeviceId)]
    [AvaloniaTest]
    public void Search_AWordOfASetting_ShowsThePageWithIt(string words, string expected)
    {
        // Arrange
        var (view, window) = Open(Device());
        view.Show(SettingsPage.Editing);

        // Act
        Search(view, words);

        // Assert
        Assert.That(view.CurrentKey, Is.EqualTo(expected));
        window.Close();
    }

    [AvaloniaTest]
    public void Search_NothingFits_SaysSoAndKeepsThePage()
    {
        // Arrange
        var (view, window) = Open(Device());
        view.Show(SettingsPage.Editing);

        // Act
        Search(view, "xyzzy");

        // Assert
        Assert.That((view.ShownPages.Count, view.CurrentKey, view.FindControl<TextBlock>("NothingFound")!.IsVisible), Is.EqualTo((0, SettingsPage.Editing, true)));
        window.Close();
    }

    [AvaloniaTest]
    public void ReplaceDevices_TheShownDeviceIsGone_ShowsTheNextOne()
    {
        // Arrange
        const string other = "test.other";
        var (view, window) = Open(Device(), Device(other, "Other deck"));

        // Act
        view.ReplaceDevices([Device(other, "Other deck")]);

        // Assert
        Assert.That(view.CurrentKey, Is.EqualTo(SettingsPage.Device(other)));
        window.Close();
    }

    [AvaloniaTest]
    public void OpenAppSettings_ASection_ShowsItAndTheNextTimeAgain()
    {
        // Arrange
        var window = new MainWindow { Width = 1200, Height = 800 };
        window.Show();

        // Act
        window.OpenAppSettings(SettingsPage.Editing);
        window.GoHome();
        window.OpenAppSettings();

        // Assert
        Assert.That((window.FindControl<ContentControl>("PageContent")!.Content as AppSettingsView)?.CurrentKey, Is.EqualTo(SettingsPage.Editing));
        window.Close();
    }

    // ---------------------------------------------------------------- a device's settings

    [AvaloniaTest]
    public async Task DeviceSettings_ALeftPageWithAChange_AppliesItWithoutASaveButton()
    {
        // Arrange
        var plugin = new SettingsPlugin();
        var settings = new DeviceSettingsViewModel(plugin, new DeviceDefinition(DeviceId, DeviceName, [], true));
        var window = new Window { Content = new DeviceSettingsView { DataContext = settings } };
        window.Show();

        // Act
        settings.Editor.Fields[0].Value = "40";
        var before = plugin.Applied;
        window.Content = null;
        var applied = await plugin.WhenApplied.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.That((before, applied), Is.EqualTo(((string?)null, "40")));
        window.Close();
    }

    private sealed class SettingsPlugin : IConfigurableDevicePlugin
    {
        private readonly TaskCompletionSource<string> _applied = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Applied { get; private set; }

        public Task<string> WhenApplied => _applied.Task;

        public string Id => "test.settings";

        public string Name => "Settings";

        public IReadOnlyCollection<DeviceDefinition> Devices => [];

        public IDeviceOutput Output => throw new NotSupportedException();

        public event EventHandler? DevicesChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync(IDevicePluginContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        public IReadOnlyList<ActionSettingDefinition> GetDeviceSettingDefinitions(string deviceId) => [new(Brightness, "Brightness", ActionSettingKind.Text)];

        public ActionSettings GetDeviceSettings(string deviceId) => ActionSettings.Empty;

        public string? ApplyDeviceSettings(string deviceId, ActionSettings settings)
        {
            Applied = settings.Get(Brightness);
            _applied.TrySetResult(Applied);
            return null;
        }

        public void Dispose()
        {
        }
    }
}
