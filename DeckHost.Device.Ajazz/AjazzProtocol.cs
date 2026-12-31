using System.Text;
using SkiaSharp;

namespace DeckHost.Device.Ajazz;

/// <summary>
/// The packets these decks understand, as pure functions. Each starts with report id 0, "CRT" and
/// two zeros, then a command in letters, and is filled up with zeros to the deck's packet size.
/// </summary>
internal static class AjazzProtocol
{
    private const byte EveryKey = 0xFF;
    private const int JpegQuality = 90;

    /// <summary>Wakes the deck and makes it listen to the computer.</summary>
    public static IEnumerable<byte[]> Start(AjazzModel model) => [Command(model, "DIS"), Brightness(model, 0)];

    /// <summary>The screens' brightness in percent.</summary>
    public static byte[] Brightness(AjazzModel model, int percent) =>
        Command(model, "LIG", 0, 0, (byte)Math.Clamp(percent, 0, 100));

    /// <summary>A picture for one key: its length and number, then the JPEG in packets. It shows after <see cref="Show"/>.</summary>
    public static IEnumerable<byte[]> Picture(AjazzModel model, int number, byte[] jpeg)
    {
        if (jpeg.Length > ushort.MaxValue)
        {
            throw new ArgumentException("The deck takes pictures up to 64 KB.", nameof(jpeg));
        }

        yield return Command(model, "BAT", 0, 0, (byte)(jpeg.Length >> 8), (byte)jpeg.Length, (byte)number);
        for (var offset = 0; offset < jpeg.Length; offset += model.PacketSize)
        {
            var packet = new byte[1 + model.PacketSize];
            jpeg.AsSpan(offset, Math.Min(model.PacketSize, jpeg.Length - offset)).CopyTo(packet.AsSpan(1));
            yield return packet;
        }
    }

    /// <summary>Shows the pictures sent since the last time.</summary>
    public static byte[] Show(AjazzModel model) => Command(model, "STP");

    /// <summary>Empties every screen.</summary>
    public static IEnumerable<byte[]> Clear(AjazzModel model)
    {
        yield return Command(model, "CLE", 0, 0, 0, EveryKey);
        if (model.Protocol >= 2)
        {
            yield return Show(model);
        }
    }

    /// <summary>Says that the computer is still there.</summary>
    public static byte[] KeepAlive(AjazzModel model) => Command(model, "CONNECT");

    /// <summary>Says goodbye and puts the deck to sleep.</summary>
    public static IEnumerable<byte[]> Stop(AjazzModel model) =>
        [Command(model, "CLE", 0, 0, (byte)'D', (byte)'C'), Command(model, "HAN")];

    /// <summary>The brightness of the lights under the knobs in percent.</summary>
    public static byte[] LedBrightness(AjazzModel model, int percent) =>
        Command(model, "LBLIG", (byte)Math.Clamp(percent, 0, 100));

    /// <summary>The colors of the lights under the knobs: red, green and blue for each.</summary>
    public static byte[] LedColors(AjazzModel model, byte[] colors) => Command(model, "SETLB", colors);

    /// <summary>The feature report to read the firmware version with (20 bytes on the wire: HidSharp takes the first one).</summary>
    public static byte[] FirmwareRequest()
    {
        var report = new byte[21];
        report[0] = 0x01;
        return report;
    }

    /// <summary>The version in the answer ("V3.Mbox_N4E.02.014"): its first run of readable text, or null.</summary>
    public static string? FirmwareVersion(ReadOnlySpan<byte> report)
    {
        var start = 0;
        while (start < report.Length && !IsText(report[start]))
        {
            start++;
        }

        var end = start;
        while (end < report.Length && IsText(report[end]))
        {
            end++;
        }

        var version = Encoding.ASCII.GetString(report[start..end]).Trim();
        return version.Length > 2 ? version : null;

        static bool IsText(byte value) => value is >= 0x20 and < 0x7F;
    }

    /// <summary>A rendered control (RGBA) as the JPEG the deck wants: at the same size, turned as its screen is built in.</summary>
    public static byte[] EncodeJpeg(ReadOnlySpan<byte> rgba, int width, int height, int rotation)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var source = new SKBitmap(info);
        rgba[..Math.Min(rgba.Length, info.BytesSize)].CopyTo(source.GetPixelSpan());

        var onItsSide = rotation % 180 != 0;
        var (outWidth, outHeight) = onItsSide ? (height, width) : (width, height);
        using var surface = SKSurface.Create(new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        canvas.Translate(outWidth / 2f, outHeight / 2f);
        canvas.RotateDegrees(rotation);
        canvas.Translate(-width / 2f, -height / 2f);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return data.ToArray();
    }

    private static byte[] Command(AjazzModel model, string name, params ReadOnlySpan<byte> arguments)
    {
        var packet = new byte[1 + model.PacketSize];
        "CRT"u8.CopyTo(packet.AsSpan(1));
        Encoding.ASCII.GetBytes(name, packet.AsSpan(6));
        arguments.CopyTo(packet.AsSpan(6 + name.Length));
        return packet;
    }
}
