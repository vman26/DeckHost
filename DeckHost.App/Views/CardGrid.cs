using Avalonia;
using Avalonia.Controls;
using System;

namespace DeckHost.App.Views;

/// <summary>Cards of the same width in as many columns as fit; the cards of a row are as high as its highest one.</summary>
public sealed class CardGrid : Panel
{
    /// <summary>A card is at least this wide (or as wide as the page, when that is narrower).</summary>
    public double MinCardWidth { get; set; } = 300;

    public double Spacing { get; set; } = 12;

    internal static int ColumnsFor(double width, double minCardWidth, double spacing) =>
        double.IsFinite(width) ? Math.Max(1, (int)((width + spacing) / (minCardWidth + spacing))) : 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : MinCardWidth;
        return new Size(width, Lay(width, arrange: false));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Lay(finalSize.Width, arrange: true);
        return finalSize;
    }

    private double Lay(double width, bool arrange)
    {
        var columns = ColumnsFor(width, MinCardWidth, Spacing);
        var cardWidth = Math.Max(0, (width - ((columns - 1) * Spacing)) / columns);
        var y = 0d;
        for (var first = 0; first < Children.Count; first += columns)
        {
            var last = Math.Min(first + columns, Children.Count);
            var height = 0d;
            for (var index = first; index < last; index++)
            {
                if (!arrange)
                {
                    Children[index].Measure(new Size(cardWidth, double.PositiveInfinity));
                }

                height = Math.Max(height, Children[index].DesiredSize.Height);
            }

            for (var index = first; arrange && index < last; index++)
            {
                Children[index].Arrange(new Rect((index - first) * (cardWidth + Spacing), y, cardWidth, height));
            }

            y += height + Spacing;
        }

        return Math.Max(0, y - Spacing);
    }
}
