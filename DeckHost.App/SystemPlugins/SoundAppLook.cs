using DeckHost.Contracts;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DeckHost.App.SystemPlugins;

/// <summary>What a key with a sound app shows of its app (<see cref="SoundAppLook.Draw"/>).</summary>
/// <param name="Icon">The app's icon, null when it has none.</param>
/// <param name="Level">0 to 1; null while the app has no sound.</param>
/// <param name="IsOwnText">The name is the control's own text, which stays one line: the host adds that text itself when it isn't drawn whole.</param>
internal sealed record SoundAppPicture(string Name, string? Icon, double? Level, bool Muted = false, bool Picked = false, bool IsOwnText = false);

/// <summary>
/// Draws an app on a key with a sound app from the parts the user turned on (<see cref="SoundAppParts"/>):
/// its icon, name, a volume bar, a border that fills clockwise around the key, and the percentage.
/// The icon, or else the name, takes all the room the other parts leave.
/// </summary>
internal static class SoundAppLook
{
    private const uint LevelColor = 0xFF38BDF8;
    private const uint MutedColor = 0xFF64748B;
    private const uint TrackColor = 0x33FFFFFF;
    private const uint PickedTint = 0x4D38BDF8;
    private const uint PlateColor = 0xB3000000;
    private const uint TextColor = 0xFFFFFFFF;

    /// <summary>Steps of one rounded corner: smooth at the size of a key.</summary>
    private const int CornerSteps = 8;

    // Shares of the key's shorter side.
    private const double Line = 0.06;
    private const double Corner = 0.16;
    private const double Gap = 0.04;
    private const double Side = 0.08;
    private const double BarHeight = 0.08;
    private const double SmallText = 0.18;
    private const double LargeText = 0.24;

    private const double LineSpacing = 1.15;

    /// <summary>A character's average width, as a share of the text size.</summary>
    private const double CharacterWidth = 0.58;

    public static void Draw(IRenderContext context, SoundAppParts parts, SoundAppPicture app)
    {
        var size = Math.Min(context.Width, context.Height);
        var gap = size * Gap;
        var level = app.Level ?? 0;
        var levelColor = app.Muted ? MutedColor : LevelColor;
        var textColor = context.TextColorOr(TextColor);
        var middle = context.Width / 2d;

        if (app.Picked)
        {
            context.FillRoundedRect(0, 0, context.Width, context.Height, parts.Border ? size * Corner : 0, PickedTint);
        }

        var edge = size * Side;
        if (parts.Border)
        {
            DrawRing(context, gap / 2, size * Line, size * Corner, 1, TrackColor);
            DrawRing(context, gap / 2, size * Line, size * Corner, level, levelColor);
            edge = (gap / 2) + (size * Line) + gap;
        }
        else if (app.Picked)
        {
            DrawRing(context, 0, gap, 0, 1, LevelColor);
        }

        // From the bottom up; what is left is for the icon.
        var bottom = context.Height - edge;
        if (parts.Bar)
        {
            // Clear of the border's round corners.
            var left = parts.Border ? edge + gap : edge;
            var height = size * BarHeight;
            var width = context.Width - (2 * left);
            bottom -= height;
            context.FillRoundedRect(left, bottom, width, height, height / 2, TrackColor);
            if (level > 0)
            {
                context.FillRoundedRect(left, bottom, Math.Max(height, width * Math.Min(1, level)), height, height / 2, levelColor);
            }

            bottom -= gap;
        }

        // Muted and silent are always said: no other part tells them apart from a low volume.
        var reading = app.Level is null ? T("Silent") : app.Muted ? T("Muted") : parts.Percentage ? level.ToString("P0", CultureInfo.CurrentCulture) : string.Empty;

        // Something has to say which app it is.
        var icon = parts.Icon ? app.Icon : null;
        var onIcon = parts.PercentageOnIcon && icon is not null;
        if (!onIcon)
        {
            AddLine(reading);
        }

        if (icon is null)
        {
            IReadOnlyList<string> lines = app.IsOwnText ? [app.Name] : SplitName(app.Name);
            var room = (bottom - edge) / (lines.Count * LineSpacing);
            var lineHeight = lines.Min(line => FittedSize(line, Math.Min(size * LargeText, room)));
            for (var i = 0; i < lines.Count; i++)
            {
                var offset = (i - ((lines.Count - 1) / 2d)) * lineHeight * LineSpacing;
                context.DrawCenteredText(lines[i], middle, ((edge + bottom) / 2) + offset, (float)lineHeight, textColor);
            }

            return;
        }

        if (parts.Name)
        {
            AddLine(app.Name);
        }

        var iconSize = Math.Min(bottom - edge, context.Width - (2 * edge));
        var iconMiddle = (edge + bottom) / 2;
        context.DrawIcon(icon, middle, iconMiddle, iconSize, textColor);
        if (onIcon && reading.Length > 0)
        {
            // On a dark plate: an icon can have any color.
            var height = FittedSize(reading, size * SmallText);
            var plateHeight = height * 1.35;
            var plateWidth = Math.Min(context.Width - (2 * edge), (reading.Length * CharacterWidth * height) + height);
            var plateMiddle = iconMiddle + (iconSize / 2) - (plateHeight / 2) - (gap / 2);
            context.FillRoundedRect(middle - (plateWidth / 2), plateMiddle - (plateHeight / 2), plateWidth, plateHeight, plateHeight / 2, PlateColor);
            context.DrawCenteredText(reading, middle, plateMiddle, (float)height, textColor);
        }

        void AddLine(string text)
        {
            if (text.Length > 0)
            {
                var height = size * SmallText;
                context.DrawCenteredText(text, middle, bottom - (height / 2), (float)FittedSize(text, height), textColor);
                bottom -= height + (gap / 2);
            }
        }

        // The text methods only keep text on the key, not inside its border.
        double FittedSize(string text, double wanted) => Math.Min(wanted, (context.Width - (2 * edge)) / (text.Length * CharacterWidth));
    }

