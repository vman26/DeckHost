using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// A thread that waits for Windows messages, which is how Windows delivers window messages and event
/// hooks. It sleeps until there is one.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsMessageThread : IDisposable
{
    private const uint WmQuit = 0x0012;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _thread;
    private uint _threadId;

    /// <param name="start">Runs on the thread before it waits: registers what sends the messages.</param>
    /// <param name="stop">Runs on the thread when it ends: takes that back.</param>
    public WindowsMessageThread(string name, Action start, Action stop)
    {
        _thread = new Thread(() => Run(start, stop)) { IsBackground = true, Name = name };
        _thread.Start();
    }

    private void Run(Action start, Action stop)
    {
        _threadId = GetCurrentThreadId();

        // Makes the thread's message queue, so a message posted from now on isn't lost.
        PeekMessageW(out _, 0, 0, 0, 0);
        try
        {
            start();
        }
        finally
        {
            _ready.Set();
        }

        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            DispatchMessageW(message);
        }

        stop();
    }

    /// <summary>Waits until the start action ran (tests).</summary>
    internal void WaitUntilReady() => _ready.Wait();

    public void Dispose()
    {
        _ready.Wait();
        PostThreadMessageW(_threadId, WmQuit, 0, 0);
        _thread.Join(StopTimeout);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Message message, nint window, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in Message message);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint thread, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
