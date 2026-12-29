using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeckHost.App.Platform;

/// <summary>
/// Windows: WM_WTSSESSION_CHANGE on a message-only window for locking, and a suspend/resume callback for
/// waking up. (The callback also works with Modern Standby, where Windows doesn't broadcast
/// WM_POWERBROADCAST to programs that didn't register.)
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WindowsSessionEvents(Action<string> warn) : ISessionEvents
{
    internal const uint WmSessionChange = 0x02B1;
    internal const int SessionLock = 7;
    internal const int SessionUnlock = 8;
    private const uint ResumeAutomatic = 0x12;
    private const uint NotifyCallback = 2;
    private const string WindowClass = "DeckHostSessionEvents";
    private static readonly nint MessageOnly = -3;

    // Windows calls back through function pointers, so they need a static way back to the one that listens.
    private static WindowsSessionEvents? _current;

    private WindowsMessageThread? _thread;
    private nint _window;
    private nint _powerNotification;

    public event Action<bool?>? LockReported;

    public event Action? Woke;

    /// <summary>The window that gets the session messages (tests).</summary>
    internal nint Window
    {
        get
        {
            _thread?.WaitUntilReady();
            return _window;
        }
    }

    public void Start()
    {
        _current = this;
        var subscription = new PowerSubscription { Callback = &OnPower };
        var error = PowerRegisterSuspendResumeNotification(NotifyCallback, &subscription, out _powerNotification);
        if (error != 0)
        {
            warn($"DeckHost can't see when the PC wakes up: {new Win32Exception((int)error).Message}");
        }

        _thread = new WindowsMessageThread("DeckHost session events", OpenWindow, CloseWindow);
    }

    public void Dispose()
    {
        if (_powerNotification != 0)
        {
            _ = PowerUnregisterSuspendResumeNotification(_powerNotification);
            _powerNotification = 0;
        }

        _thread?.Dispose();
        _current = null;
    }

    private void OpenWindow()
    {
        fixed (char* name = WindowClass)
        {
            // Registering the class again (a second watcher in one process) fails harmlessly.
            var windowClass = new WindowClassInfo { Size = (uint)sizeof(WindowClassInfo), Procedure = &OnMessage, Instance = GetModuleHandleW(0), ClassName = name };
            _ = RegisterClassExW(&windowClass);
        }

        _window = CreateWindowExW(0, WindowClass, null, 0, 0, 0, 0, 0, MessageOnly, 0, GetModuleHandleW(0), 0);
        if (_window == 0 || !WTSRegisterSessionNotification(_window, 0))
        {
            warn($"DeckHost can't see when the PC locks: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
        }

        // Read after registering, so a lock in between isn't missed.
        LockReported?.Invoke(ReadLocked());
    }

    private void CloseWindow()
    {
        if (_window != 0)
        {
            WTSUnRegisterSessionNotification(_window);
            DestroyWindow(_window);
            _window = 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint OnMessage(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == WmSessionChange && LockedAfter((int)wParam) is { } locked)
        {
            Guard(() => _current?.LockReported?.Invoke(locked));
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    private static uint OnPower(nint context, uint type, nint setting)
    {
        // Every wake-up sends this one; PBT_APMRESUMESUSPEND only follows when somebody is there.
        if (type == ResumeAutomatic)
        {
            Guard(static () => _current?.Woke?.Invoke());
        }

        return 0;
    }

    /// <summary>Nothing may escape into Windows.</summary>
    private static void Guard(Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"DeckHost: a session event failed ({ex.Message}).");
        }
    }

    /// <summary>The lock state a session change leads to; null when it is about something else (a remote session, a sign-in).</summary>
    internal static bool? LockedAfter(int sessionChange) => sessionChange switch
    {
        SessionLock => true,
        SessionUnlock => false,
        _ => null,
    };

    private static bool? ReadLocked()
    {
        const int CurrentSession = -1;
        const int SessionInfoEx = 25;
        if (!WTSQuerySessionInformationW(0, CurrentSession, SessionInfoEx, out var buffer, out var length))
        {
            return null;
        }

        try
        {
            return SessionWatcher.ParseSessionInfo(new ReadOnlySpan<byte>((void*)buffer, (int)length));
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerSubscription
    {
        public delegate* unmanaged<nint, uint, nint, uint> Callback;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClassInfo
    {
        public uint Size;
        public uint Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public char* MenuName;
        public char* ClassName;
        public nint SmallIcon;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerRegisterSuspendResumeNotification(uint flags, PowerSubscription* recipient, out nint handle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerUnregisterSuspendResumeNotification(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WindowClassInfo* windowClass);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint extendedStyle, string className, string? name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSRegisterSessionNotification(nint window, uint flags);

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSUnRegisterSessionNotification(nint window);

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformationW(nint server, int sessionId, int infoClass, out nint buffer, out uint bytesReturned);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint memory);
}
