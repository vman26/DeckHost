using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System;
using System.Collections.Generic;

namespace DeckHost.App.Views;

/// <summary>
/// How a device looks wherever DeckHost draws one (the editor, the previews, the desktop deck and the
/// device simulator): a dark body with light falling on its top edge, black glass around the screens,
/// and knobs, buttons and wheels one can tell apart. The device is dark in the light theme too, as the
/// real ones are, so these colors aren't part of the themes. Sizes are in layout units; a drawing that
/// scales them itself passes its scale.
/// </summary>
public static class DeviceLook
{
    /// <summary>How far the black glass reaches beyond the screen it is around.</summary>
    public const double GlassMargin = 5;

    /// <summary>The rounding of a key, as a part of its shortest side.</summary>
    public const double KeyRounding = 0.16;

    private const double BodyRadius = 28;
    private const double GlassRadius = 15;
    private const double ScreenRadius = 11;

    /// <summary>How far one step turns a knob in the drawing.</summary>
    public const double DegreesPerStep = 15;

    /// <summary>What a key shows as long as it has no picture.</summary>
    public static readonly IBrush EmptyKey = Solid("#101216");

    public static readonly IBrush Text = Solid("#A5A8B0");

    /// <summary>The light on the edge of a key: bright at the top, a thin rim below.</summary>
    public static readonly IBrush KeyRim = Vertical(("#38FFFFFF", 0), ("#16FFFFFF", 0.2), ("#16FFFFFF", 1));

    private static readonly IBrush BodyFill = new ImmutableLinearGradientBrush(
        [new ImmutableGradientStop(0, Color.Parse("#33353B")), new ImmutableGradientStop(0.3, Color.Parse("#1C1D21")), new ImmutableGradientStop(1, Color.Parse("#141518"))],
        startPoint: new RelativePoint(0.41, 0, RelativeUnit.Relative),
        endPoint: new RelativePoint(0.59, 1, RelativeUnit.Relative));

    private static readonly IBrush BodyRim = Vertical(("#38FFFFFF", 0), ("#14FFFFFF", 0.08), ("#14FFFFFF", 1));
    private static readonly IBrush Glass = Solid("#050608");
    private static readonly IBrush ButtonFill = Vertical(("#3B3D44", 0), ("#24262B", 1));
    private static readonly IBrush WheelRib = Solid("#5A5D66");
    private static readonly IBrush LightOff = Solid("#33353C");
    private static readonly IBrush KnobGap = Solid("#0C0D0F");
    private static readonly IBrush Tick = Solid("#F2F3F5");
    private static readonly IPen SwipeEdge = new ImmutablePen(Solid("#26FFFFFF"), 1);

    private static readonly IBrush CapFill = new ImmutableRadialGradientBrush(
        [new ImmutableGradientStop(0, Color.Parse("#4A4D55")), new ImmutableGradientStop(0.65, Color.Parse("#1F2126")), new ImmutableGradientStop(1, Color.Parse("#1F2126"))],
        center: new RelativePoint(0.35, 0.25, RelativeUnit.Relative),
        gradientOrigin: new RelativePoint(0.35, 0.25, RelativeUnit.Relative),
        radiusX: new RelativeScalar(0.99, RelativeUnit.Relative),
        radiusY: new RelativeScalar(0.99, RelativeUnit.Relative));

    public static double KeyRadius(double width, double height) => Math.Min(width, height) * KeyRounding;

    public static void DrawBody(DrawingContext context, Rect rect, double scale = 1)
    {
        var radius = Math.Min(BodyRadius * scale, Math.Min(rect.Width, rect.Height) / 4);
        var shadow = new BoxShadows(new BoxShadow { OffsetY = 8 * scale, Blur = 26 * scale, Color = Color.Parse("#66000000") });
        context.DrawRectangle(BodyFill, null, new RoundedRect(rect, radius), shadow);
        context.DrawRectangle(null, new Pen(BodyRim, 1.2 * scale), rect.Deflate(0.6 * scale), radius, radius);
    }

    /// <summary>The screens in the color they have between the keys, with the black glass around them.</summary>
    public static void DrawScreens(DrawingContext context, IEnumerable<Rect> glass, IEnumerable<Rect> screens, IBrush? color, double scale = 1)
    {
        // All the glass first: where two screens are close, one's glass may not lie over the other's screen.
        foreach (var rect in glass)
        {
            context.DrawRectangle(Glass, null, rect.Inflate(GlassMargin * scale), GlassRadius * scale, GlassRadius * scale);
        }

        foreach (var rect in screens)
        {
            context.DrawRectangle(color, null, rect, ScreenRadius * scale, ScreenRadius * scale);
        }
    }

    /// <summary>A round knob: its cap with a mark that shows how far it was turned, in a ring with its light's color when it has one.</summary>
    public static void DrawKnob(DrawingContext context, Rect rect, bool hasLight, Color? light, double degrees)
    {
        var center = rect.Center;
        var radius = Math.Min(rect.Width, rect.Height) / 2;
        var cap = radius;
        if (hasLight)
        {
            var stroke = radius * 0.09;
            if (light is { } color)
            {
                DrawGlow(context, center, radius, color);
            }

            context.DrawEllipse(KnobGap, new Pen(light is { } lit ? new ImmutableSolidColorBrush(lit) : LightOff, stroke), center, radius - (stroke / 2), radius - (stroke / 2));
            cap = radius * 0.8;
        }

        context.DrawEllipse(CapFill, new Pen(KeyRim, Math.Max(0.8, radius * 0.03)), center, cap, cap);
        var angle = (degrees - 90) * Math.PI / 180;
        var direction = new Point(Math.Cos(angle), Math.Sin(angle));
        context.DrawLine(new Pen(Tick, radius * 0.08, lineCap: PenLineCap.Round), center + (direction * (cap * 0.5)), center + (direction * (cap * 0.8)));
    }

