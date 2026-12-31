using System;
using Avalonia;

namespace DeckHost.App.ViewModels;

/// <summary>Where the welcome guide's card goes (pure), always inside the window.</summary>
internal static class GuidePlacement
{
    /// <summary>Next to what it explains: left of something in the right half, else right of it.</summary>
    public static Point Beside(Rect target, Size card, Size area, double gap)
    {
        var left = target.X - gap - card.Width;
        var right = target.Right + gap;
        var fitsLeft = left >= gap;
        var fitsRight = right + card.Width + gap <= area.Width;

        // Where it fits on neither side it lies over the part, on the side where it covers least of it.
        var goesLeft = target.Center.X > area.Width / 2 ? fitsLeft : !fitsRight && (fitsLeft || target.X > area.Width - target.Right);
        return Inside(new Point(goesLeft ? left : right, target.Y), card, area, gap);
    }

    /// <summary>Over the bottom of a large part, in the middle: the device, with its keys free.</summary>
    public static Point OverTheBottomOf(Rect target, Size card, Size area, double gap) =>
        Inside(new Point(target.Center.X - card.Width / 2, target.Bottom - gap - card.Height), card, area, gap);

    private static Point Inside(Point place, Size card, Size area, double gap) => new(
        Math.Clamp(place.X, gap, Math.Max(gap, area.Width - card.Width - gap)),
        Math.Clamp(place.Y, gap, Math.Max(gap, area.Height - card.Height - gap)));
}
