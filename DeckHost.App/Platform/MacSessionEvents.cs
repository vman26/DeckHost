using System;
using System.Collections.Generic;
using System.Runtime.Versioning;

namespace DeckHost.App.Platform;

/// <summary>macOS: the workspace's wake-up notification, and the login window's notifications for the screen lock.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacSessionEvents : ISessionEvents
{
    internal const string DidWake = "NSWorkspaceDidWakeNotification";
    private const string ScreenLocked = "com.apple.screenIsLocked";
    private const string ScreenUnlocked = "com.apple.screenIsUnlocked";

    private readonly List<IDisposable> _observers = [];

    public event Action<bool?>? LockReported;

    public event Action? Woke;

    public void Start()
    {
        _observers.Add(MacNative.ObserveWorkspace(DidWake, _ => Woke?.Invoke()));
        _observers.Add(MacNative.ObserveDistributed(ScreenLocked, _ => LockReported?.Invoke(true)));
        _observers.Add(MacNative.ObserveDistributed(ScreenUnlocked, _ => LockReported?.Invoke(false)));

        // Read after observing, so a lock in between isn't missed.
        LockReported?.Invoke(MacNative.IsScreenLocked());
    }

    public void Dispose()
    {
        foreach (var observer in _observers)
        {
            observer.Dispose();
        }

        _observers.Clear();
    }
}
