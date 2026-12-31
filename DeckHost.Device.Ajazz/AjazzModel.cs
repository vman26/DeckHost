using System.Globalization;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace DeckHost.Device.Ajazz;

/// <summary>The three devices behind all these brands.</summary>
internal enum AjazzLayout
{
    /// <summary>15 keys and three small displays beside them (AKP153).</summary>
    Akp153,

    /// <summary>10 keys, a touch strip of four zones and four knobs (AKP05).</summary>
    Akp05,

    /// <summary>6 keys, three buttons and three knobs (AKP03).</summary>
    Akp03,
}

/// <summary>
/// One deck as it is sold: brand, name, USB ids, which device it really is and which version of the
/// protocol it speaks. The ids, key numbers, input codes and picture sizes come from the OpenDeck
/// plugins for these decks, which their owners tested (4ndv/opendeck-akp153, 4ndv/opendeck-akp03,
/// ambiso/opendeck-akp05, 4ndv/mirajazz), and from MiraBox's SDK, which describes the same hardware
/// under MiraBox's names (293s, N4, N3). None was checked with DeckHost on a real deck yet.
/// </summary>
/// <param name="Protocol">
/// 1: 512-byte packets, a key reports only that it was pressed, and every deck has the same serial number.
/// 2: 1024-byte packets, also only presses. 3: 1024-byte packets, presses and releases.
/// </param>
/// <param name="HasLeds">An RGB light under each knob (the Pro models).</param>
internal sealed record AjazzModel(string Brand, string Name, int VendorId, int ProductId, AjazzLayout Layout, int Protocol, bool HasLeds = false)
{
    public const string MainDisplayId = "main";
    public const string SideDisplayId = "side";
    public const string StripDisplayId = "strip";
    public const string SwipeControlId = "touch.swipe";
    public const int StripZones = 4;

    // Designer layout, the same measures as the MiraBox models so the decks look alike.
    private const double Margin = 24;
    private const double KeySize = 100;
    private const double KeyGap = 16;
    private const double KnobSize = 80;
    private const double ButtonHeight = 40;

    private const InputCapabilities Taps = InputCapabilities.Press | InputCapabilities.Release;
    private const InputCapabilities KnobInputs = Taps | InputCapabilities.Rotate;
    private const OutputCapabilities Pictures = OutputCapabilities.ColorImage | OutputCapabilities.Text;

