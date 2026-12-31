using Avalonia.Media;
using Avalonia.Media.Imaging;
using DeckHost.App.Sharing;
using DeckHost.App.Views;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Icons;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DeckHost.App.ViewModels;

/// <summary>A page or folder of a shared layout, drawn on the device.</summary>
public sealed record SharedPreviewPage(string Name, IBrush Screen, IReadOnlyList<SharedPreviewTile> Tiles);

/// <summary>One control in the preview. Texts and icons are white: the device is dark in both themes.</summary>
public sealed record SharedPreviewTile(Rect Bounds, string Tip, string Text, Geometry? Shape, Bitmap? Picture, IBrush Background, bool IsUsed)
{
    public bool HasText => Text.Length > 0;

    public bool HasShape => Shape is not null;

    public bool HasPicture => Picture is not null;

    public bool HasIcon => HasShape || HasPicture;

    /// <summary>Text under an icon is small; alone it has the key for itself.</summary>
    public double TextSize => HasIcon ? 11 : 14;

    public double IconSize => Math.Min(Bounds.Width, Bounds.Height) * (HasText ? 0.42 : 0.55);
}

/// <summary>Draws layouts that aren't on the device yet: each control with its icon, text and color.</summary>
internal static class SharedLayoutPreview
{
    private const int PictureSize = 96;
    private const uint DefaultScreen = 0xFF0B1220;

    public static IReadOnlyList<SharedPreviewPage> Of(IReadOnlyList<DeviceProfile> layouts, IReadOnlyDictionary<string, string> icons, DeviceDefinition device, DeviceGeometry geometry, MainViewModel main) =>
        [.. layouts.Select(layout =>
        {
            var screen = BrushOf(layout.Background?.Color ?? layouts[0].Background?.Color) ?? new SolidColorBrush(Color.FromUInt32(DefaultScreen));
            return new SharedPreviewPage(LayoutContents.NameOf(layout, layouts), screen, [.. device.Controls.Select(control => TileOf(control, layout, icons, geometry, screen, main))]);
        })];

    private static SharedPreviewTile TileOf(PhysicalControl control, DeviceProfile layout, IReadOnlyDictionary<string, string> icons, DeviceGeometry geometry, IBrush screen, MainViewModel main)
    {
        var bounds = geometry.Place(control);
        var background = control.Outputs.HasFlag(OutputCapabilities.ColorImage) ? screen : Brushes.Transparent;
        var name = main.NameOfControl(control.Id);
        if (layout.Bindings.FirstOrDefault(binding => string.Equals(binding.ControlId, control.Id, StringComparison.OrdinalIgnoreCase)) is not { } binding)
        {
            return new SharedPreviewTile(bounds, name, string.Empty, null, null, background, false);
        }

        var item = main.FindActionItem(binding.Action);
        var called = NameOf(binding, main);
        var picture = binding.Appearance.IconPath is { } icon && icons.TryGetValue(icon, out var svg) ? Draw(svg) : null;
        var text = binding.Appearance.Text?.Trim() is { Length: > 0 } own ? own : called;
        return new SharedPreviewTile(
            bounds,
            $"{name}: {called}",
            text,
            picture is null ? item?.Icon.Geometry : null,
            picture ?? item?.Icon.Image,
            (IBrush?)BrushOf(binding.Appearance.BackgroundColor) ?? background,
            true);
    }

    /// <summary>What a control does, in a few words.</summary>
    public static string NameOf(ControlBinding binding, MainViewModel main)
    {
        var steps = LayoutContents.ActionsOf(binding).Skip(1).ToList();
        var own = binding.ActionKind == ProfileActionKind.Single || steps.Count == 0;
        var action = own ? binding.Action : steps[0];
        var name = main.FindActionItem(action) is { } item ? item.NameWith(action.EffectiveSettings) : UnavailableAction.ActionName(action);
        return own || steps.Count == 1 ? name : $"{name} + {steps.Count - 1}";
    }

    private static SolidColorBrush? BrushOf(string? color) => Color.TryParse(color, out var parsed) ? new SolidColorBrush(parsed) : null;

    private static Bitmap? Draw(string svg)
    {
        if (IconPreview.FromSvg(svg, PictureSize, svg.Contains("currentColor", StringComparison.OrdinalIgnoreCase)) is not { } png)
        {
            return null;
        }

        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }
}
