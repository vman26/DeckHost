using DeckHost.Contracts;
using DeckHost.Contracts.Interfaces;

namespace DeckHost.Core.Rendering;

/// <summary>What DeckHost draws over a key whose plugin can't show it yet, or no longer runs.</summary>
internal static class KeyStatus
{
    internal const uint Dim = 0x99000000u;
    internal const uint LoadingDot = 0xE6FFFFFFu;
    internal const uint PressWaitingDot = 0xFF3B82F6u;
    internal const uint StoppedMark = 0xFFDC2626u;

    /// <summary>
    /// A key the plugin hasn't set up yet, or one whose press waits for the keys before it, is
    /// dimmed with three dots: Audio Mixer takes seconds for a folder of keys, and a key that looked
    /// ready but did nothing felt broken. The dots of a waiting press are blue: it was seen.
    /// </summary>
    public static void DrawLoading(IRenderContext context, bool pressWaiting = false)
    {
        context.FillRoundedRect(0, 0, context.Width, context.Height, 0, Dim);
        var dot = Math.Max(3d, Math.Min(context.Width, context.Height) * 0.08);
        var gap = dot * 0.9;
        var left = (context.Width - (dot * 3) - (gap * 2)) / 2;
        var top = (context.Height - dot) / 2;
        for (var index = 0; index < 3; index++)
        {
            context.FillRoundedRect(left + (index * (dot + gap)), top, dot, dot, dot / 2, pressWaiting ? PressWaitingDot : LoadingDot);
        }
    }

    /// <summary>
    /// The plugin crashed and DeckHost stopped restarting it: the key is dimmed with a red mark in the
    /// middle, so a key that does nothing also looks like it.
    /// </summary>
    public static void DrawStopped(IRenderContext context)
    {
        context.FillRoundedRect(0, 0, context.Width, context.Height, 0, Dim);
        var mark = Math.Min(context.Width, context.Height) * (context.IsCompact ? 0.8 : 0.4);
        var left = (context.Width - mark) / 2;
        var top = (context.Height - mark) / 2;
        context.FillRoundedRect(left, top, mark, mark, mark / 2, StoppedMark);

        // The exclamation mark as shapes: the user's text style (font, color, size) must not change it.
        var stroke = mark * 0.14;
        context.FillRoundedRect(left + ((mark - stroke) / 2), top + (mark * 0.22), stroke, mark * 0.34, stroke / 2, 0xFFFFFFFFu);
        context.FillRoundedRect(left + ((mark - stroke) / 2), top + (mark * 0.66), stroke, stroke, stroke / 2, 0xFFFFFFFFu);
    }
}
