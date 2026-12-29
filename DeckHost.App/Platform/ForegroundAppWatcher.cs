using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// Reports the app that has focus, when the system says it changed: window events on Windows,
/// NSWorkspace's notification on macOS, the active X11 window's properties on Linux (through xprop,
/// which waits for changes; Wayland has no common way to ask, so there only X apps are seen).
/// Nothing is polled. The event is raised on the UI thread. DeckHost's own windows are ignored, so
/// editing a profile never switches away from it.
/// </summary>
internal sealed partial class ForegroundAppWatcher : IDisposable
{
    private readonly int _ownProcessId = Environment.ProcessId;
    private readonly Lock _lock = new();
    private int _lastProcessId;
    private string? _lastTitle;
    private IDisposable? _events;
    private volatile bool _disposed;

    /// <summary>
    /// Raised on the UI thread with the process name (without .exe) and the window title (null where
    /// it can't be read: macOS, Wayland) when another app gets focus or the focused window's title changes.
    /// </summary>
    public event Action<string, string?>? ForegroundAppChanged;

    public static bool IsSupported =>
        OperatingSystem.IsWindows() ||
        OperatingSystem.IsMacOS() ||
        (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && ExternalTool.Exists("xprop"));

    /// <summary>Why automatic switching doesn't work here, for the Profile Manager.</summary>
    public static string UnsupportedReason => OperatingSystem.IsLinux()
        ? T("Automatic switching needs an X11 session (or XWayland) and xprop (package x11-utils).")
        : T("Automatic switching isn't supported on this system.");

    public string? CurrentApp { get; private set; }

    /// <summary>The focused window's title, when it can be read.</summary>
    public string? CurrentTitle { get; private set; }

    public void Start()
    {
        if (!IsSupported)
        {
            return;
        }

        _events = OperatingSystem.IsWindows() ? new WindowsForegroundEvents(Report)
            : OperatingSystem.IsMacOS() ? FollowMac()
            : new X11ForegroundEvents(Report);
    }

    /// <summary>
    /// Stops listening. An event that is already on its way posts nothing afterwards: posting to a dispatcher
    /// that has shut down (the end of a headless UI test run) crashed the process.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _events?.Dispose();
    }

    [SupportedOSPlatform("macos")]
    private IDisposable FollowMac()
    {
        void ReportApp((int ProcessId, string Name)? app)
        {
            if (app is { } found)
            {
                Report(found.ProcessId, found.Name, null);
            }
        }

        var observer = MacNative.ObserveWorkspace("NSWorkspaceDidActivateApplicationNotification", notification => ReportApp(MacNative.AppOf(notification)));
        ReportApp(MacNative.FrontmostApp());
        return observer;
    }

    /// <summary>Names of running apps that have a window, for picking one in the Profile Manager.</summary>
    public static IReadOnlyList<string> GetRunningApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsMacOS())
        {
            names.UnionWith(MacNative.RunningApps());
        }
        else if (OperatingSystem.IsLinux())
        {
            foreach (var window in LinuxWindows())
            {
                if (LinuxWindowProcess(window) is { } process && process.Id != Environment.ProcessId)
                {
                    names.Add(process.Name);
                }
            }
        }
        else
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero)
                        {
                            names.Add(process.ProcessName);
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // Exited or protected process.
                    }
                }
            }
        }

        names.Remove(string.Empty);
        return names.ToList();
    }

    private void Report(int processId, string name, string? title)
    {
        lock (_lock)
        {
            if (_disposed || !IsNews(processId, title))
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                CurrentApp = name;
                CurrentTitle = title;
                ForegroundAppChanged?.Invoke(name, title);
            });
        }
    }

    /// <summary>Whether this app or title is another one than was reported last.</summary>
    internal bool IsNews(int processId, string? title)
    {
        if (processId == _ownProcessId)
        {
            // Don't switch while DeckHost has focus, but report the next app again even if it's the previous one.
            _lastProcessId = 0;
            return false;
        }

        if (processId == _lastProcessId && title == _lastTitle)
        {
            return false;
        }

        _lastProcessId = processId;
        _lastTitle = title;
        return true;
    }

    private static IEnumerable<string> LinuxWindows() => WindowIds(ExternalTool.TryRun("xprop", ["-root", "_NET_CLIENT_LIST"]));

    /// <summary>"_NET_ACTIVE_WINDOW(WINDOW): window id # 0x3e00007" → "0x3e00007" (0x0 means none).</summary>
    internal static IEnumerable<string> WindowIds(string? xpropOutput) =>
        xpropOutput is null
            ? []
            : WindowIdRegex().Matches(xpropOutput).Select(static match => match.Value).Where(static id => Convert.ToInt64(id, 16) != 0);

    private static (int Id, string Name)? LinuxWindowProcess(string window) => ParseProcess(ExternalTool.TryRun("xprop", ["-id", window, "_NET_WM_PID"]));

    /// <summary>"_NET_WM_PID(CARDINAL) = 4242" → 4242 and the name of that process.</summary>
    internal static (int Id, string Name)? ParseProcess(string? xpropOutput)
    {
        var match = xpropOutput is null ? null : PidRegex().Match(xpropOutput);
        if (match is not { Success: true } || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var processId))
        {
            return null;
        }

        try
        {
            // The executable's name, as the Profile Manager lists it and users type it.
            return (processId, File.ReadAllText($"/proc/{processId}/comm").Trim());
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>"_NET_WM_NAME(UTF8_STRING) = \"Inbox - Mail\"" → Inbox - Mail (escaped quotes kept as quotes).</summary>
    internal static string? ParseWindowName(string? xpropOutput)
    {
        var match = xpropOutput is null ? null : WindowNameRegex().Match(xpropOutput);
        return match is { Success: true } ? match.Groups[1].Value.Replace("\\\"", "\"", StringComparison.Ordinal) : null;
    }

    [GeneratedRegex("=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex WindowNameRegex();

    [GeneratedRegex("0x[0-9a-fA-F]+")]
    private static partial Regex WindowIdRegex();

    [GeneratedRegex(@"=\s*(\d+)")]
    private static partial Regex PidRegex();
}
