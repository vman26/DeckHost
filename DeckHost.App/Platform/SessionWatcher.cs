using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// Tells when the computer is locked or unlocked and when it woke up from sleep. The lock state is read
/// now and then: on Windows from the session (WTS), on macOS from the login session's dictionary, on
/// Linux from logind's LockedHint (set by GNOME, KDE and most lock screens; a process per reading, so
/// less often). Waking up shows as a gap between two readings. Events come on a background thread.
/// </summary>
internal sealed partial class SessionWatcher : IDisposable
{
    /// <summary>A reading that comes this much later than planned means the computer slept.</summary>
    internal static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(OperatingSystem.IsLinux() ? 3 : 1);

    private readonly Func<bool?> _readLocked;
    private readonly Func<DateTimeOffset> _now;
    private readonly Timer _timer;
    private DateTimeOffset? _lastReading;
    private int _polling;
    private volatile bool _disposed;

    public SessionWatcher()
        : this(ReadLocked, static () => DateTimeOffset.UtcNow)
    {
    }

    /// <param name="readLocked">The lock state now; null when it can't be read.</param>
    internal SessionWatcher(Func<bool?> readLocked, Func<DateTimeOffset> now)
    {
        _readLocked = readLocked;
        _now = now;
        _timer = new Timer(_ => Poll());
    }

    /// <summary>The computer was locked (true) or unlocked (false).</summary>
    public event Action<bool>? LockedChanged;

    /// <summary>The computer woke up from sleep.</summary>
    public event Action? Woke;

    public bool IsLocked { get; private set; }

    /// <summary>Whether the lock state matters (some setting uses it); off, only waking up is watched.</summary>
    public bool WatchesLock { get; set; } = true;

    public void Start() => _timer.Change(TimeSpan.Zero, Interval);

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }

    /// <summary>Whether so much time passed between two readings that the computer must have slept.</summary>
    internal static bool Slept(DateTimeOffset previous, DateTimeOffset now, TimeSpan interval) => now - previous > interval + SleepGap;

    internal void Poll()
    {
        // A slow loginctl must not pile up readings.
        if (_disposed || Interlocked.Exchange(ref _polling, 1) == 1)
        {
            return;
        }

        try
        {
            var now = _now();
            if (_lastReading is { } previous && Slept(previous, now, Interval))
            {
                Woke?.Invoke();
            }

            // Unreadable (no session, a lock screen that doesn't say): whatever it was stays, but never locked forever.
            var locked = WatchesLock && (_readLocked() ?? false);
            _lastReading = _now();
            if (locked != IsLocked && !_disposed)
            {
                IsLocked = locked;
                LockedChanged?.Invoke(locked);
            }
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private static bool? ReadLocked()
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsLocked();
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacNative.IsScreenLocked();
        }

        return OperatingSystem.IsLinux() && ExternalTool.Exists("loginctl")
            ? ParseLockedHint(ExternalTool.TryRun("loginctl", ["show-session", LinuxSession, "--property=LockedHint", "--value"]))
            : null;
    }

    private static string LinuxSession => Environment.GetEnvironmentVariable("XDG_SESSION_ID") is { Length: > 0 } id ? id : "auto";

    /// <summary>"yes" or "no" from loginctl; anything else is unknown.</summary>
    internal static bool? ParseLockedHint(string? output) => output?.Trim() switch
    {
        "yes" => true,
        "no" => false,
        _ => null,
    };

    /// <summary>
    /// The lock state in a WTSINFOEXW: its level (1), then at offset 8 the session id, its state and its
    /// flags (0 = locked, 1 = unlocked, -1 = unknown).
    /// </summary>
    internal static bool? ParseSessionInfo(ReadOnlySpan<byte> info)
    {
        const int FlagsOffset = 16;
        if (info.Length < FlagsOffset + sizeof(int) || MemoryMarshal.Read<int>(info) != 1)
        {
            return null;
        }

        return MemoryMarshal.Read<int>(info[FlagsOffset..]) switch
        {
            0 => true,
            1 => false,
            _ => null,
        };
    }

    private static unsafe bool? WindowsLocked()
    {
        const int CurrentSession = -1;
        const int SessionInfoEx = 25;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, SessionInfoEx, out var buffer, out var length))
        {
            return null;
        }

        try
        {
            return ParseSessionInfo(new ReadOnlySpan<byte>((void*)buffer, (int)length));
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out uint bytesReturned);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(IntPtr memory);
}