    /// <summary>
    /// Every deck this plugin drives. Decks that MiraBox's SDK knows are left out, also when they are
    /// sold under another brand with MiraBox's ids (Soomfon Studio Control Deck, 5548:6670): the
    /// MiraBox plugin has those, and two plugins can't drive one deck.
    /// </summary>
    public static IReadOnlyList<AjazzModel> All { get; } =
    [
        new("Ajazz", "AKP153", 0x5548, 0x6674, AjazzLayout.Akp153, 1),
        new("Ajazz", "AKP153E", 0x0300, 0x1010, AjazzLayout.Akp153, 1),
        new("Ajazz", "AKP153R", 0x0300, 0x1020, AjazzLayout.Akp153, 1),
        new("Ajazz", "AKP153E (rev. 2)", 0x0300, 0x3010, AjazzLayout.Akp153, 3),
        new("Ajazz", "AKP153R (rev. 2)", 0x0300, 0x3011, AjazzLayout.Akp153, 3),
        new("Mars Gaming", "MSD-ONE", 0x0b00, 0x1000, AjazzLayout.Akp153, 1),
        new("Mars Gaming", "MSD-ONE (rev. 2)", 0x0b00, 0x1005, AjazzLayout.Akp153, 3),
        new("Soomfon", "Stream Controller XF-CN001", 0x1500, 0x3003, AjazzLayout.Akp153, 3),
        new("Exibel", "XF-A3503A", 0x1500, 0x3004, AjazzLayout.Akp153, 3),
        new("Streonor", "S15", 0x1500, 0x3005, AjazzLayout.Akp153, 3),
        new("Mad Dog", "GK150K", 0x0c00, 0x1000, AjazzLayout.Akp153, 1),
        new("Mad Dog", "GK150K (v3)", 0x1200, 0x2014, AjazzLayout.Akp153, 3),
        new("Mad Dog", "GK150KN Neo", 0x1200, 0x2026, AjazzLayout.Akp153, 3),
        new("Risemode", "Vision 01", 0x0a00, 0x1001, AjazzLayout.Akp153, 1),
        new("TMICE", "Stream Controller", 0x0500, 0x1001, AjazzLayout.Akp153, 1),
        new("Womier", "D15", 0x0600, 0x1000, AjazzLayout.Akp153, 1),
        new("Monstargear", "MonstarDeck TS115", 0x0400, 0x1000, AjazzLayout.Akp153, 1),
        new("Anko", "Shortcut Dock", 0x0100, 0x1008, AjazzLayout.Akp153, 3),

        new("Ajazz", "AKP05", 0x0300, 0x3006, AjazzLayout.Akp05, 3),
        new("Ajazz", "AKP05E", 0x0300, 0x3004, AjazzLayout.Akp05, 3),
        new("Ajazz", "AKP05E Pro", 0x0300, 0x3013, AjazzLayout.Akp05, 3, HasLeds: true),
        new("Ajazz", "AKP05CN Pro", 0x0300, 0x3014, AjazzLayout.Akp05, 3, HasLeds: true),
        new("VSDinside", "N4", 0x5548, 0x1004, AjazzLayout.Akp05, 3),
        new("VSDinside", "N4 Pro", 0x5548, 0x1023, AjazzLayout.Akp05, 3, HasLeds: true),
        new("Mars Gaming", "MSD-Pro", 0x0b00, 0x1003, AjazzLayout.Akp05, 3),
        new("Soomfon", "CN003", 0x1500, 0x3002, AjazzLayout.Akp05, 3),
        new("Streonor", "S10 Pro", 0x1500, 0x3007, AjazzLayout.Akp05, 3),
        new("Redragon", "SS-552", 0x0200, 0x3001, AjazzLayout.Akp05, 3),

        new("Ajazz", "AKP03", 0x0300, 0x1001, AjazzLayout.Akp03, 2),
        new("Ajazz", "AKP03E", 0x0300, 0x1002, AjazzLayout.Akp03, 2),
        new("Ajazz", "AKP03R", 0x0300, 0x1003, AjazzLayout.Akp03, 2),
        new("Ajazz", "AKP03E (rev. 2)", 0x0300, 0x3002, AjazzLayout.Akp03, 3),
        new("Ajazz", "AKP03R (rev. 2)", 0x0300, 0x3003, AjazzLayout.Akp03, 3),
        new("Soomfon", "Stream Controller SE", 0x1500, 0x3001, AjazzLayout.Akp03, 3),
        new("Mars Gaming", "MSD-TWO", 0x0b00, 0x1001, AjazzLayout.Akp03, 2),
        new("TreasLin", "N3", 0x5548, 0x1001, AjazzLayout.Akp03, 3),
        new("Redragon", "Skyrider SS-551", 0x0200, 0x2000, AjazzLayout.Akp03, 3),
    ];

    public static AjazzModel? Find(int vendorId, int productId) =>
        All.FirstOrDefault(model => model.VendorId == vendorId && model.ProductId == productId);

    /// <summary>"Ajazz AKP153".</summary>
    public string FullName => $"{Brand} {Name}";

    /// <summary>The device id without a serial number: "ajazz.55486674".</summary>
    public string BaseDeviceId => string.Create(CultureInfo.InvariantCulture, $"ajazz.{VendorId:x4}{ProductId:x4}");

    /// <summary>Bytes in a packet, without the report id in front.</summary>
    public int PacketSize => Protocol == 1 ? 512 : 1024;

    /// <summary>The oldest decks all report the same serial number (and on Windows a different one each time).</summary>
    public bool HasOwnSerial => Protocol > 1;

    /// <summary>Keys and buttons report when they are let go, so a long press can be told from a press.</summary>
    public bool ReportsRelease => Protocol >= 3;

    /// <summary>The AKP05's knobs report a press only, also on the newest firmware.</summary>
    public bool KnobsReportRelease => ReportsRelease && Layout != AjazzLayout.Akp05;

