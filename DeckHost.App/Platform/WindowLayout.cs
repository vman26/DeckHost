using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;

namespace DeckHost.App.Platform;

/// <summary>How the main window was left: its place and size, the panel on the right and what is collapsed in the list on the left.</summary>
/// <param name="X">In screen pixels; null before the window was ever moved or closed.</param>
/// <param name="PanelWidth">The width of Setup, Actions and Ask on the right.</param>
/// <param name="SideBySide">The actions stay open next to Setup.</param>
/// <param name="Folded">The levels of the profile list collapsed (true) or expanded (false) by hand.</param>
public sealed record WindowLayout(
    int? X = null,
    int? Y = null,
    double Width = WindowLayout.DefaultWidth,
    double Height = WindowLayout.DefaultHeight,
    bool Maximized = false,
    double PanelWidth = WindowLayout.DefaultPanelWidth,
    bool SideBySide = false,
    IReadOnlyDictionary<string, bool>? Folded = null)
{
    public const double DefaultWidth = 1440;
    public const double DefaultHeight = 920;
    public const double DefaultPanelWidth = 372;
    public const double MinPanelWidth = 320;
    public const double MaxPanelWidth = 720;

    /// <summary>How much of the window's top edge has to be on a screen for it to be reachable.</summary>
    private const int ReachableWidth = 120;
    private const int ReachableHeight = 40;

    public static double ClampPanel(double width) =>
        double.IsFinite(width) && width > 0 ? Math.Clamp(width, MinPanelWidth, MaxPanelWidth) : DefaultPanelWidth;

    /// <summary>Whether the window's title bar would be on one of the screens (not when its monitor was unplugged).</summary>
    public bool IsReachable(IEnumerable<PixelRect> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (X is not { } x || Y is not { } y)
        {
            return false;
        }

        var top = new PixelRect(x, y, (int)Math.Max(Width, ReachableWidth), ReachableHeight);
        return screens.Select(screen => screen.Intersect(top)).Any(static seen => seen.Width >= ReachableWidth && seen.Height >= ReachableHeight / 2);
    }

    /// <summary>What the file holds, or the defaults when there is none or it can't be read.</summary>
    public static WindowLayout Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<WindowLayout>(File.ReadAllText(path)) is { } layout)
            {
                return layout with
                {
                    PanelWidth = ClampPanel(layout.PanelWidth),
                    Width = double.IsFinite(layout.Width) && layout.Width > 0 ? layout.Width : DefaultWidth,
                    Height = double.IsFinite(layout.Height) && layout.Height > 0 ? layout.Height : DefaultHeight,
                };
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new WindowLayout();
    }

    /// <summary>Writes the file as a whole; a window that can't be remembered is no reason to stop.</summary>
    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
