using System;
using System.Linq;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// Linux with X11: one xprop that waits for the desktop's active window to change, and one that waits for
/// that window's title to change. Both print a line per change and sleep in between.
/// </summary>
internal sealed class X11ForegroundEvents : IDisposable
{
    private readonly Action<int, string, string?> _report;
    private readonly Lock _lock = new();
    private readonly IDisposable? _active;
    private IDisposable? _window;
    private string? _windowId;
    private bool _disposed;

    /// <param name="report">Gets the process id, its name and the window title, on a background thread.</param>
    public X11ForegroundEvents(Action<int, string, string?> report)
    {
        _report = report;
        _active = ExternalTool.Follow("xprop", ["-spy", "-root", "_NET_ACTIVE_WINDOW"], OnActiveWindow);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _window?.Dispose();
        }

        _active?.Dispose();
    }

    private void OnActiveWindow(string line)
    {
        var window = ForegroundAppWatcher.WindowIds(line).FirstOrDefault();
        lock (_lock)
        {
            // No window (the desktop itself) leaves the last app in front.
            if (_disposed || window is null || window == _windowId)
            {
                return;
            }

            _windowId = window;
            _window?.Dispose();
            _window = FollowWindow(window);
        }
    }

    private IDisposable? FollowWindow(string window)
    {
        // Prints both properties at once, then each one that changes; the process stays the same.
        (int Id, string Name)? process = null;
        return ExternalTool.Follow("xprop", ["-spy", "-id", window, "_NET_WM_PID", "_NET_WM_NAME"], line =>
        {
            if (line.StartsWith("_NET_WM_PID", StringComparison.Ordinal))
            {
                process = ForegroundAppWatcher.ParseProcess(line);
                return;
            }

            if (!line.StartsWith("_NET_WM_NAME", StringComparison.Ordinal) || process is not { } app)
            {
                return;
            }

            lock (_lock)
            {
                if (!_disposed && window == _windowId)
                {
                    _report(app.Id, app.Name, ForegroundAppWatcher.ParseWindowName(line));
                }
            }
        });
    }
}