    /// <summary>The decks with knobs go back to their own screen when they hear nothing for a while.</summary>
    public bool NeedsKeepAlive => Layout != AjazzLayout.Akp153;

    public int LedCount => HasLeds ? StripZones : 0;

    /// <summary>How far a picture is turned clockwise before it is sent.</summary>
    public int Rotation => (Layout, Protocol) switch
    {
        (AjazzLayout.Akp153, _) => 270,
        (AjazzLayout.Akp05, _) => 180,
        (_, >= 3) => 90,
        _ => 0,
    };

    private int KeyPixels => (Layout, Protocol) switch
    {
        (AjazzLayout.Akp153, 1) => 85,
        (AjazzLayout.Akp153, _) => 95,
        (AjazzLayout.Akp05, _) => 112,
        (_, >= 3) => 64,
        _ => 60,
    };

    /// <summary>The number the deck knows a control's picture by (counted from 1), or null when it has none.</summary>
    public int? PictureNumber(string controlId)
    {
        var dot = controlId.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0 || !int.TryParse(controlId.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return null;
        }

        return (Layout, controlId[..dot]) switch
        {
            // From the top right, down each column.
            (AjazzLayout.Akp153, "key") when index < 15 => ((4 - (index % 5)) * 3) + (index / 5) + 1,
            (AjazzLayout.Akp153, "screen") when index < 3 => 16 + index,

            // The strip is 1 to 4, then the bottom row and the top row.
            (AjazzLayout.Akp05, "key") when index < 10 => index < 5 ? 11 + index : 1 + index,
            (AjazzLayout.Akp05, "touch") when index < StripZones => 1 + index,
            (AjazzLayout.Akp03, "key") when index < 6 => 1 + index,
            _ => null,
        };
    }

    /// <summary>The device's descriptor: controls, identity, displays and capabilities.</summary>
    public DeviceDefinition Describe(string deviceId, bool isConnected, string? serial, string? firmware, string? detail)
    {
        var controls = Controls();
        var (columns, rows) = Layout switch
        {
            AjazzLayout.Akp153 => (5, 3),
            AjazzLayout.Akp05 => (5, 2),
            _ => (3, 2),
        };
        List<DeviceDisplay> displays = [Display(MainDisplayId, columns, rows)];
        if (Layout == AjazzLayout.Akp153)
        {
            displays.Add(Display(SideDisplayId, 1, 3));
        }
        else if (Layout == AjazzLayout.Akp05)
        {
            displays.Add(Display(StripDisplayId, StripZones, 1));
        }

        return new DeviceDefinition(deviceId, FullName, controls, isConnected, detail)
        {
            Identity = new DeviceIdentity(Brand, Name, HasOwnSerial ? serial : null, FirmwareVersion: firmware, Connection: "USB"),
            Displays = displays,
            Capabilities = DeviceCapabilities.Images | DeviceCapabilities.Brightness | DeviceCapabilities.Firmware | DeviceCapabilities.Settings
                | (Layout == AjazzLayout.Akp05 ? DeviceCapabilities.Touch : DeviceCapabilities.None)
                | (HasLeds ? DeviceCapabilities.RgbLights : DeviceCapabilities.None),
            Limits = new DeviceLimits { Notes = Notes() },
        };

        DeviceDisplay Display(string id, int across, int down)
        {
            var on = controls.Where(control => control.DisplayId == id).ToList();
            return new DeviceDisplay(id, across * on[0].RenderWidth, down * on[0].RenderHeight)
            {
                RotationDegrees = Rotation,
                ControlIds = [.. on.Select(static control => control.Id)],
            };
        }
    }

    private List<string> Notes()
    {
        var notes = new List<string>();
        if (Layout == AjazzLayout.Akp153)
        {
            notes.Add("The three small displays only show pictures; they can't be pressed.");
        }

        if (!ReportsRelease)
        {
            notes.Add("This version of the deck doesn't report when a key is let go, so holding a key does the same as pressing it.");
        }

        if (!HasOwnSerial)
        {
            notes.Add("Every deck of this version has the same serial number: with two of them, DeckHost can't always tell which is which.");
        }

        notes.Add("Preview: built from the published protocol and not yet checked on this model. Please report how it works.");
        return notes;
    }