    /// <summary>The light around a knob's ring. A gradient rather than a blur: a light effect redraws it many times a second.</summary>
    private static void DrawGlow(DrawingContext context, Point center, double radius, Color color)
    {
        const double reach = 1.32;
        var brush = new ImmutableRadialGradientBrush(
        [
            new ImmutableGradientStop(0, Color.FromArgb(0, color.R, color.G, color.B)),
            new ImmutableGradientStop(0.92 / reach, Color.FromArgb(110, color.R, color.G, color.B)),
            new ImmutableGradientStop(1.12 / reach, Color.FromArgb(38, color.R, color.G, color.B)),
            new ImmutableGradientStop(1, Color.FromArgb(0, color.R, color.G, color.B)),
        ],
        radiusX: RelativeScalar.Middle,
        radiusY: RelativeScalar.Middle);
        context.DrawEllipse(brush, null, center, radius * reach, radius * reach);
    }

    /// <summary>A key or button without a screen.</summary>
    public static void DrawButton(DrawingContext context, Rect rect, bool round, Color? light = null)
    {
        var radius = round ? Math.Min(rect.Width, rect.Height) / 2 : KeyRadius(rect.Width, rect.Height);
        context.DrawRectangle(ButtonFill, null, rect, radius, radius);
        var rim = light is { } color ? new Pen(new ImmutableSolidColorBrush(color), 2) : new Pen(KeyRim, 1);
        context.DrawRectangle(null, rim, rect.Deflate(rim.Thickness / 2), radius, radius);
    }

    /// <summary>A switch that is pushed one way or the other (not a round knob): two marks and what is between them.</summary>
    public static void DrawSwitch(DrawingContext context, Rect rect, Color? light, double degrees)
    {
        DrawButton(context, rect, round: false, light);
        var upright = rect.Height > rect.Width;
        var length = upright ? rect.Height : rect.Width;
        var small = Math.Min(rect.Width, rect.Height);
        var step = Math.Clamp(degrees / DegreesPerStep, -1, 1);
        var along = upright ? new Point(0, -1) : new Point(1, 0);
        var across = upright ? new Point(1, 0) : new Point(0, 1);
        context.DrawEllipse(Text, null, rect.Center + (along * (step * length * 0.08)), small * 0.1, small * 0.1);
        var pen = new Pen(Text, Math.Max(1, small * 0.05), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var side in new[] { -1, 1 })
        {
            var tip = rect.Center + (along * (side * length * 0.38));
            var back = tip - (along * (side * small * 0.12));
            context.DrawLine(pen, back + (across * (small * 0.12)), tip);
            context.DrawLine(pen, tip, back - (across * (small * 0.12)));
        }
    }

    /// <summary>A wheel on the side of the device, seen from the front: ribs that move as it turns.</summary>
    public static void DrawWheel(DrawingContext context, Rect rect, Color? light, double degrees)
    {
        var upright = rect.Height > rect.Width;
        var length = upright ? rect.Height : rect.Width;
        var radius = Math.Min(rect.Width, rect.Height) * 0.28;
        context.DrawRectangle(ButtonFill, null, rect, radius, radius);
        var spacing = length / 11;
        var turned = ((degrees / DegreesPerStep % 3) + 3) % 3 * (spacing / 3);
        var pen = new Pen(WheelRib, Math.Max(1, spacing * 0.3));
        for (var at = turned + (spacing / 2); at < length - 2; at += spacing)
        {
            if (at < 2)
            {
                continue;
            }

            context.DrawLine(
                pen,
                upright ? new Point(rect.X + 2, rect.Y + at) : new Point(rect.X + at, rect.Y + 2),
                upright ? new Point(rect.Right - 2, rect.Y + at) : new Point(rect.X + at, rect.Bottom - 2));
        }

        var rim = light is { } color ? new Pen(new ImmutableSolidColorBrush(color), 2) : new Pen(KeyRim, 1);
        context.DrawRectangle(null, rim, rect.Deflate(rim.Thickness / 2), radius, radius);
    }

    /// <summary>The bar that stands for a swipe over the whole touch strip.</summary>
    public static void DrawSwipe(DrawingContext context, Rect rect) =>
        context.DrawRectangle(null, SwipeEdge, rect.Deflate(0.5), rect.Height / 2, rect.Height / 2);

    private static ImmutableSolidColorBrush Solid(string color) => new(Color.Parse(color));

    private static ImmutableLinearGradientBrush Vertical(params (string Color, double At)[] stops) => new(
        Array.ConvertAll(stops, static stop => new ImmutableGradientStop(stop.At, Color.Parse(stop.Color))),
        startPoint: new RelativePoint(0, 0, RelativeUnit.Relative),
        endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
}
