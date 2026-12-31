using SkiaSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeckHost.App.Platform;

/// <summary>
/// Finds an app's icon as a picture file the renderer can draw: taken out of the program on Windows
/// (kept as PNG in DeckHost's cache), looked up in the icon theme on Linux.
/// </summary>
internal static class AppIcons
{
    private const int IconSize = 128;
    private const int BytesPerPixel = 4;

    /// <summary>hicolor folders, best size for a key first.</summary>
    private static readonly string[] ThemeSizes = ["256x256", "128x128", "scalable", "512x512", "96x96", "64x64", "48x48"];

    private static readonly ConcurrentDictionary<string, string?> LinuxIcons = new(StringComparer.Ordinal);

    internal static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeckHost", "cache", "app-icons");

    /// <summary>The icon of a program file, or null when it has none.</summary>
    [SupportedOSPlatform("windows")]
    public static string? ForWindows(string program, string id) => Keep(Extract(program), id);

    /// <summary>Keeps a picture in the cache and says where; null when there is none.</summary>
    internal static string? Keep(byte[]? png, string id)
    {
        if (png is null)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(CacheDirectory);
            var path = Path.Combine(CacheDirectory, id + ".png");
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, png);
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The theme icon called <paramref name="iconName"/>, else the one named like the program.</summary>
    public static string? ForLinux(string? iconName, string program) => LinuxIcons.GetOrAdd(
        $"{iconName}|{program}",
        _ => FindThemeIcon(DataDirectories(), iconName, program));

    /// <summary>The first file for one of the names in the data directories' hicolor theme or pixmaps.</summary>
    internal static string? FindThemeIcon(IEnumerable<string> dataDirectories, params string?[] names)
    {
        var directories = dataDirectories.ToList();
        foreach (var name in names)
        {
            // An app chooses this name: only a plain one, never a path.
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name))
            {
                continue;
            }

            var found = directories
                .SelectMany(static data => ThemeSizes.Select(size => Path.Combine(data, "icons", "hicolor", size, "apps")).Append(Path.Combine(data, "pixmaps")))
                .SelectMany(folder => new[] { Path.Combine(folder, name + ".png"), Path.Combine(folder, name + ".svg") })
                .FirstOrDefault(File.Exists);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    internal static IEnumerable<string> DataDirectories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var shared = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } set ? set : "/usr/local/share:/usr/share";
        return shared.Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Concat([home, Path.Combine(home, "flatpak/exports/share"), "/var/lib/flatpak/exports/share"])
            .Where(static directory => directory.Length > 0)
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>The program's first icon as PNG.</summary>
    [SupportedOSPlatform("windows")]
    internal static byte[]? Extract(string program)
    {
        var icons = new IntPtr[1];
        if (PrivateExtractIconsW(program, 0, IconSize, IconSize, icons, null, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (!GetIconInfo(icons[0], out var info))
            {
                return null;
            }

            try
            {
                return info.Color == IntPtr.Zero ? null : Encode(info.Color);
            }
            finally
            {
                DeleteObject(info.Color);
                DeleteObject(info.Mask);
            }
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }

    /// <summary>A picture from the shell (<c>IShellItemImageFactory</c>) as PNG; the bitmap is deleted.</summary>
    [SupportedOSPlatform("windows")]
    internal static byte[]? EncodeAndDelete(IntPtr bitmap)
    {
        try
        {
            return Encode(bitmap, SKAlphaType.Premul);
        }
        finally
        {
            DeleteObject(bitmap);
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[]? Encode(IntPtr colorBitmap, SKAlphaType alpha = SKAlphaType.Unpremul)
    {
        // Top-down (negative height) 32-bit rows, which is Skia's BGRA layout.
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = IconSize,
            Height = -IconSize,
            Planes = 1,
            BitCount = 8 * BytesPerPixel,
        };
        var pixels = new byte[IconSize * IconSize * BytesPerPixel];
        var screen = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(screen, colorBitmap, 0, IconSize, pixels, ref header, 0) == 0)
            {
                return null;
            }
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, screen);
        }

        // Icons from before Windows XP carry no alpha at all.
        var hasAlpha = false;
        for (var i = BytesPerPixel - 1; i < pixels.Length && !hasAlpha; i += BytesPerPixel)
        {
            hasAlpha = pixels[i] != 0;
        }

        var format = new SKImageInfo(IconSize, IconSize, SKColorType.Bgra8888, hasAlpha ? alpha : SKAlphaType.Opaque);
        using var image = SKImage.FromPixelCopy(format, pixels);
        using var data = image?.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public int HotspotX;
        public int HotspotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PrivateExtractIconsW(string file, int index, int width, int height, [Out] IntPtr[] icons, [Out] uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr deviceContext, IntPtr bitmap, uint start, uint lines, [Out] byte[] pixels, ref BitmapInfoHeader info, uint usage);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
