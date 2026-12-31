using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DeckHost.App.Platform;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Device.Ajazz;
using SkiaSharp;

namespace DeckHost.Tests;

/// <summary>The models, packets and reports of the Ajazz decks and their rebrands (no hardware).</summary>
public sealed partial class AjazzModelTests
{
    private const int Akp153Keys = 15;
    private const int Akp05Keys = 10;
    private const int Akp03Keys = 6;
    private const int KeySize = 85;
    private const int BrightnessPercent = 40;

    private static readonly AjazzModel Akp153V1 = AjazzModel.Find(0x5548, 0x6674)!;
    private static readonly AjazzModel Akp153V3 = AjazzModel.Find(0x0300, 0x3010)!;
    private static readonly AjazzModel Akp05 = AjazzModel.Find(0x0300, 0x3006)!;
    private static readonly AjazzModel Akp05Pro = AjazzModel.Find(0x0300, 0x3013)!;
    private static readonly AjazzModel Akp03V2 = AjazzModel.Find(0x0300, 0x1001)!;
    private static readonly AjazzModel Akp03V3 = AjazzModel.Find(0x0300, 0x3002)!;

    [GeneratedRegex("SUBSYSTEM==\"hidraw\", ATTRS\\{idVendor\\}==\"(\\w{4})\", ATTRS\\{idProduct\\}==\"(\\w{4})\"")]
    private static partial Regex RuleLine();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DeckHost.slnx")))
        {
            directory = directory.Parent;
        }

