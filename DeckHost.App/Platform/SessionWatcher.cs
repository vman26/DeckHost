using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// Tells when the computer is locked or unlocked and when it woke up from sleep, from the system's own
/// events: session and power notifications on Windows, the workspace's and the login window's
/// notifications on macOS, logind's D-Bus signals on Linux. Nothing is polled. Events come on any thread.
/// </summary>
internal sealed class SessionWatcher : IDisposable
{
    private readonly ISessionEvents? _events;
    private readonly Lock _lock = new();
    private bool _disposed;

    /// <param name="warn">Gets a line for the log when the system's events can't be followed.</param>
    public SessionWatcher(Action<string> warn)
        : this(CreateEvents(warn))
    {
    }

    internal SessionWatcher(ISessionEvents? events)
    {
        _events = events;
        if (_events is not null)
        {
            _events.LockReported += OnLockReported;
            _events.Woke += OnWoke;
        }
    }

    /// <summary>The computer was locked (true) or unlocked (false).</summary>
    public event Action<bool>? LockedChanged;

    /// <summary>The computer woke up from sleep.</summary>
    public event Action? Woke;

    public bool IsLocked { get; private set; }

    /// <summary>Starts listening; a computer that is locked already is reported too.</summary>
    public void Start() => _events?.Start();

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        _events?.Dispose();
    }

    private void OnLockReported(bool? reported)
    {
        // Unknown (no session, a lock screen that doesn't say) counts as unlocked: never locked forever.
        var locked = reported ?? false;
        lock (_lock)
        {
            if (_disposed || locked == IsLocked)
            {
                return;
            }

            // Raised inside the lock, so a lock and unlock right after each other arrive in order.
            IsLocked = locked;
            LockedChanged?.Invoke(locked);
        }
    }

    private void OnWoke()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
        }

        Woke?.Invoke();
    }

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

    private static ISessionEvents? CreateEvents(Action<string> warn) =>
        OperatingSystem.IsWindows() ? new WindowsSessionEvents(warn)
        : OperatingSystem.IsMacOS() ? new MacSessionEvents()
        : OperatingSystem.IsLinux() ? new LogindSessionEvents(warn)
        : null;
}

/// <summary>One system's lock and sleep events.</summary>
internal interface ISessionEvents : IDisposable
{
    /// <summary>The lock state: once after <see cref="Start"/>, then whenever the system says it changed (null: unknown).</summary>
    event Action<bool?>? LockReported;

    event Action? Woke;

    void Start();
}
