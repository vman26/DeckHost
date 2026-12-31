using System.Text;
using System.Text.Json;
using DeckHost.App.Sharing;
using DeckHost.App.ViewModels;
using DeckHost.Core.Sharing;
using DeckHost.Device.Hid;

namespace DeckHost.Tests;

/// <summary>USB devices people taught DeckHost: sharing one, reading the list, and recognizing one that is plugged in.</summary>
public sealed class SharedDeviceTests
{
    private const string Maker = "Acme";
    private const string Model = "Foot Pedal FP3";
    private const string SharedId = "acme-foot-pedal-fp3";
    private const string UsbName = "USB Pedal";
    private const int Vendor = 0x16C0;
    private const int Product = 0x05DF;
    private const int VendorPage = 0xFF00;
    private const int ElgatoVendor = 0x0FD9;
    private const byte LeftBit = 0x01;
    private const byte RightBit = 0x02;

    private static HidControl Key(int number, int mask, string? name = null) =>
        new($"key.{number}", name ?? $"Key {number + 1}", HidControlKind.Key, number * 86, 0, 72, 72, new HidInput(HidInputKind.Bit, 1, mask));

    private static HidDeviceDescription Taught(params HidControl[] controls) =>
        new("my-pedal", "My pedal", Vendor, Product, controls.Length > 0 ? controls : [Key(0, LeftBit), Key(1, RightBit)]) { UsagePage = VendorPage, Usage = 1, UsbName = UsbName };

    private static SharedDevice Shared(string model = Model, string? usbName = UsbName) => SharedDevice.From(Taught() with { UsbName = usbName }, Maker, model);

    private static HidDeviceInfo Plugged(string name = UsbName, int vendor = Vendor, int usagePage = VendorPage, string path = "/dev/hidraw0") =>
        new(path, vendor, Product, name, Maker, usagePage, 1, 4);

    private static IReadOnlyList<SharedDevice> ReadList(string devices) =>
        SharedDevice.ReadList(new MemoryStream(Encoding.UTF8.GetBytes($$"""{"version":1,"devices":[{{devices}}]}""")));

    private static string AsJson(SharedDevice device) => JsonSerializer.Serialize(device, HidDeviceDescription.JsonOptions);

    // ---------------------------------------------------------------- the device itself

