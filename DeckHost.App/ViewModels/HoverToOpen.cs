using System;

namespace DeckHost.App.ViewModels;

/// <summary>
/// "Hover to open" while dragging: resting on a page button, a Folder key, the Back button or + for
/// <see cref="Delay"/> opens it (or adds a page), so the dragged control can be dropped on the key
/// you want there. Moving to another target starts over; a target opens once until the pointer leaves it.
/// Pure: the window feeds it the target under the pointer and the time.
/// </summary>
internal sealed class HoverToOpen
{
    /// <summary>How long the pointer rests on a target before it opens.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    private string? _target;
    private DateTimeOffset _since;
    private bool _opened;

    /// <summary>The target being hovered (null when none), as given to <see cref="Hover"/>.</summary>
    public string? Target => _target;

    /// <summary>
    /// The pointer is on <paramref name="target"/> (a key that names it, null for none) at
    /// <paramref name="now"/>. Returns how far the wait is (0–1, 0 once it opened) and whether it
    /// opens now (true once per stay on a target).
    /// </summary>
    public (double Progress, bool Open) Hover(string? target, DateTimeOffset now)
    {
        if (!string.Equals(target, _target, StringComparison.Ordinal))
        {
            _target = target;
            _since = now;
            _opened = false;
        }

        if (_target is null || _opened)
        {
            return (0, false);
        }

        var progress = Math.Clamp((now - _since) / Delay, 0, 1);
        if (progress < 1)
        {
            return (progress, false);
        }

        _opened = true;
        return (0, true);
    }

    /// <summary>The drag ended or left the window.</summary>
    public void Reset()
    {
        _target = null;
        _opened = false;
    }
}