    /// <summary>A name of more words on two lines, split where they are most alike in length (pure).</summary>
    internal static IReadOnlyList<string> SplitName(string name)
    {
        var split = Enumerable.Range(0, name.Length).Where(i => name[i] == ' ').OrderBy(i => Math.Abs(name.Length - 1 - (2 * i))).FirstOrDefault(-1);
        return split <= 0 ? [name] : [name[..split].Trim(), name[split..].Trim()];
    }

    private static void DrawRing(IRenderContext context, double inset, double thickness, double radius, double share, uint color)
    {
        // Whole percents: the renderer keeps every path it has drawn.
        var percent = (int)Math.Round(Math.Clamp(share, 0, 1) * 100);
        if (percent > 0)
        {
            context.DrawIcon(RingPath(context.Width, context.Height, inset, thickness, radius, percent),
                context.Width / 2d, context.Height / 2d, Math.Max(context.Width, context.Height), color);
        }
    }

    /// <summary>
    /// The first <paramref name="percent"/> of a border around a key, clockwise from the middle of
    /// the top, as the filled path <see cref="IRenderContext.DrawIcon"/> takes (pure).
    /// </summary>
    internal static string RingPath(int width, int height, double inset, double thickness, double radius, int percent)
    {
        var outer = Outline(width, height, inset, radius);
        var inner = Outline(width, height, inset + thickness, Math.Max(0, radius - thickness));

        // Both outlines have the same points, so a share along one is the same place on the other.
        var length = 0d;
        for (var i = 1; i < outer.Count; i++)
        {
            length += Distance(outer[i - 1], outer[i]);
        }

        var left = length * percent / 100;
        var kept = 1;
        for (; kept < outer.Count && percent < 100; kept++)
        {
            var step = Distance(outer[kept - 1], outer[kept]);
            if (step >= left)
            {
                var share = step == 0 ? 0 : left / step;
                outer[kept] = Between(outer[kept - 1], outer[kept], share);
                inner[kept] = Between(inner[kept - 1], inner[kept], share);
                outer.RemoveRange(kept + 1, outer.Count - kept - 1);
                inner.RemoveRange(kept + 1, inner.Count - kept - 1);
                break;
            }

            left -= step;
        }

        inner.Reverse();

        // From pixels to the icon grid, which covers a square around the middle of the key.
        const double Grid = 24;
        var square = Math.Max(width, height);
        var path = new StringBuilder();
        Append(outer, percent == 100 ? "Z" : string.Empty, 'M');
        Append(inner, "Z", percent == 100 ? 'M' : 'L');
        return path.ToString();

        void Append(List<(double X, double Y)> points, string end, char first)
        {
            foreach (var (x, y) in points)
            {
                path.Append(CultureInfo.InvariantCulture, $"{first}{(x - ((width - square) / 2d)) * Grid / square:0.###} {(y - ((height - square) / 2d)) * Grid / square:0.###}");
                first = 'L';
            }

            path.Append(end);
        }
    }

    /// <summary>A rounded rectangle as points, clockwise from the middle of the top and back to it.</summary>
    private static List<(double X, double Y)> Outline(int width, int height, double inset, double radius)
    {
        var points = new List<(double X, double Y)> { (width / 2d, inset) };
        (double X, double Y)[] corners =
        [
            (width - inset - radius, inset + radius),
            (width - inset - radius, height - inset - radius),
            (inset + radius, height - inset - radius),
            (inset + radius, inset + radius),
        ];
        for (var corner = 0; corner < corners.Length; corner++)
        {
            for (var step = 0; step <= CornerSteps; step++)
            {
                // From straight up at the top right corner, a quarter turn per corner.
                var angle = (corner + ((double)step / CornerSteps) - 1) * Math.PI / 2;
                points.Add((corners[corner].X + (radius * Math.Cos(angle)), corners[corner].Y + (radius * Math.Sin(angle))));
            }
        }

        points.Add(points[0]);
        return points;
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static (double X, double Y) Between((double X, double Y) a, (double X, double Y) b, double share) =>
        (a.X + ((b.X - a.X) * share), a.Y + ((b.Y - a.Y) * share));
}