    [Test]
    public void From_OwnNameOfTheDevice_StaysBehindAndTheIdIsTheMakerAndModel()
    {
        // Act
        var shared = Shared();

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(shared.Id, Is.EqualTo(SharedId));
            Assert.That(AsJson(shared), Does.Not.Contain("My pedal").And.Not.Contain("my-pedal"));
        }
    }

    [Test]
    public void ToDescription_SharedDevice_IsTheTaughtOneUnderItsRealName()
    {
        // Arrange
        var taught = Taught();

        // Act
        var description = SharedDevice.From(taught, Maker, Model).ToDescription();

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That((description.Id, description.Name), Is.EqualTo((SharedId, $"{Maker} {Model}")));
            Assert.That(description.Controls, Is.EqualTo(taught.Controls));
        }
    }

    [Test]
    public void FullName_ModelThatStartsWithTheMaker_SaysItOnce() =>
        Assert.That(Shared("Acme FP3").FullName, Is.EqualTo("Acme FP3"));

    [Test]
    public void ReadList_WhatWasShared_IsReadBack()
    {
        // Act
        var read = ReadList(AsJson(Shared())).Single();

        // Assert
        Assert.That(AsJson(read), Is.EqualTo(AsJson(Shared())));
    }

    [Test]
    [TestCase("\"id\": \"acme-foot-pedal-fp3\"", "\"id\": \"../../profiles\"")]
    [TestCase("\"version\": 1", "\"version\": 2")]
    [TestCase("\"byte\": 1", "\"byte\": -1")]
    [TestCase("\"id\": \"key.1\"", "\"id\": \"key.0\"")]
    [TestCase("\"kind\": \"bit\"", "\"kind\": \"relative\"")]
    [TestCase("\"kind\": \"key\"", "\"kind\": \"lever\"")]
    public void ReadList_OneDamagedDevice_LeavesOnlyThatOut(string right, string wrong)
    {
        // Arrange
        var good = AsJson(Shared("Other"));
        var damaged = AsJson(Shared()).Replace(right, wrong, StringComparison.Ordinal);

        // Act
        var read = ReadList($"{damaged},{good}");

        // Assert
        Assert.That(read.Select(static device => device.Model), Is.EqualTo(new[] { "Other" }));
    }

    [Test]
    public void ReadList_NotAList_SaysSo() =>
        Assert.That(static () => SharedDevice.ReadList(new MemoryStream("<html>"u8.ToArray())), Throws.TypeOf<SharedDeviceException>());

    [Test]
    public void ShareAddress_SmallDevice_HasEverythingInTheAddress()
    {
        // Arrange
        var device = Shared();

        // Act
        var (address, hasCode) = SharedDeviceCatalog.ShareAddress(device, device.ToCode());

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(hasCode, Is.True);
            Assert.That(address, Does.Contain("maker=Acme").And.Contain("model=Foot%20Pedal%20FP3").And.Contain("device=DHD1%3A"));
        }
    }

    // ---------------------------------------------------------------- the page that shares it

    [Test]
    public void CanShare_WithoutAMaker_IsOffAndSaysWhy()
    {
        // Act
        var share = new ShareDeviceViewModel(Taught(), privateText: new PrivateText([])) { Model = Model };

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(share.CanShare, Is.False);
            Assert.That(share.Problem, Does.Contain("maker"));
        }
    }

    [Test]
    public void CanShare_ControlWithTheUsersName_IsOff()
    {
        // Act
        var share = new ShareDeviceViewModel(Taught(Key(0, LeftBit, "Robin's key")), maker: Maker, privateText: new PrivateText(["robin"])) { Model = Model };

        // Assert
        Assert.That(share.CanShare, Is.False);
    }

    [Test]
    public async Task IsThis_DeviceInTheListWithTheSameUsbIds_BecomesAnImprovementOfIt()
    {
        // Arrange
        using var finder = Finder(new FakeUsb(), new FakeStore(), Shared());
        var share = new ShareDeviceViewModel(Taught(), finder, privateText: new PrivateText([])) { Maker = "acme inc", Model = "Pedal" };
        await share.Loading;

        // Act
        share.IsThisCommand.Execute(share.Listed.Single());

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(share.ToShare().Id, Is.EqualTo(SharedId));
            Assert.That(share.HasListedNote, Is.True);
        }
    }

    // ---------------------------------------------------------------- recognizing one

    [Test]
    public async Task LookAsync_SharedDevicePluggedIn_IsFound()
    {
        // Arrange
        using var finder = Finder(new FakeUsb(Plugged()), new FakeStore(), Shared());

        // Act
        await finder.LookAsync();

        // Assert
        Assert.That(finder.Found.Single().Matches.Single().Id, Is.EqualTo(SharedId));
    }

    [Test]
    public async Task LookAsync_DeviceTaughtHereAlready_IsNotOffered()
    {
        // Arrange
        using var finder = Finder(new FakeUsb(Plugged()), new FakeStore(Taught()), Shared());

        // Act
        await finder.LookAsync();

        // Assert
        Assert.That(finder.Found, Is.Empty);
    }

    [Test]
    public async Task LookAsync_OtherInterfaceOfTheDevice_IsNotOffered()
    {
        // Arrange
        const int KeyboardPage = 1;
        using var finder = Finder(new FakeUsb(Plugged(usagePage: KeyboardPage)), new FakeStore(), Shared());

        // Act
        await finder.LookAsync();

        // Assert
        Assert.That(finder.Found, Is.Empty);
    }

    [Test]
    public async Task LookAsync_TwoDevicesWithTheSameUsbIds_HasTheOneWithTheSameNameFirst()
    {
        // Arrange
        using var finder = Finder(new FakeUsb(Plugged("Pad B")), new FakeStore(), Shared("A", "Pad A"), Shared("B", "Pad B"));

        // Act
        await finder.LookAsync();

        // Assert
        Assert.That(finder.Found.Single().Matches.Select(static device => device.Model), Is.EqualTo(new[] { "B", "A" }));
    }

    [Test]
    public async Task LookAsync_OnlyAStreamDeckPluggedIn_DoesntAskForTheList()
    {
        // Arrange
        var asked = 0;
        using var finder = Finder(new FakeUsb(Plugged(vendor: ElgatoVendor)), new FakeStore(), () => asked++);

        // Act
        await finder.LookAsync();

        // Assert
        Assert.That(asked, Is.Zero);
    }

    [Test]
    public async Task LookAsync_TurnedOff_FindsNothing()
    {
        // Arrange
        var asked = 0;
        using var finder = Finder(new FakeUsb(Plugged()), new FakeStore(), () => asked++, new SharedDeviceChoices(false, []), Shared());

        // Act
        await finder.LookAsync();

        // Assert
        Assert.That((finder.Found.Count, asked), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task RefuseAsync_FoundDevice_IsNotOfferedAgain()
    {
        // Arrange
        using var finder = Finder(new FakeUsb(Plugged()), new FakeStore(), Shared());
        await finder.LookAsync();

        // Act
        await finder.RefuseAsync(finder.Found.Single());

        // Assert
        Assert.That(finder.Found, Is.Empty);
    }

    [Test]
    public async Task Start_DevicePluggedInLater_IsFound()
    {
        // Arrange
        var usb = new FakeUsb();
        using var finder = Finder(usb, new FakeStore(), Shared());
        var found = new TaskCompletionSource();
        finder.Changed += found.SetResult;
        finder.Start();

        // Act
        usb.PlugIn(Plugged());

        // Assert
        Assert.That(async () => await found.Task.WaitAsync(TimeSpan.FromSeconds(10)), Throws.Nothing);
    }

    // ---------------------------------------------------------------- checking and saving it

    [Test]
    public async Task Check_EveryKeyPressedAndSaved_SavesItUnderTheSharedId()
    {
        // Arrange
        var usb = new FakeUsb(Plugged());
        var store = new FakeStore();
        using var finder = Finder(usb, store, Shared());
        await finder.LookAsync();
        using var creator = new DeviceCreatorViewModel(store, usb, static action => action(), shared: finder);

        // Act
        creator.Check(finder.Found.Single());
        usb.Send(1, 0, 0, 0);
        usb.Send(1, LeftBit, 0, 0);
        var halfWay = creator.Status;
        usb.Send(1, RightBit, 0, 0);
        var done = creator.Status;
        creator.SaveCommand.Execute(null);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(halfWay, Does.Contain("(1 of 2 so far)"));
            Assert.That(done, Does.Contain("Everything works"));
            Assert.That(store.Descriptions.Single().DeviceId, Is.EqualTo("hid." + SharedId));
        }
    }

    [Test]
    public async Task Save_SharedDeviceThatIsTakenOver_IsNoLongerOffered()
    {
        // Arrange
        var usb = new FakeUsb(Plugged());
        var store = new FakeStore();
        using var finder = Finder(usb, store, Shared());
        await finder.LookAsync();
        using var creator = new DeviceCreatorViewModel(store, usb, static action => action(), shared: finder);
        creator.Check(finder.Found.Single());

        // Act
        creator.SaveCommand.Execute(null);
        await finder.LookAsync();

        // Assert
        Assert.That(finder.Found, Is.Empty);
    }

    [Test]
    public async Task FindSharedAsync_PickedDeviceIsShared_IsOfferedInTheCreator()
    {
        // Arrange
        var usb = new FakeUsb(Plugged());
        using var finder = Finder(usb, new FakeStore(), Shared());
        using var creator = new DeviceCreatorViewModel(new FakeStore(), usb, static action => action(), shared: finder);
        creator.SelectedHardware = creator.Hardware.Single();

        // Act
        await creator.FindSharedAsync();

        // Assert
        Assert.That(creator.SharedMatches.Select(static device => device.Id), Is.EqualTo(new[] { SharedId }));
    }

    [Test]
    public void Save_NewDeviceWithTheNameOfAnother_KeepsBoth()
    {
        // Arrange
        var usb = new FakeUsb(Plugged());
        var store = new FakeStore(Taught() with { ProductId = Product + 1 });
        using var creator = new DeviceCreatorViewModel(store, usb, static action => action());
        creator.SelectedHardware = creator.Hardware.Single();
        creator.TakeOverCommand.Execute(Shared());
        creator.NewCommand.Execute(null);
        creator.Name = "My pedal";
        creator.AddKeyCommand.Execute(null);
        usb.Send(1, LeftBit, 0, 0);

        // Act
        creator.SaveCommand.Execute(null);

        // Assert
        Assert.That(store.Descriptions.Select(static device => device.Id), Is.EquivalentTo(new[] { "my-pedal", "my-pedal-2" }));
    }

    // ---------------------------------------------------------------- fakes

    private static SharedDeviceFinder Finder(FakeUsb usb, FakeStore store, params SharedDevice[] list) => Finder(usb, store, null, null, list);

    private static SharedDeviceFinder Finder(FakeUsb usb, FakeStore store, Action? asked, SharedDeviceChoices? choices = null, params SharedDevice[] list)
    {
        choices ??= new SharedDeviceChoices(true, []);
        return new SharedDeviceFinder(usb, store, _ =>
        {
            asked?.Invoke();
            return Task.FromResult<IReadOnlyList<SharedDevice>>(list);
        }, () => choices, changed => choices = changed);
    }

    private sealed class FakeStore(params HidDeviceDescription[] saved) : IHidDescriptionStore
    {
        private readonly List<HidDeviceDescription> _saved = [.. saved];

        public IReadOnlyList<HidDeviceDescription> Descriptions => [.. _saved];

        public void Save(HidDeviceDescription description)
        {
            Delete(description.Id);
            _saved.Add(description);
        }

        public void Delete(string id) => _saved.RemoveAll(device => device.Id == id);
    }

    private sealed class FakeUsb(params HidDeviceInfo[] plugged) : IHidDeviceSource
    {
        private IReadOnlyList<HidDeviceInfo> _plugged = plugged;
        private Action<byte[]>? _report;

        public event EventHandler? Changed;

        public IReadOnlyList<HidDeviceInfo> List() => _plugged;

        public IDisposable Listen(string path, Action<byte[]> report, Action<string> failed)
        {
            _report = report;
            return new MemoryStream();
        }

        public void Send(params byte[] report) => _report!(report);

        public void PlugIn(HidDeviceInfo hardware)
        {
            _plugged = [.. _plugged, hardware];
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
