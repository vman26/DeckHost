using DeckHost.Contracts.Enums;

namespace MyDeck;

/// <summary>The deck's own language: bytes in, bytes out. No USB here, so it's easy to test.</summary>
public static class MyDeckProtocol
{
    public const int ReportLength = 1024;
    private const int HeaderLength = 4;

    /// <summary>An input report is [report id, key 1, key 2, …], 1 while the key is down. Returns what changed.</summary>
    public static IEnumerable<(int Key, InputCapabilities Event)> ReadKeys(byte[] report, bool[] down)
    {
        for (var key = 0; key < down.Length && key + 1 < report.Length; key++)
        {
            var isDown = report[key + 1] != 0;
            if (isDown != down[key])
            {
                down[key] = isDown;
                yield return (key, isDown ? InputCapabilities.Press : InputCapabilities.Release);
            }
        }
    }

    /// <summary>A picture goes out as JPEG in parts: [2, key, part, 1 when it's the last part, …].</summary>
    public static IEnumerable<byte[]> ImageReports(int key, byte[] jpeg)
    {
        const int room = ReportLength - HeaderLength;
        for (var start = 0; start < jpeg.Length; start += room)
        {
            var length = Math.Min(room, jpeg.Length - start);
            var report = new byte[ReportLength];
            report[0] = 2;
            report[1] = (byte)key;
            report[2] = (byte)(start / room);
            report[3] = (byte)(start + length == jpeg.Length ? 1 : 0);
            jpeg.AsSpan(start, length).CopyTo(report.AsSpan(HeaderLength));
            yield return report;
        }
    }
}
