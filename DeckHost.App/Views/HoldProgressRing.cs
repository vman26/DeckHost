using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeckHost.App.Views;

/// <summary>
/// A rounded border that fills clockwise from the top center as <see cref="Progress"/> goes from 0
/// to 1: shown around a page in the list, New page, a Folder key or the Back button while a drag rests on it.
/// </summary>
public sealed class HoldProgressRing : Control
{
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<HoldProgressRing, double>(nameof(Progress));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<HoldProgressRing, IBrush?>(nameof(Stroke), Brushes.DeepSkyBlue);

    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<HoldProgressRing, IBrush?>(nameof(Track));

    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<HoldProgressRing, double>(nameof(Thickness), 3);

    public static readonly StyledProperty<double> RadiusProperty =
        AvaloniaProperty.Register<HoldProgressRing, double>(nameof(Radius), 8);

    static HoldProgressRing()
    {
        AffectsRender<HoldProgressRing>(ProgressProperty, StrokeProperty, TrackProperty, ThicknessProperty, RadiusProperty);
    }

    /// <summary>How much of the border is drawn, 0–1, clockwise from the top center.</summary>
    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>The faint full border under the fill (none when null).</summary>
    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public double Thickness
    {
        get => GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public double Radius
    {
        get => GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var thickness = Thickness;
        var rect = new Rect(Bounds.Size).Deflate(thickness / 2);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var radius = Math.Min(Radius, Math.Min(rect.Width, rect.Height) / 2);
        var (geometry, length) = BorderPath(rect, radius);
        if (Track is { } track)
        {
            context.DrawGeometry(null, new Pen(track, thickness), geometry);
        }

        var progress = Math.Clamp(Progress, 0, 1);
        if (progress <= 0 || Stroke is not { } stroke)
        {
            return;
        }

        // A dash as long as the progress, then a gap as long as the whole border (dashes count in thicknesses).
        var pen = progress >= 1
            ? new Pen(stroke, thickness)
            : new Pen(stroke, thickness, new DashStyle([progress * length / thickness, length / thickness + 1], 0), PenLineCap.Flat);
        context.DrawGeometry(null, pen, geometry);
    }

    /// <summary>The rounded rectangle as one path starting at the top center and going clockwise, with its length.</summary>
    internal static (Geometry Geometry, double Length) BorderPath(Rect rect, double radius)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            var arc = new Size(radius, radius);
            path.BeginFigure(new Point(rect.Center.X, rect.Top), false);
            path.LineTo(new Point(rect.Right - radius, rect.Top));
            path.ArcTo(new Point(rect.Right, rect.Top + radius), arc, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(rect.Right, rect.Bottom - radius));
            path.ArcTo(new Point(rect.Right - radius, rect.Bottom), arc, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(rect.Left + radius, rect.Bottom));
            path.ArcTo(new Point(rect.Left, rect.Bottom - radius), arc, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(rect.Left, rect.Top + radius));
            path.ArcTo(new Point(rect.Left + radius, rect.Top), arc, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Point(rect.Center.X, rect.Top));
            path.EndFigure(false);
        }

        var length = 2 * (rect.Width + rect.Height - 4 * radius) + 2 * Math.PI * radius;
        return (geometry, length);
    }
}