    private List<PhysicalControl> Controls()
    {
        const double Step = KeySize + KeyGap;
        var controls = new List<PhysicalControl>();
        var keyInputs = ReportsRelease ? Taps | InputCapabilities.LongPress : Taps;
        switch (Layout)
        {
            case AjazzLayout.Akp153:
                AddKeys(5, 3);
                var side = Protocol == 1 ? 85 : 82;
                for (var index = 0; index < 3; index++)
                {
                    controls.Add(Picture($"screen.{index}", $"Display {index + 1}", ControlType.Display, new Rect(Margin + (5 * Step), Margin + (index * Step) + 10, 80, 80), InputCapabilities.None, side, side, SideDisplayId));
                }

                break;

            case AjazzLayout.Akp05:
                AddKeys(5, 2);
                AddStripAndKnobs();
                break;

            default:
                AddKeys(3, 2);
                const double ButtonWidth = KeySize;
                for (var index = 0; index < 3; index++)
                {
                    controls.Add(new PhysicalControl($"button.{index}", $"Button {index + 1}", ControlType.Button, new Rect(Margin + (index * Step), Margin + (2 * Step), ButtonWidth, ButtonHeight), keyInputs, OutputCapabilities.None));
                }

                // One knob above two others, right of the keys (numbered as on the MiraBox N3).
                const double Knobs = Margin + (3 * Step) + 14;
                controls.Add(Knob(0, Knobs + 65, Margin + 10));
                controls.Add(Knob(1, Knobs, Margin + 120));
                controls.Add(Knob(2, Knobs + 130, Margin + 120));
                break;
        }

        return controls;

        void AddKeys(int columns, int rows)
        {
            for (var index = 0; index < columns * rows; index++)
            {
                controls.Add(Picture($"key.{index}", $"Key {index + 1}", ControlType.Key, new Rect(Margin + (index % columns * Step), Margin + (index / columns * Step), KeySize, KeySize), keyInputs, KeyPixels, KeyPixels, MainDisplayId));
            }
        }

        void AddStripAndKnobs()
        {
            const double StripTop = Margin + (2 * Step) + 8;
            const double ZoneGap = 8;
            const double SwipeHeight = 28;
            const double Width = (5 * Step) - KeyGap;
            const double ZoneWidth = (Width - ((StripZones - 1) * ZoneGap)) / StripZones;
            var zoneHeight = Math.Round(ZoneWidth * 112 / 176);
            var swipeTop = StripTop + zoneHeight + 8;
            for (var index = 0; index < StripZones; index++)
            {
                controls.Add(Picture($"touch.{index}", $"Touch {index + 1}", ControlType.TouchSurface, new Rect(Margin + (index * (ZoneWidth + ZoneGap)), StripTop, ZoneWidth, zoneHeight), Taps, 176, 112, StripDisplayId));
            }

            controls.Add(new PhysicalControl(SwipeControlId, "Touch Strip Swipe", ControlType.TouchSurface, new Rect(Margin, swipeTop, Width, SwipeHeight), InputCapabilities.Swipe, OutputCapabilities.None));
            for (var index = 0; index < StripZones; index++)
            {
                var center = Margin + (index * (ZoneWidth + ZoneGap)) + (ZoneWidth / 2);
                controls.Add(Knob(index, center - (KnobSize / 2), swipeTop + SwipeHeight + 20) with
                {
                    LedIndex = HasLeds ? index : null,
                    DisplayControlId = $"touch.{index}",
                });
            }
        }
    }

    private PhysicalControl Picture(string id, string name, ControlType type, Rect bounds, InputCapabilities inputs, int width, int height, string displayId) =>
        new(id, name, type, bounds, inputs, Pictures, width, height, PictureNumber(id)?.ToString(CultureInfo.InvariantCulture)) { DisplayId = displayId };

    private static PhysicalControl Knob(int index, double x, double y) =>
        new($"encoder.{index}", $"Knob {index + 1}", ControlType.Encoder, new Rect(x, y, KnobSize, KnobSize), KnobInputs, OutputCapabilities.None) { Shape = ControlShape.Round };
}
