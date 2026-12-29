using DeckHost.Contracts;
using DeckHost.Contracts.Models;
using DeckHost.Core.Rendering;
using SkiaSharp;

namespace DeckHost.Core.StreamDeck;

/// <summary>What DeckHost puts in a layout next to what the plugin sent.</summary>
/// <param name="Title">The text of the <c>title</c> item (the user's own, the plugin's or the action's name).</param>
/// <param name="Icon">Picture for an <c>icon</c> item the plugin sent none for: the action's image.</param>
/// <param name="Background">The manifest's picture behind the layout.</param>
/// <param name="HasOwnImage">The user picked an image (already drawn behind the action): the plugin's icon and full-size picture make way.</param>
internal sealed record DialContent(string? Title, byte[]? Icon = null, byte[]? Background = null, bool HasOwnImage = false);

/// <summary>
/// Draws a dial action's layout: at its own size on a Stream Deck + touch strip, scaled to fit on
/// another touch zone, and as one line in a knob's strip on a zone that has its own action.
/// </summary>
internal static class DialRenderer
{
    private const string TitleKey = "title";
    private const string IconKey = "icon";
    private const string ValueKey = "value";

    /// <summary>Displays less wide than this (width / height) are keys, where a layout made for a strip gets tiny.</summary>
    private const double KeyAspect = 1.3;

    /// <summary>A pixmap that covers this part of the layout is a drawn strip, on black where it shows nothing.</summary>
    private const float CanvasShare = 0.5f;

    private static readonly SKColor Shadow = new(0, 0, 0, 0x99);
    private static readonly DialBrush DefaultBarBackground = DialBrush.Solid(new SKColor(0xFF808080));
    private static readonly DialBrush DefaultBarFill = DialBrush.Solid(SKColors.White);