        return directory!.FullName;
    }

    private static string[] IdsInTheLinuxRule() =>
        [.. RuleLine().Matches(File.ReadAllText(Path.Combine(RepositoryRoot(), "packaging", "linux", DeviceSetupHelp.RuleFileName)))
            .Select(static match => $"{match.Groups[1].Value}:{match.Groups[2].Value}")];

    private static string UsbId(AjazzModel model) => string.Create(CultureInfo.InvariantCulture, $"{model.VendorId:x4}:{model.ProductId:x4}");

    private static int?[] PictureNumbers(AjazzModel model, string prefix, int count) =>
        [.. Enumerable.Range(0, count).Select(index => model.PictureNumber($"{prefix}.{index}"))];

    /// <summary>A report as HidSharp reads it: the report id 0, "ACK", "OK", then code and state.</summary>
    private static byte[] Report(byte code, byte state, params byte[] more)
    {
        var report = new byte[513];
        "ACK\0\0OK\0\0"u8.CopyTo(report.AsSpan(1));
        report[10] = code;
        report[11] = state;
        more.CopyTo(report, 12);
        return report;
    }

    private static string[] Read(AjazzInputReader reader, params byte[][] reports) =>
        [.. reports.SelectMany(report => reader.Read(report)).Select(static input => $"{input.ControlId} {input.Event} {input.Value}")];

    private static string CommandIn(byte[] packet) => Encoding.ASCII.GetString(packet, 1, 8);

    // ---------------------------------------------------------------- models

    [Test]
    public void All_EveryModel_HasItsOwnUsbId()
    {
        // Act
        var ids = AjazzModel.All.Select(UsbId);

        // Assert
        Assert.That(ids, Is.Unique);
    }

    [Test]
    public void LinuxRule_EveryModel_IsListed()
    {
        // Act
        var listed = IdsInTheLinuxRule();

        // Assert
        Assert.That(AjazzModel.All.Select(UsbId), Is.SubsetOf(listed));
    }

    /// <summary>The rule also has every model of MiraBox's SDK, so an id in it twice would be driven by two plugins.</summary>
    [Test]
    public void LinuxRule_MiraBoxAndAjazzModels_ShareNoUsbId()
    {
        // Act
        var listed = IdsInTheLinuxRule();

        // Assert
        Assert.That(listed, Is.Unique);
    }

    [Test]
    public void IsSupportedVendor_EveryModel_IsKnownToTheSetupHelp()
    {
        // Act
        var unknown = AjazzModel.All.Where(static model => !DeviceSetupHelp.IsSupportedVendor(model.VendorId.ToString("x4", CultureInfo.InvariantCulture)));

        // Assert
        Assert.That(unknown, Is.Empty);
    }

    [Test]
    public void Describe_EveryModel_SaysItIsAPreview()
    {
        // Act
        var silent = AjazzModel.All.Where(static model => !model.Describe(model.BaseDeviceId, false, null, null, null).Limits!.Notes.Any(static note => note.StartsWith("Preview", StringComparison.Ordinal)));

        // Assert
        Assert.That(silent, Is.Empty);
    }

    [Test]
    public void PictureNumber_Akp153_CountsDownTheColumnsFromTheTopRight()
    {
        // Arrange
        int?[] expected = [13, 10, 7, 4, 1, 14, 11, 8, 5, 2, 15, 12, 9, 6, 3];

        // Act
        var numbers = PictureNumbers(Akp153V1, "key", Akp153Keys);

        // Assert
        Assert.That(numbers, Is.EqualTo(expected));
    }

    [Test]
    public void PictureNumber_Akp05_HasTheTopRowAfterTheBottomRow()
    {
        // Arrange
        int?[] expected = [11, 12, 13, 14, 15, 6, 7, 8, 9, 10];

        // Act
        var numbers = PictureNumbers(Akp05, "key", Akp05Keys);

        // Assert
        Assert.That(numbers, Is.EqualTo(expected));
    }

    [Test]
    public void PictureNumber_Akp03_IsInReadingOrder()
    {
        // Act
        var numbers = PictureNumbers(Akp03V3, "key", Akp03Keys);

        // Assert
        Assert.That(numbers, Is.EqualTo(new int?[] { 1, 2, 3, 4, 5, 6 }));
    }

    [TestCase("encoder.0")]
    [TestCase("touch.swipe")]
    [TestCase("key.10")]
    public void PictureNumber_ControlWithoutAPicture_IsNull(string controlId)
    {
        // Act
        var number = Akp05.PictureNumber(controlId);

        // Assert
        Assert.That(number, Is.Null);
    }

    [Test]
    public void Describe_DeckThatReportsNoRelease_OffersNoLongPress()
    {
        // Act
        var device = Akp153V1.Describe(Akp153V1.BaseDeviceId, true, null, null, null);

        // Assert
        Assert.That(device.Controls.Where(static control => control.Inputs.HasFlag(InputCapabilities.LongPress)), Is.Empty);
    }

    // ---------------------------------------------------------------- packets

    [Test]
    public void Brightness_NewDeck_IsACommandOf1024Bytes()
    {
        // Act
        var packet = AjazzProtocol.Brightness(Akp05, BrightnessPercent);

        // Assert
        Assert.That(packet, Has.Length.EqualTo(1 + 1024));
        Assert.That(packet[..13], Is.EqualTo("\0CRT\0\0LIG\0\0"u8.ToArray().Append((byte)BrightnessPercent).Append((byte)0)));
    }

    [Test]
    public void Picture_OldDeck_SaysLengthAndKeyAndThenSendsThePictureIn512ByteParts()
    {
        // Arrange
        const int number = 13;
        var jpeg = Enumerable.Range(0, 600).Select(static index => (byte)(index % 251 + 1)).ToArray();

        // Act
        var packets = AjazzProtocol.Picture(Akp153V1, number, jpeg).ToArray();

        // Assert
        Assert.That(packets.Select(static packet => packet.Length), Is.All.EqualTo(1 + 512));
        Assert.That(packets[0][..14], Is.EqualTo((byte[])[.. "\0CRT\0\0BAT\0\0"u8, 600 >> 8, 600 & 0xFF, number]));
        Assert.That(packets.Skip(1).SelectMany(static packet => packet.Skip(1)).Take(jpeg.Length), Is.EqualTo(jpeg));
        Assert.That(packets, Has.Length.EqualTo(3));
    }

    /// <summary>Left half red, right half blue: which side is where after turning says which way it was turned.</summary>
    [TestCase(0, "left")]
    [TestCase(90, "top")]
    [TestCase(180, "right")]
    [TestCase(270, "bottom")]
    public void EncodeJpeg_Rotation_TurnsThePictureClockwise(int rotation, string redSide)
    {
        // Arrange
        var rgba = new byte[KeySize * KeySize * 4];
        for (var pixel = 0; pixel < KeySize * KeySize; pixel++)
        {
            rgba[(pixel * 4) + (pixel % KeySize < KeySize / 2 ? 0 : 2)] = 255;
            rgba[(pixel * 4) + 3] = 255;
        }

        // Act
        using var turned = SKBitmap.Decode(AjazzProtocol.EncodeJpeg(rgba, KeySize, KeySize, rotation));

        // Assert
        const int near = 10;
        const int middle = KeySize / 2;
        const int far = KeySize - near;
        var color = redSide switch
        {
            "left" => turned.GetPixel(near, middle),
            "top" => turned.GetPixel(middle, near),
            "right" => turned.GetPixel(far, middle),
            _ => turned.GetPixel(middle, far),
        };
        Assert.That(color.Red, Is.GreaterThan(200));
        Assert.That(color.Blue, Is.LessThan(50));
    }

    [Test]
    public void FirmwareVersion_AnswerWithNumbersInFront_IsTheText()
    {
        // Act
        var version = AjazzProtocol.FirmwareVersion("\u0001\0V3.AKP05.01.002\0\0"u8);

        // Assert
        Assert.That(version, Is.EqualTo("V3.AKP05.01.002"));
    }

    [Test]
    public void FirmwareVersion_EmptyAnswer_IsUnknown()
    {
        // Act
        var version = AjazzProtocol.FirmwareVersion(AjazzProtocol.FirmwareRequest());

        // Assert
        Assert.That(version, Is.Null);
    }

    [Test]
    public void Stop_AnyDeck_StartsWithACommand()
    {
        // Act
        var packets = AjazzProtocol.Stop(Akp05).ToArray();

        // Assert
        Assert.That(packets.Select(CommandIn), Is.All.StartsWith("CRT"));
    }

    // ---------------------------------------------------------------- reports

    [Test]
    public void Read_KeyOfADeckWithReleases_IsPressThenRelease()
    {
        // Arrange (code 13 is the top left key)
        var reader = new AjazzInputReader(Akp153V3);

        // Act
        var inputs = Read(reader, Report(13, 1), Report(13, 0));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { "key.0 Press 1", "key.0 Release 0" }));
    }

    [Test]
    public void Read_KeyOfADeckWithoutReleases_IsATapAtOnce()
    {
        // Arrange
        var reader = new AjazzInputReader(Akp153V1);

        // Act
        var inputs = Read(reader, Report(13, 0));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { "key.0 Press 1", "key.0 Release 0" }));
    }

    [Test]
    public void Read_ReleaseOfAKeyThatWasNotPressed_IsNothing()
    {
        // Arrange (the key was held while DeckHost started)
        var reader = new AjazzInputReader(Akp153V3);

        // Act
        var inputs = Read(reader, Report(13, 0));

        // Assert
        Assert.That(inputs, Is.Empty);
    }

    [TestCase((byte)0xA0, "encoder.0 Rotate -1")]
    [TestCase((byte)0x51, "encoder.1 Rotate 1")]
    [TestCase((byte)0x90, "encoder.2 Rotate -1")]
    [TestCase((byte)0x71, "encoder.3 Rotate 1")]
    [TestCase((byte)0x38, "touch.swipe Swipe -1")]
    [TestCase((byte)0x39, "touch.swipe Swipe 1")]
    public void Read_Akp05TurnOrSwipe_IsOneInput(byte code, string expected)
    {
        // Arrange
        var reader = new AjazzInputReader(Akp05);

        // Act
        var inputs = Read(reader, Report(code, 0));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { expected }));
    }

    [Test]
    public void Read_Akp05KnobPress_IsATapSinceItReportsNoRelease()
    {
        // Arrange
        var reader = new AjazzInputReader(Akp05);

        // Act
        var inputs = Read(reader, Report(0x37, 1));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { "encoder.0 Press 1", "encoder.0 Release 0" }));
    }

    [Test]
    public void Read_Akp05TapThatEndsWithoutACode_IsReleasedAnyway()
    {
        // Arrange
        var reader = new AjazzInputReader(Akp05);

        // Act
        var inputs = Read(reader, Report(0x41, 1), Report(0, 0));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { "touch.1 Press 1", "touch.1 Release 0" }));
    }

    [Test]
    public void Read_Akp05TapGivenAsAPosition_IsATapOnThatZone()
    {
        // Arrange
        const int insideTheThirdZone = 450;
        var reader = new AjazzInputReader(Akp05);

        // Act
        var inputs = Read(reader, Report(0, 0, insideTheThirdZone >> 8, insideTheThirdZone & 0xFF));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { "touch.2 Press 1", "touch.2 Release 0" }));
    }

    [Test]
    public void Read_EmptyAnswerOfADeck_IsNothing()
    {
        // Arrange
        var reader = new AjazzInputReader(Akp05);

        // Act
        var inputs = Read(reader, Report(0, 0), new byte[513], []);

        // Assert
        Assert.That(inputs, Is.Empty);
    }

    [TestCase((byte)0x25, "button.0")]
    [TestCase((byte)0x30, "button.1")]
    [TestCase((byte)0x31, "button.2")]
    [TestCase((byte)0x34, "encoder.2")]
    [TestCase((byte)6, "key.5")]
    public void Read_Akp03Control_IsPressThenRelease(byte code, string controlId)
    {
        // Arrange
        var reader = new AjazzInputReader(Akp03V3);

        // Act
        var inputs = Read(reader, Report(code, 1), Report(code, 0));

        // Assert
        Assert.That(inputs, Is.EqualTo(new[] { $"{controlId} Press 1", $"{controlId} Release 0" }));
    }

    [Test]
    public void Read_CodeTheModelDoesNotHave_IsNotedForTheLog()
    {
        // Arrange
        const byte unknown = 0xEE;
        var reader = new AjazzInputReader(Akp03V2);

        // Act
        var inputs = Read(reader, Report(unknown, 1));

        // Assert
        Assert.That(inputs, Is.Empty);
        Assert.That(reader.UnknownCode, Is.EqualTo(unknown));
    }

    [Test]
    public void LedColors_ProModel_ListsTheColorsAfterTheCommand()
    {
        // Arrange
        byte[] colors = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

        // Act
        var packet = AjazzProtocol.LedColors(Akp05Pro, colors);

        // Assert
        Assert.That(packet[..23], Is.EqualTo((byte[])[.. "\0CRT\0\0SETLB"u8, .. colors]));
    }
}

