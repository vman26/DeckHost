using System.Buffers.Binary;
using DeckHost.Contracts.Enums;

namespace DeckHost.Device.Ajazz;

/// <summary>An input the deck reported, as DeckHost sees it.</summary>
internal readonly record struct AjazzInput(string ControlId, InputCapabilities Event, int Value);

/// <summary>
/// Turns a deck's reports into inputs. A report is "ACK" and "OK" with one code at byte 9 (which
/// key or knob) and its state at byte 10 (1 down, 0 up); the older protocols only report presses.
/// It remembers what is held, so use one per connection.
/// </summary>
internal sealed class AjazzInputReader(AjazzModel model)
{
    private const int CodeAt = 9;
    private const int StateAt = 10;
    private const int TouchXAt = 11;

    private enum Kind
    {
        Button,
        KnobPress,
        Turn,
        Touch,
        Swipe,
    }

    private static readonly Dictionary<byte, (string Id, Kind Kind, int Value)> Akp153 =
        Enumerable.Range(0, 15).ToDictionary(static index => (byte)(((4 - (index % 5)) * 3) + (index / 5) + 1), static index => ($"key.{index}", Kind.Button, 1));

    private static readonly Dictionary<byte, (string Id, Kind Kind, int Value)> Akp05 = new(Keys(10))
    {
        [0x37] = ("encoder.0", Kind.KnobPress, 1), [0xA0] = ("encoder.0", Kind.Turn, -1), [0xA1] = ("encoder.0", Kind.Turn, 1),
        [0x35] = ("encoder.1", Kind.KnobPress, 1), [0x50] = ("encoder.1", Kind.Turn, -1), [0x51] = ("encoder.1", Kind.Turn, 1),
        [0x33] = ("encoder.2", Kind.KnobPress, 1), [0x90] = ("encoder.2", Kind.Turn, -1), [0x91] = ("encoder.2", Kind.Turn, 1),
        [0x36] = ("encoder.3", Kind.KnobPress, 1), [0x70] = ("encoder.3", Kind.Turn, -1), [0x71] = ("encoder.3", Kind.Turn, 1),
        [0x40] = ("touch.0", Kind.Touch, 1),
        [0x41] = ("touch.1", Kind.Touch, 1),
        [0x42] = ("touch.2", Kind.Touch, 1),
        [0x43] = ("touch.3", Kind.Touch, 1),
        [0x38] = (AjazzModel.SwipeControlId, Kind.Swipe, -1),
        [0x39] = (AjazzModel.SwipeControlId, Kind.Swipe, 1),
    };

    private static readonly Dictionary<byte, (string Id, Kind Kind, int Value)> Akp03 = new(Keys(6))
    {
        [0x25] = ("button.0", Kind.Button, 1),
        [0x30] = ("button.1", Kind.Button, 1),
        [0x31] = ("button.2", Kind.Button, 1),
        [0x35] = ("encoder.0", Kind.KnobPress, 1), [0x50] = ("encoder.0", Kind.Turn, -1), [0x51] = ("encoder.0", Kind.Turn, 1),
        [0x33] = ("encoder.1", Kind.KnobPress, 1), [0x90] = ("encoder.1", Kind.Turn, -1), [0x91] = ("encoder.1", Kind.Turn, 1),
        [0x34] = ("encoder.2", Kind.KnobPress, 1), [0x60] = ("encoder.2", Kind.Turn, -1), [0x61] = ("encoder.2", Kind.Turn, 1),
    };

    /// <summary>Where each zone of the strip starts and ends, in the pixels the touch position is given in.</summary>
    private static readonly (int From, int To)[] ZonePixels = [(5, 181), (204, 380), (403, 579), (602, 778)];

    private readonly Dictionary<byte, (string Id, Kind Kind, int Value)> _codes = model.Layout switch
    {
        AjazzLayout.Akp153 => Akp153,
        AjazzLayout.Akp05 => Akp05,
        _ => Akp03,
    };

    private readonly HashSet<string> _held = [];

    /// <summary>The very first firmware (which has no serial number either) leaves "ACK" out of its reports.</summary>
    public bool AcceptsReportsWithoutAck { get; init; }

    /// <summary>The code of the last report when this model doesn't have it, for the log.</summary>
    public byte? UnknownCode { get; private set; }

    /// <summary>The inputs in a report, given with its report id (0) in front as HidSharp reads it.</summary>
    public IReadOnlyList<AjazzInput> Read(ReadOnlySpan<byte> report)
    {
        UnknownCode = null;
        if (report.Length <= 1 + StateAt)
        {
            return [];
        }

        var data = report[1..];
        if (!data.StartsWith("ACK"u8) && !AcceptsReportsWithoutAck)
        {
            return [];
        }

        // Where a finger is on the strip while it moves: the tap or swipe is a report of its own.
        if (data.StartsWith("ACK\0ARX\0"u8))
        {
            return [];
        }

        var code = data[CodeAt];
        var isDown = data[StateAt] != 0;
        if (code == 0)
        {
            return isDown ? [] : LetGo(data);
        }

        if (!_codes.TryGetValue(code, out var input))
        {
            UnknownCode = code;
            return [];
        }

        return input.Kind switch
        {
            Kind.Turn => [new AjazzInput(input.Id, InputCapabilities.Rotate, input.Value)],
            Kind.Swipe => isDown ? [] : [new AjazzInput(input.Id, InputCapabilities.Swipe, input.Value)],
            Kind.Touch => isDown ? Hold(input.Id) : _held.Contains(input.Id) ? Release(input.Id) : Tap(input.Id),
            Kind.KnobPress when model is { ReportsRelease: true, KnobsReportRelease: false } => isDown ? Tap(input.Id) : [],
            _ when !model.ReportsRelease => Tap(input.Id),
            _ => isDown ? Hold(input.Id) : Release(input.Id),
        };
    }

    /// <summary>
    /// A report without a code: nothing is held any more. Newer firmware of the decks with a strip
    /// ends a tap this way, with the place of the finger instead of the zone's code.
    /// </summary>
    private IReadOnlyList<AjazzInput> LetGo(ReadOnlySpan<byte> data)
    {
        if (_held.Count > 0)
        {
            return [.. _held.ToList().SelectMany(Release)];
        }

        if (model.Layout != AjazzLayout.Akp05 || data.Length < TouchXAt + 2 || !data[3..].StartsWith("\0\0OK"u8) || data[(TouchXAt + 2)..].ContainsAnyExcept((byte)0))
        {
            return [];
        }

        var x = BinaryPrimitives.ReadUInt16BigEndian(data[TouchXAt..]);
        var zone = Array.FindIndex(ZonePixels, pixels => x >= pixels.From && x <= pixels.To);
        return zone < 0 ? [] : Tap($"touch.{zone}");
    }

    private AjazzInput[] Hold(string id) => _held.Add(id) ? [new AjazzInput(id, InputCapabilities.Press, 1)] : [];

    private AjazzInput[] Release(string id) => _held.Remove(id) ? [new AjazzInput(id, InputCapabilities.Release, 0)] : [];

    private static AjazzInput[] Tap(string id) => [new AjazzInput(id, InputCapabilities.Press, 1), new AjazzInput(id, InputCapabilities.Release, 0)];

    private static Dictionary<byte, (string Id, Kind Kind, int Value)> Keys(int count) =>
        Enumerable.Range(0, count).ToDictionary(static index => (byte)(index + 1), static index => ($"key.{index}", Kind.Button, 1));
}
