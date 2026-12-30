using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>
/// What a guide draws over the real thing: everything dims except the parts it is about, which work as always (the dim
/// has holes there, so clicks get through), and its card stands next to the first part or over the bottom of it.
/// Used by the welcome guide and the workflow editor's.
/// </summary>
public sealed class GuideOverlay : Panel
{
    private const double Gap = 14;
    private const double Corner = 12;

    private readonly Path _dim = new();
    private readonly Path _outline = new() { IsHitTestVisible = false, StrokeThickness = 2 };
    private IReadOnlyList<Rect> _parts = [];
    private Rect _area;

    public GuideOverlay()
    {
        _dim[!Shape.FillProperty] = new DynamicResourceExtension("C.99000000");
        _outline[!Shape.StrokeProperty] = new DynamicResourceExtension("C.3B82F6");
        Children.Add(_dim);
        Children.Add(_outline);
        Children.Add(new Canvas { Children = { CardHost } });
        IsVisible = false;
    }

    /// <summary>The room around a part; 0 where parts touch each other, or the strip they share would be dim.</summary>
    public double Room { get; set; } = 4;

    /// <summary>Where the card is.</summary>
    public ContentControl CardHost { get; } = new();

    /// <summary>The guide's card, or null when there is no guide.</summary>
    public Control? Card
    {
        get => CardHost.Content as Control;
        set
        {
            CardHost.Content = value;
            _parts = [];
        }
    }

    /// <summary>
    /// Lights up the parts (several controls that belong together are one) and places the card. Cheap when nothing moved,
    /// so it can follow every layout: parts change size by themselves.
    /// </summary>
    /// <param name="parts">The parts; the card goes with the first.</param>
    /// <param name="overFirst">Whether the card stands over the bottom of the first part (a large one) instead of next to it.</param>
    public void Light(IEnumerable<Control[]> parts, bool overFirst)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (!IsVisible || Card is not { } card)
        {
            return;
        }

        var area = new Rect(Bounds.Size);
        var lit = parts.Select(part => part.Select(control => PlaceOf(control, area)).Aggregate(static (all, next) => all.Union(next)))
            .Where(static part => part is { Width: > 0, Height: > 0 })
            .ToList();
        if (lit.Count == 0)
        {
            return;
        }

        if (area != _area || !lit.SequenceEqual(_parts))
        {
            _area = area;
            _parts = lit;
            _dim.Data = Outline(lit.Prepend(area));
            _outline.Data = Outline(lit);
        }

        card.MaxHeight = Math.Max(0, area.Height - 2 * Gap);
        var place = overFirst
            ? GuidePlacement.OverTheBottomOf(lit[0], card.Bounds.Size, area.Size, Gap)
            : GuidePlacement.Beside(lit[0], card.Bounds.Size, area.Size, Gap);
        if (place != new Point(Canvas.GetLeft(CardHost), Canvas.GetTop(CardHost)))
        {
            Canvas.SetLeft(CardHost, place.X);
            Canvas.SetTop(CardHost, place.Y);
        }
    }

    /// <summary>Where a part is, with some room around it. A Viewbox draws its child in another scale.</summary>
    private Rect PlaceOf(Control part, Rect area) =>
        part.TransformToVisual(this) is { } toHere
            ? new Rect(part.Bounds.Size).TransformToAABB(toHere).Inflate(Room).Intersect(area)
            : default;

    /// <summary>The rectangles as one shape: where a second one lies in the first there is a hole.</summary>
    private static GeometryGroup Outline(IEnumerable<Rect> parts)
    {
        var shape = new GeometryGroup { FillRule = FillRule.EvenOdd };
        foreach (var part in parts)
        {
            shape.Children.Add(new RectangleGeometry(part, Corner, Corner));
        }

        return shape;
    }
}