/// <summary>The plugin with decks that are plugged in and out in memory.</summary>
public sealed class AjazzDevicePluginTests : IDisposable
{
    private const string Akp153Id = "ajazz.55486674";
    private const string SharedSerial = "355499441494";
    private const string Akp05Serial = "AB-12";
    private const string Akp05Id = "ajazz.03003006.ab12";
    private const string ProId = "ajazz.03003013.ab12";
    private const string FirstPort = "usb-1";
    private const string SecondPort = "usb-2";
    private const string Firmware = "V3.AKP05.01.002";

    private static readonly AjazzModel Akp153 = AjazzModel.Find(0x5548, 0x6674)!;
    private static readonly AjazzModel Akp05 = AjazzModel.Find(0x0300, 0x3006)!;
    private static readonly AjazzModel Akp05Pro = AjazzModel.Find(0x0300, 0x3013)!;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("deckhost-ajazz").FullName;
    private readonly FakeSource _source = new();
    private readonly FakeContext _context = new();
    private readonly AjazzDevicePlugin _plugin;

    public AjazzDevicePluginTests() => _plugin = new AjazzDevicePlugin(_directory, _source);

    public void Dispose()
    {
        _plugin.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private Task StartAsync() => _plugin.InitializeAsync(_context, CancellationToken.None);

    /// <summary>Changes what is plugged in and waits until the plugin has seen it.</summary>
    private async Task ReplugAsync(Action change)
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, EventArgs e) => seen.TrySetResult();
        _plugin.DevicesChanged += OnChanged;
        change();
        _source.RaiseChanged();
        await seen.Task.WaitAsync(Patience);
        _plugin.DevicesChanged -= OnChanged;
    }

    private string[] ConnectedIds() => [.. _plugin.Devices.Where(static device => device.IsConnected).Select(static device => device.Id)];

    [Test]
    public async Task InitializeAsync_DeckPluggedIn_ListsItConnectedWithItsFirmware()
    {
        // Arrange
        _source.PlugIn(Akp05, Akp05Serial, FirstPort);

        // Act
        await StartAsync();

        // Assert
        var device = Expect.Single(_plugin.Devices);
        Assert.That((device.Id, device.IsConnected, device.Identity!.FirmwareVersion), Is.EqualTo((Akp05Id, true, Firmware)));
    }

    [Test]
    public async Task InitializeAsync_DeckPluggedIn_WakesItAndSetsTheBrightness()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);

        // Act
        await StartAsync();

        // Assert
        Assert.That(deck.Commands.Take(2), Is.EqualTo(new[] { "DIS", "LIG" }));
        Assert.That(deck.Sent("LIG").Last()[11], Is.EqualTo(70));
    }

    [Test]
    public async Task Devices_TwoDecksWithTheSameSerial_HaveTheirOwnIds()
    {
        // Arrange
        _source.PlugIn(Akp153, SharedSerial, FirstPort);
        _source.PlugIn(Akp153, SharedSerial, SecondPort);

        // Act
        await StartAsync();

        // Assert
        Assert.That(ConnectedIds(), Is.EqualTo(new[] { Akp153Id, Akp153Id + "-2" }));
    }

    [Test]
    public async Task Devices_FirstOfTwoIdenticalDecksUnplugged_LeavesTheOtherItsId()
    {
        // Arrange
        _source.PlugIn(Akp153, SharedSerial, FirstPort);
        _source.PlugIn(Akp153, SharedSerial, SecondPort);
        await StartAsync();

        // Act
        await ReplugAsync(() => _source.Unplug(FirstPort));

        // Assert
        Assert.That(ConnectedIds(), Is.EqualTo(new[] { Akp153Id + "-2" }));
    }

    [Test]
    public async Task Devices_DeckPluggedIntoAnotherPort_IsTheSameDevice()
    {
        // Arrange
        _source.PlugIn(Akp153, SharedSerial, FirstPort);
        await StartAsync();
        await ReplugAsync(() => _source.Unplug(FirstPort));

        // Act
        await ReplugAsync(() => _source.PlugIn(Akp153, SharedSerial, SecondPort));

        // Assert
        Assert.That(_plugin.Devices, Has.Count.EqualTo(1));
        Assert.That(ConnectedIds(), Is.EqualTo(new[] { Akp153Id }));
    }

    [Test]
    public async Task Devices_AfterARestart_ListsADeckSeenBeforeAsUnplugged()
    {
        // Arrange
        _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();

        // Act
        using var restarted = new AjazzDevicePlugin(_directory, new FakeSource());

        // Assert
        var device = Expect.Single(restarted.Devices);
        Assert.That((device.Id, device.IsConnected), Is.EqualTo((Akp05Id, false)));
    }

    [Test]
    public async Task RunSettingAction_ForgetAnUnpluggedDeck_RemovesIt()
    {
        // Arrange
        _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();
        await ReplugAsync(() => _source.Unplug(FirstPort));

        // Act
        _plugin.RunSettingAction(Akp05Id, AjazzDevicePlugin.ForgetActionId);

        // Assert
        Assert.That(_plugin.Devices, Is.Empty);
    }

    [Test]
    public async Task ReadLoop_KeyPressed_ReportsItToTheHost()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();

        // Act
        deck.Report(code: 1, state: 1);
        var press = await _context.NextInputAsync();
        deck.Report(code: 1, state: 0);
        var release = await _context.NextInputAsync();

        // Assert
        Assert.That(press, Is.EqualTo((Akp05Id, "key.0", InputCapabilities.Press)));
        Assert.That(release, Is.EqualTo((Akp05Id, "key.0", InputCapabilities.Release)));
    }

    [Test]
    public async Task ReadLoop_KeyHeld_ReportsALongPress()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();

        // Act
        deck.Report(code: 1, state: 1);
        await _context.NextInputAsync();
        var held = await _context.NextInputAsync();

        // Assert
        Assert.That(held, Is.EqualTo((Akp05Id, "key.0", InputCapabilities.LongPress)));
    }

    [Test]
    public async Task ReadLoop_DeckLostAndStillListed_IsOpenedAgain()
    {
        // Arrange (as after sleep: reading fails, but the system lists it all the while)
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();

        // Act
        await ReplugAsync(deck.LoseConnection);

        // Assert
        Assert.That(ConnectedIds(), Is.EqualTo(new[] { Akp05Id }));
        Assert.That(deck.TimesOpened, Is.EqualTo(2));
    }

    [Test]
    public async Task TryPushImage_SeveralKeys_ShowsThemWithOneCommandAfterTheLast()
    {
        // Arrange
        const int size = 112;
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();
        deck.Forget();

        // Act
        var first = _plugin.TryPushImage(Akp05Id, "key.0", new byte[size * size * 4], size, size, out _);
        var second = _plugin.TryPushImage(Akp05Id, "key.1", new byte[size * size * 4], size, size, out _);
        await deck.WaitForAsync("STP", Patience);

        // Assert
        Assert.That((first, second), Is.EqualTo((true, true)));
        Assert.That(deck.Sent("BAT").Select(static packet => packet[13]), Is.EqualTo(new byte[] { 11, 12 }));
        Assert.That(deck.Commands.Last(), Is.EqualTo("STP"));
    }

    [Test]
    public async Task TrySetLights_AllDark_TurnsTheBrightnessOffInstead()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05Pro, Akp05Serial, FirstPort);
        await StartAsync();
        deck.Forget();

        // Act
        _plugin.TrySetLight(ProId, "encoder.0", 0, 0, 0, out _);

        // Assert
        Assert.That(deck.Commands, Is.EqualTo(new[] { "LBLIG" }));
        Assert.That(deck.Sent("LBLIG").Single()[11], Is.Zero);
    }

    [Test]
    public async Task TrySetLights_ColorAfterDark_TurnsTheBrightnessUpFirst()
    {
        // Arrange
        const byte red = 200;
        var deck = _source.PlugIn(Akp05Pro, Akp05Serial, FirstPort);
        await StartAsync();
        _plugin.TrySetLight(ProId, "encoder.1", 0, 0, 0, out _);
        deck.Forget();

        // Act
        _plugin.TrySetLight(ProId, "encoder.1", red, 0, 0, out _);

        // Assert
        Assert.That(deck.Commands, Is.EqualTo(new[] { "LBLIG", "SETLB" }));
        Assert.That(deck.Sent("SETLB").Single()[14], Is.EqualTo(red));
    }

    [Test]
    public async Task TrySetBacklight_HalfOfABrightnessOf80_Sends40()
    {
        // Arrange
        const int half = 50;
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();
        _plugin.ApplyDeviceSettings(Akp05Id, new ActionSettings(new Dictionary<string, string> { [AjazzDevicePlugin.Brightness] = "80" }));

        // Act
        _plugin.TrySetBacklight(Akp05Id, half, out _);

        // Assert
        Assert.That(deck.Sent("LIG").Last()[11], Is.EqualTo(40));
    }

    [Test]
    public async Task SetDeviceReleased_ConnectedDeck_ClosesItAndStaysListedAsPluggedIn()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();

        // Act
        _plugin.SetDeviceReleased(Akp05Id, released: true);

        // Assert
        Assert.That(deck.IsOpen, Is.False);
        Assert.That(ConnectedIds(), Is.EqualTo(new[] { Akp05Id }));
    }

    [Test]
    public async Task SetDeviceReleased_TakenBack_OpensItAgain()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();
        _plugin.SetDeviceReleased(Akp05Id, released: true);

        // Act
        await ReplugAsync(() => _plugin.SetDeviceReleased(Akp05Id, released: false));

        // Assert
        Assert.That(deck.IsOpen, Is.True);
    }

    [Test]
    public async Task InitializeAsync_DeckThatCannotBeOpened_SaysWhyInTheLog()
    {
        // Arrange
        _source.PlugIn(Akp05, Akp05Serial, FirstPort).IsHeldByAnotherProgram = true;

        // Act
        await StartAsync();

        // Assert
        Assert.That(ConnectedIds(), Is.Empty);
        Assert.That(_context.Logged, Has.Some.Contains("Could not open Ajazz AKP05"));
    }

    [Test]
    public async Task Dispose_ConnectedDeck_LetsItGo()
    {
        // Arrange
        var deck = _source.PlugIn(Akp05, Akp05Serial, FirstPort);
        await StartAsync();

        // Act
        _plugin.Dispose();

        // Assert
        Assert.That(deck.IsOpen, Is.False);
    }

    private sealed class FakeSource : IDeckSource
    {
        private readonly Dictionary<string, FoundDeck> _decks = [];

        public event EventHandler? Changed;

        public FakeDeck PlugIn(AjazzModel model, string? serial, string path)
        {
            var deck = new FakeDeck(model);
            lock (_decks)
            {
                _decks[path] = new FoundDeck(model, serial, path, deck.Open);
            }

            return deck;
        }

        public void Unplug(string path)
        {
            lock (_decks)
            {
                _decks.Remove(path);
            }
        }

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public IReadOnlyList<FoundDeck> List()
        {
            lock (_decks)
            {
                return [.. _decks.Values];
            }
        }
    }

    /// <summary>A deck that keeps the commands it gets.</summary>
    private sealed class FakeDeck(AjazzModel model)
    {
        private readonly Lock _sync = new();
        private readonly List<byte[]> _packets = [];
        private Connection? _open;

        public bool IsHeldByAnotherProgram { get; set; }

        public int TimesOpened { get; private set; }

        public bool IsOpen => _open is { IsClosed: false };

        /// <summary>The commands in order, without the pictures' own packets.</summary>
        public string[] Commands
        {
            get
            {
                lock (_sync)
                {
                    return [.. _packets.Where(static packet => packet.AsSpan(1).StartsWith("CRT\0\0"u8)).Select(NameOf)];
                }
            }
        }

        public byte[][] Sent(string command)
        {
            lock (_sync)
            {
                return [.. _packets.Where(packet => packet.AsSpan(1).StartsWith("CRT\0\0"u8) && NameOf(packet) == command)];
            }
        }

        public void Forget()
        {
            lock (_sync)
            {
                _packets.Clear();
            }
        }

        public async Task WaitForAsync(string command, TimeSpan patience)
        {
            using var timeout = new CancellationTokenSource(patience);
            while (!Commands.Contains(command))
            {
                await Task.Delay(5, timeout.Token);
            }
        }

        public IDeckConnection? Open()
        {
            if (IsHeldByAnotherProgram)
            {
                return null;
            }

            TimesOpened++;
            return _open = new Connection(this);
        }

        public void Report(byte code, byte state)
        {
            var report = new byte[513];
            "ACK\0\0OK\0\0"u8.CopyTo(report.AsSpan(1));
            report[10] = code;
            report[11] = state;
            _open!.Reports.Add(report);
        }

        public void LoseConnection() => _open!.Reports.CompleteAdding();

        private static string NameOf(byte[] packet) =>
            string.Concat(packet.Skip(6).TakeWhile(static value => value is >= (byte)'A' and <= (byte)'Z').Select(static value => (char)value));

        private sealed class Connection(FakeDeck deck) : IDeckConnection
        {
            public System.Collections.Concurrent.BlockingCollection<byte[]> Reports { get; } = [];

            public bool IsClosed { get; private set; }

            public int PacketSize => deck.Model.PacketSize;

            public int Read(byte[] buffer)
            {
                // Throws InvalidOperationException once completed, as a closed stream does with its own.
                var report = Reports.Take();
                report.CopyTo(buffer, 0);
                return report.Length;
            }

            public void Write(byte[] report)
            {
                ObjectDisposedException.ThrowIf(IsClosed, this);
                lock (deck._sync)
                {
                    deck._packets.Add(report);
                }
            }

            public string? ReadFirmware() => Firmware;

            public void Dispose()
            {
                IsClosed = true;
                Reports.CompleteAdding();
            }
        }

        private AjazzModel Model { get; } = model;
    }

    private sealed class FakeContext : IDevicePluginContext
    {
        private readonly System.Threading.Channels.Channel<(string DeviceId, string ControlId, InputCapabilities Event)> _inputs =
            System.Threading.Channels.Channel.CreateUnbounded<(string, string, InputCapabilities)>();

        public System.Collections.Concurrent.ConcurrentQueue<string> Logged { get; } = new();

        public async Task<(string DeviceId, string ControlId, InputCapabilities Event)> NextInputAsync() =>
            await _inputs.Reader.ReadAsync().AsTask().WaitAsync(Patience);

        public void ReportInputEvent(string deviceId, string controlId, InputCapabilities eventType, int value) =>
            _inputs.Writer.TryWrite((deviceId, controlId, eventType));

        public void ReportConnectionStatus(string deviceId, string state, string message)
        {
        }

        public void Log(string level, string message) => Logged.Enqueue(message);
    }
}
