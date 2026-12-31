using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.Sharing;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Core.Sharing;
using DeckHost.Device.Hid;

namespace DeckHost.UiTests;

/// <summary>The pages for USB devices other people taught DeckHost: Recognized on the Devices page, and sharing one.</summary>
public sealed class SharedDevicePageTests
{
    private const string Maker = "Acme";
    private const string Model = "Foot Pedal FP3";
    private const int Vendor = 0x16C0;
    private const int Product = 0x05DF;

    private static readonly HidDeviceDescription Taught = new("my-pedal", "My pedal", Vendor, Product,
        [new HidControl("key.0", "Key 1", HidControlKind.Key, 0, 0, 72, 72, new HidInput(HidInputKind.Bit, 1, 1))]);

    [AvaloniaTest]
    public async Task Share_OnClick_OpensTheFormWithTheDevice()
    {
        // Arrange
        Uri? opened = null;
        var share = new ShareDeviceViewModel(Taught, privateText: new PrivateText([])) { Maker = Maker, Model = Model };
        var view = new ShareDeviceView
        {
            DataContext = share,
            OpenAddress = address =>
            {
                opened = address;
                return Task.FromResult(true);
            },
        };
        var window = Show(view);

        // Act
        view.GetVisualDescendants().OfType<Button>().Single(static button => button.Name == "ShareButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(opened?.Query, Does.Contain("template=share-device.yml").And.Contain("device=DHD1"));
            Assert.That(share.HasResult, Is.True);
        }

        window.Close();
        await Task.CompletedTask;
    }

    [AvaloniaTest]
    public async Task Recognized_SharedDevicePluggedIn_IsOfferedOnTheDevicesPageAndInTheHeader()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        using var finder = new SharedDeviceFinder(new OneDevice(), new NothingSaved(),
            static _ => Task.FromResult<IReadOnlyList<SharedDevice>>([SharedDevice.From(Taught, Maker, Model)]), static () => new SharedDeviceChoices(true, []), static _ => { });
        editor.Main.SharedDevices = finder;
        using var page = new DeviceManagerViewModel(editor.Host, shared: finder);
        var view = new DeviceManagerView { DataContext = page };
        var window = Show(view);

        // Act
        await finder.LookAsync();
        Dispatcher.UIThread.RunJobs();

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(view.GetVisualDescendants().OfType<TextBlock>().Select(static text => text.Text), Does.Contain($"{Maker} {Model}"));
            Assert.That(editor.Main.HasDiscoveredDevices, Is.True);
        }

        window.Close();
    }

    private static Window Show(Control view)
    {
        var window = new Window { Content = view, Width = 900, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private sealed class NothingSaved : IHidDescriptionStore
    {
        public IReadOnlyList<HidDeviceDescription> Descriptions => [];

        public void Save(HidDeviceDescription description)
        {
        }

        public void Delete(string id)
        {
        }
    }

    private sealed class OneDevice : IHidDeviceSource
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public IReadOnlyList<HidDeviceInfo> List() => [new("/dev/hidraw0", Vendor, Product, "USB Pedal", Maker, null, null, 4)];

        public IDisposable Listen(string path, Action<byte[]> report, Action<string> failed) => new MemoryStream();
    }
}
