using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeckHost.App.Platform;

/// <summary>
/// Windows: event hooks for another window coming to the front and, only for the app in front, a window's
/// title changing. They run on a thread of their own that sleeps in between.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WindowsForegroundEvents : IDisposable
{
    private const uint ForegroundChanged = 0x0003;
    private const uint NameChanged = 0x800C;
    private const int WholeWindow = 0;

    // Windows calls back through a function pointer, so it needs a static way back to the one that listens.
    private static WindowsForegroundEvents? _current;

    private readonly Action<int, string, string?> _report;
    private readonly WindowsMessageThread _thread;
    private nint _foregroundHook;
    private nint _titleHook;
    private uint _titleProcess;
    private nint _window;

    /// <param name="report">Gets the process id, its name and the window title, on the hooks' thread.</param>
    public WindowsForegroundEvents(Action<int, string, string?> report)
    {
        _report = report;
        _current = this;
        _thread = new WindowsMessageThread("DeckHost foreground app", Hook, Unhook);
    }

    /// <summary>Whether Windows accepted the hook (tests).</summary>
    internal bool IsListening
    {
        get
        {
            _thread.WaitUntilReady();
            return _foregroundHook != 0;
        }
    }

    public void Dispose()
    {
        _thread.Dispose();
        _current = null;
    }

    private void Hook()
    {
        _foregroundHook = SetWinEventHook(ForegroundChanged, ForegroundChanged, 0, &OnEvent, 0, 0, 0);
        OnForeground(GetForegroundWindow());
    }

    private void Unhook()
    {
        Unhook(ref _foregroundHook);
        Unhook(ref _titleHook);
    }

    private static void Unhook(ref nint hook)
    {
        if (hook != 0)
        {
            _ = UnhookWinEvent(hook);
            hook = 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            if (_current is not { } current || objectId != WholeWindow || window == 0)
            {
                return;
            }

            if (eventType == ForegroundChanged)
            {
                current.OnForeground(window);
            }
            else if (window == current._window)
            {
                current.Report();
            }
        }
        catch (Exception ex)
        {
            // Nothing may escape into Windows.
            Trace.WriteLine($"DeckHost: a window event failed ({ex.Message}).");
        }
    }

    private void OnForeground(nint window)
    {
        _window = window;
        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0)
        {
            return;
        }

        if (processId != _titleProcess)
        {
            // Every window on the system changes its title now and then: listen to this app's only.
            Unhook(ref _titleHook);
            _titleProcess = processId;
            _titleHook = SetWinEventHook(NameChanged, NameChanged, 0, &OnEvent, processId, 0, 0);
        }

        Report();
    }

    private void Report()
    {
        try
        {
            using var process = Process.GetProcessById((int)_titleProcess);
            _report((int)_titleProcess, process.ProcessName, Title(_window));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            // The app just exited; the next one to get focus is reported.
        }
    }

    private static string? Title(nint window)
    {
        var length = GetWindowTextLengthW(window);
        if (length <= 0)
        {
            return null;
        }

        var buffer = new char[length + 1];
        fixed (char* text = buffer)
        {
            var copied = GetWindowTextW(window, text, buffer.Length);
            return copied > 0 ? new string(buffer, 0, copied) : null;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint first, uint last, nint module, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint process, uint thread, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWinEvent(nint hook);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextW(nint window, char* text, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
}