    public static void Draw(SkiaRenderContext context, DialScene scene, DialContent content)
    {
        var value = scene.Items.FirstOrDefault(static item => item is { Key: ValueKey, Type: DialItemTypes.Text });
        if (context.IsCompact && DrawLine(context, scene, content))
        {
            return;
        }

        if (!context.IsCompact && value is not null && context.Width < context.Height * KeyAspect)
        {
            // A dial's reading on a key: DeckHost's own arrangement for keys is readable there.
            var level = scene.Items.FirstOrDefault(static item => item.Level is not null && item.Enabled)?.Level;
            context.DrawReading(content.Title ?? string.Empty, value.Enabled ? value.Value ?? string.Empty : string.Empty, level);
            return;
        }

        var canvas = context.Canvas;
        if (content is { Background: { } background, HasOwnImage: false } && !context.IsCompact)
        {
            context.DrawEncodedImage(background);
        }

        var target = SkiaRenderContext.FitImage(scene.Layout.Size.Width, scene.Layout.Size.Height, context.Width, context.Height, context.ImageFit ?? ImageFits.Fit);
        canvas.Save();
        try
        {
            canvas.Translate(target.Left, target.Top);
            canvas.Scale(target.Width / scene.Layout.Size.Width, target.Height / scene.Layout.Size.Height);
            foreach (var item in scene.Items.Where(static item => item is { Enabled: true, Opacity: > 0 }))
            {
                DrawItem(context, scene, item, content);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private static void DrawItem(SkiaRenderContext context, DialScene scene, DialItem item, DialContent content)
    {
        var canvas = context.Canvas;
        canvas.Save();
        canvas.ClipRect(item.Rect);
        using var layer = item.Opacity < 1f ? new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(item.Opacity * 255)) } : null;
        if (layer is not null)
        {
            canvas.SaveLayer(item.Rect, layer);
        }

        if (item.Background is { } background)
        {
            Fill(canvas, item.Rect, background, item.Rect, static (target, rect, paint) => target.DrawRect(rect, paint));
        }

        switch (item.Type)
        {
            case DialItemTypes.Text:
                DrawText(context, item, item.Key == TitleKey ? content.Title : item.Value);
                break;
            case DialItemTypes.Pixmap:
                DrawPixmap(context, scene, item, content);
                break;
            case DialItemTypes.Bar when item.Level is { } level:
                DrawBar(canvas, item, item.Rect, level);
                break;
            case DialItemTypes.GradientBar when item.Level is { } position:
                DrawGradientBar(canvas, item, position);
                break;
        }

        // Also ends the opacity layer.
        canvas.RestoreToCount(canvas.SaveCount - (layer is null ? 1 : 2));
    }

    // ---------------------------------------------------------------- text

    private static void DrawText(SkiaRenderContext context, DialItem item, string? text)
    {
        context.NoteText(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // The title is the user's (Customize → Text style). Other texts only take the color where the
        // plugin has none, and the font.
        var style = context.TextStyle;
        var isTitle = item.Key == TitleKey;
        var userColor = SKColor.TryParse(style?.Color?.Trim() ?? string.Empty, out var parsed) ? parsed : (SKColor?)null;
        var color = (isTitle ? userColor ?? item.Color : item.Color ?? userColor) ?? SKColors.White;
        var weight = isTitle && style?.Bold == true ? Math.Max(700, item.FontWeight) : item.FontWeight;
        var size = isTitle && style?.Size is { } own ? (float)own / Math.Max(0.1f, context.Canvas.TotalMatrix.ScaleY) : item.FontSize;
        var alignment = isTitle && style?.Horizontal is { } horizontal
            ? horizontal switch
            {
                TextHorizontalAlignment.Left => SKTextAlign.Left,
                TextHorizontalAlignment.Right => SKTextAlign.Right,
                _ => SKTextAlign.Center,
            }
            : item.Alignment;
        var font = context.Resources.GetFont(size, style?.FontFamily, weight, isTitle && style?.Italic == true);
        var paint = context.Resources.TextPaint;

        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var metrics = font.Metrics;
        var block = ((lines.Length - 1) * font.Spacing) + metrics.Descent - metrics.Ascent;
        var baseline = item.Rect.MidY - (block / 2) - metrics.Ascent;
        var fades = false;
        if (item.Overflow == DialTextOverflow.Fade && lines.Any(line => font.MeasureText(line, paint) > item.Rect.Width))
        {
            fades = true;
            context.Canvas.SaveLayer(item.Rect, null);
        }

        foreach (var full in lines)
        {
            var line = item.Overflow == DialTextOverflow.Ellipsis ? Shorten(full, font, paint, item.Rect.Width) : full;
            var width = font.MeasureText(line, paint);
            // Too long: its beginning is what is read.
            var x = width > item.Rect.Width || alignment == SKTextAlign.Left ? item.Rect.Left :
                alignment == SKTextAlign.Right ? item.Rect.Right - width : item.Rect.MidX - (width / 2);
            paint.Color = Shadow.WithAlpha((byte)(Shadow.Alpha * color.Alpha / 255));
            context.Canvas.DrawText(line, x + 1, baseline + 1, SKTextAlign.Left, font, paint);
            paint.Color = color;
            context.Canvas.DrawText(line, x, baseline, SKTextAlign.Left, font, paint);
            baseline += font.Spacing;
        }

        if (fades)
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(item.Rect.Right - (item.Rect.Width * 0.2f), 0), new SKPoint(item.Rect.Right, 0), [SKColors.White, SKColors.Transparent], SKShaderTileMode.Clamp);
            using var mask = new SKPaint { Shader = shader, BlendMode = SKBlendMode.DstIn };
            context.Canvas.DrawRect(item.Rect, mask);
            context.Canvas.Restore();
        }
    }

    private static string Shorten(string line, SKFont font, SKPaint paint, float width)
    {
        const string Ellipsis = "…";
        if (font.MeasureText(line, paint) <= width)
        {
            return line;
        }

        var length = line.Length - 1;
        while (length > 0 && font.MeasureText(line[..length].TrimEnd() + Ellipsis, paint) > width)
        {
            length--;
        }

        // Not half of an emoji.
        if (length > 0 && char.IsHighSurrogate(line[length - 1]))
        {
            length--;
        }

        return line[..length].TrimEnd() + Ellipsis;
    }

    // ---------------------------------------------------------------- pictures

    private static bool IsCanvas(DialScene scene, DialItem item) =>
        item.Rect.Width * item.Rect.Height >= scene.Layout.Size.Width * scene.Layout.Size.Height * CanvasShare;

    private static byte[]? PictureOf(DialScene scene, DialItem item, DialContent content) =>
        content.HasOwnImage && (item.Key == IconKey || IsCanvas(scene, item)) ? null :
        item.Picture ?? (item.Key == IconKey ? content.Icon : null);

    private static void DrawPixmap(SkiaRenderContext context, DialScene scene, DialItem item, DialContent content)
    {
        if (PictureOf(scene, item, content) is not { } picture)
        {
            return;
        }

        // A picture of the whole strip is drawn for a black display, like a key's.
        if (IsCanvas(scene, item))
        {
            if (context.Resources.GetEdgeClearedImage(picture) is { } cleared)
            {
                DrawFitted(context, cleared, item.Rect);
            }

            return;
        }

        using var image = SKImage.FromEncodedData(picture);
        if (image is not null)
        {
            DrawFitted(context, image, item.Rect);
        }
    }

    private static void DrawFitted(SkiaRenderContext context, SKImage image, SKRect rect)
    {
        var target = SkiaRenderContext.FitImage(image.Width, image.Height, (int)rect.Width, (int)rect.Height, ImageFits.Fit);
        target.Offset(rect.Left, rect.Top);
        context.Canvas.DrawImage(image, target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), context.Resources.ImagePaint);
    }

    // ---------------------------------------------------------------- bars

    /// <summary>A bar over <paramref name="rect"/>, filled up to <paramref name="level"/> (or from the middle to it).</summary>
    private static void DrawBar(SKCanvas canvas, DialItem item, SKRect rect, double level)
    {
        // Room for the antialiased edge, as Stream Deck leaves around a bar without a border.
        var bar = SKRect.Inflate(rect, -Math.Max(1f, item.BorderWidth / 2), -Math.Max(1.5f, item.BorderWidth / 2));
        if (bar.Width <= 0 || bar.Height <= 0)
        {
            return;
        }

        using var shape = ShapeOf(item.Shape, bar);
        FillPath(canvas, shape, item.BarBackground ?? DefaultBarBackground, bar);

        var x = bar.Left + (bar.Width * (float)level);
        var fromMiddle = item.Shape is DialBarShape.DoubleRectangle or DialBarShape.DoubleTrapezoid;
        var filled = fromMiddle
            ? new SKRect(Math.Min(x, bar.MidX), bar.Top, Math.Max(x, bar.MidX), bar.Bottom)
            : new SKRect(bar.Left, bar.Top, x, bar.Bottom);
        if (filled.Width > 0)
        {
            canvas.Save();
            if (item.Shape == DialBarShape.Groove)
            {
                // The filled part has round ends too.
                canvas.ClipPath(shape, antialias: true);
                using var round = ShapeOf(DialBarShape.Groove, new SKRect(filled.Left, filled.Top, Math.Max(filled.Right, filled.Left + bar.Height), filled.Bottom));
                FillPath(canvas, round, item.BarFill ?? DefaultBarFill, bar);
            }
            else
            {
                canvas.ClipRect(filled);
                FillPath(canvas, shape, item.BarFill ?? DefaultBarFill, bar);
            }

            canvas.Restore();
        }

        if (item.BorderWidth > 0)
        {
            using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = item.BorderWidth, Color = item.BarBorder ?? SKColors.White };
            canvas.DrawPath(shape, border);
        }
    }

    /// <summary>A bar in its background (usually a gradient) with a triangle under it at the level.</summary>
    private static void DrawGradientBar(SKCanvas canvas, DialItem item, double level)
    {
        var rect = item.Rect;
        var barHeight = Math.Max(4f, rect.Height - item.MarkerHeight + 3f);
        DrawBar(canvas, item with { BarFill = DialBrush.Solid(SKColors.Transparent) }, SKRect.Create(rect.Left, rect.Top, rect.Width, Math.Min(barHeight, rect.Height)), 0);

        var height = Math.Min(item.MarkerHeight, rect.Height - 1);
        if (height <= 0)
        {
            return;
        }

        var half = height * 0.7f;
        var x = Math.Clamp(rect.Left + (rect.Width * (float)level), rect.Left + half, Math.Max(rect.Left + half, rect.Right - half));
        using var builder = new SKPathBuilder();
        builder.MoveTo(x, rect.Bottom - 1 - height);
        builder.LineTo(x + half, rect.Bottom - 1);
        builder.LineTo(x - half, rect.Bottom - 1);
        builder.Close();
        using var marker = builder.Detach();
        FillPath(canvas, marker, item.BarFill ?? DefaultBarFill, rect);
        using var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = Shadow };
        canvas.DrawPath(marker, outline);
    }

    private static SKPath ShapeOf(DialBarShape shape, SKRect bar)
    {
        using var builder = new SKPathBuilder();
        switch (shape)
        {
            case DialBarShape.Groove:
                builder.AddRoundRect(new SKRoundRect(bar, bar.Height / 2));
                break;
            case DialBarShape.Trapezoid:
                builder.AddPoly([new SKPoint(bar.Left, bar.Bottom - (bar.Height * 0.25f)), new SKPoint(bar.Right, bar.Top), new SKPoint(bar.Right, bar.Bottom), new SKPoint(bar.Left, bar.Bottom)], close: true);
                break;
            case DialBarShape.DoubleTrapezoid:
                builder.AddPoly([new SKPoint(bar.Left, bar.Top), new SKPoint(bar.MidX, bar.Bottom - (bar.Height * 0.25f)), new SKPoint(bar.Right, bar.Top), new SKPoint(bar.Right, bar.Bottom), new SKPoint(bar.Left, bar.Bottom)], close: true);
                break;
            default:
                builder.AddRect(bar);
                break;
        }

        return builder.Detach();
    }

    private static void FillPath(SKCanvas canvas, SKPath path, DialBrush brush, SKRect across) =>
        Fill(canvas, path, brush, across, static (target, shape, paint) => target.DrawPath(shape, paint));

    /// <summary>Fills a shape; a gradient runs from the left to the right edge of <paramref name="across"/>.</summary>
    private static void Fill<T>(SKCanvas canvas, T shape, DialBrush brush, SKRect across, Action<SKCanvas, T, SKPaint> draw)
    {
        using var shader = brush.Colors.Length > 1
            ? SKShader.CreateLinearGradient(new SKPoint(across.Left, 0), new SKPoint(across.Right, 0), brush.Colors, brush.Positions, SKShaderTileMode.Clamp)
            : null;
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = shader is null ? brush.Colors[0] : SKColors.White, Shader = shader };
        draw(canvas, shape, paint);
    }

    // ---------------------------------------------------------------- one line

    /// <summary>
    /// The layout as one line: its icon, title and texts, and its bar thin along the bottom. False when
    /// it has no text of its own but a picture (a plugin that draws its whole strip): that is drawn small instead.
    /// </summary>
    private static bool DrawLine(SkiaRenderContext context, DialScene scene, DialContent content)
    {
        var visible = scene.Items.Where(static item => item is { Enabled: true, Opacity: > 0 }).ToList();
        var texts = visible
            .Where(static item => item.Type == DialItemTypes.Text && item.Key != TitleKey && !string.IsNullOrWhiteSpace(item.Value))
            .OrderBy(static item => item.Rect.Top).ThenBy(static item => item.Rect.Left)
            .Select(static item => item.Value!)
            .ToList();
        var hasTitle = visible.Exists(static item => item is { Key: TitleKey, Type: DialItemTypes.Text });
        var bar = visible.Find(static item => item.Level is not null);
        if (texts.Count == 0 && bar is null && visible.Exists(item => item is { Type: DialItemTypes.Pixmap, Picture: not null } && item.Key != IconKey))
        {
            return false;
        }

        // The user's text shows also when the layout has no title.
        if (hasTitle || texts.Count == 0)
        {
            texts.Insert(0, content.Title ?? string.Empty);
        }

        var icon = visible.Where(item => item.Type == DialItemTypes.Pixmap && !IsCanvas(scene, item)).Select(item => PictureOf(scene, item, content)).FirstOrDefault(static picture => picture is not null);
        var barHeight = bar is null ? 0 : Math.Max(3, (int)Math.Round(context.Height * 0.12));
        var pad = Math.Max(3, (int)Math.Round(context.Height * 0.12));
        var lineHeight = context.Height - (bar is null ? 0 : barHeight + pad);
        var left = 0;
        if (icon is not null)
        {
            using var image = SKImage.FromEncodedData(icon);
            if (image is not null)
            {
                var side = lineHeight - (pad / 2);
                DrawFitted(context, image, SKRect.Create(pad, (lineHeight - side) / 2f + 1, side, side));
                left = side + pad;
            }
        }

        var text = string.Join(' ', texts.Where(static part => !string.IsNullOrWhiteSpace(part)));
        context.NoteText(text);
        context.DrawRegion(left, 0, context.Width - left, lineHeight, context.ControlId, context.Settings, compact: true, region =>
        {
            region.TextStyle = context.TextStyle;
            region.DrawLabel(text, TextVerticalAlignment.Middle, Math.Max(10f, context.Height * 0.46f));
        });

        if (bar is { Level: { } level })
        {
            var rect = SKRect.Create(pad, context.Height - barHeight - (pad / 2), context.Width - (2 * pad), barHeight);
            var thin = bar with { Rect = rect, BorderWidth = 0, MarkerHeight = barHeight };
            if (bar.Type == DialItemTypes.GradientBar)
            {
                DrawBar(context.Canvas, thin with { BarFill = DialBrush.Solid(SKColors.Transparent) }, SKRect.Inflate(rect, 1, 1.5f), 0);
                var x = rect.Left + (rect.Width * (float)level);
                context.FillRoundedRect(Math.Clamp(x - 2, rect.Left, rect.Right - 4), rect.Top - 2, 4, barHeight + 3, 2, 0xFFFFFFFF);
            }
            else
            {
                DrawBar(context.Canvas, thin, SKRect.Inflate(rect, 1, 1.5f), level);
            }
        }

        return true;
    }
}
