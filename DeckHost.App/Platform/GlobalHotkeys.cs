using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// Key combinations that reach DeckHost whichever app is in front, for workflows that start on a
/// hotkey: RegisterHotKey on Windows, Carbon hot keys on macOS (no permission needed), key grabs on
/// Linux with X11. Wayland gives apps no common way to ask for one. Only the listed combinations are
/// seen, never other typing.
/// </summary>
internal sealed class GlobalHotkeys : IDisposable
{
    private readonly Action<string> _warn;
    private readonly IHotkeyBackend? _backend;
    private readonly Lock _lock = new();
    private IReadOnlyList<HotkeyEntry> _entries = [];
    private HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="warn">Gets a line for the log about each combination that can't be used.</param>
    public GlobalHotkeys(Action<string> warn)
        : this(warn, UnsupportedReason is null ? CreateBackend() : null)
    {
    }

    internal GlobalHotkeys(Action<string> warn, IHotkeyBackend? backend)
    {
        _warn = warn;
        _backend = backend;
        if (_backend is not null)
        {
            _backend.Pressed += OnPressed;
            _backend.Failed += OnFailed;
        }
    }

    /// <summary>A combination was pressed, as it was written in the list (on any thread).</summary>
    public event Action<string>? Pressed;

    /// <summary>Why hotkeys don't work here, or null when they do.</summary>
    public static string? UnsupportedReason { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? null
        : !OperatingSystem.IsLinux() ? "Hotkeys aren't supported on this system."
        : string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) ? "Hotkeys that start a workflow don't work on Wayland. Log in to an X11 session, or let your desktop's own shortcut call a webhook."
        : string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ? "Hotkeys need an X11 display."
        : null;

    /// <summary>Listens to exactly these combinations. Call it on the UI thread (macOS registers there).</summary>
    public void Set(IReadOnlyList<string> hotkeys)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);
        var (entries, problems) = Plan(hotkeys);
        var known = _warned;
        _warned = new HashSet<string>(hotkeys, StringComparer.OrdinalIgnoreCase);
        foreach (var (text, problem) in problems.Where(pair => !known.Contains(pair.Text)))
        {
            _warn($"The workflow hotkey '{text}' can't be used: {problem}");
        }

        if (_backend is null)
        {
            if (entries.Any(entry => entry.Texts.Any(text => !known.Contains(text))))
            {
                _warn(UnsupportedReason ?? "Hotkeys don't work here.");
            }

            return;
        }

        lock (_lock)
        {
            if (_entries.Select(static entry => entry.Hotkey.Id).SequenceEqual(entries.Select(static entry => entry.Hotkey.Id)))
            {
                _entries = entries;
                return;
            }

            _entries = entries;
        }

        _backend.Set([.. entries.Select(static entry => entry.Hotkey)]);
    }

    /// <summary>
    /// The combinations to register, each once (Ctrl+Alt+M and Alt+Ctrl+M are the same), and why the others can't be.
    /// </summary>
    internal static (IReadOnlyList<HotkeyEntry> Entries, IReadOnlyList<(string Text, string Problem)> Problems) Plan(IReadOnlyList<string> hotkeys)
    {
        var problems = new List<(string, string)>();
        var byId = new Dictionary<int, (GlobalHotkey Hotkey, List<string> Texts)>();
        foreach (var text in hotkeys)
        {
            if (!Hotkey.TryParse(text, out var parsed, out var error))
            {
                problems.Add((text, error));
                continue;
            }

            if (!IsAllowed(parsed))
            {
                problems.Add((text, "add Ctrl, Alt or Win; without one the key would stop working in every other app."));
                continue;
            }

            var hotkey = GlobalHotkey.From(parsed);
            if (!byId.TryGetValue(hotkey.Id, out var entry))
            {
                byId[hotkey.Id] = entry = (hotkey, []);
            }

            entry.Texts.Add(text);
        }

        return ([.. byId.OrderBy(static pair => pair.Key).Select(static pair => new HotkeyEntry(pair.Value.Hotkey, pair.Value.Texts))], problems);
    }

    /// <summary>A key people type with needs Ctrl, Alt or Win; function keys and media keys don't.</summary>
    internal static bool IsAllowed(Hotkey hotkey) =>
        hotkey.Modifiers.Any(static modifier => modifier != 0x10) || hotkey.Key is (>= 0x70 and <= 0x87) or (>= 0xAD and <= 0xB3) or 0x13 or 0x2C;

    private void OnPressed(int id)
    {
        IReadOnlyList<string> texts;
        lock (_lock)
        {
            texts = _entries.FirstOrDefault(entry => entry.Hotkey.Id == id)?.Texts ?? [];
        }

        foreach (var text in texts)
        {
            Pressed?.Invoke(text);
        }
    }

    private void OnFailed(int id, string problem)
    {
        string? text;
        lock (_lock)
        {
            text = _entries.FirstOrDefault(entry => entry.Hotkey.Id == id)?.Texts[0];
        }

        if (text is not null)
        {
            _warn($"The workflow hotkey '{text}' can't be used: {problem}");
        }
    }

    private static IHotkeyBackend? CreateBackend() =>
        OperatingSystem.IsWindows() ? new WindowsHotkeys()
        : OperatingSystem.IsMacOS() ? new MacHotkeys()
        : new X11Hotkeys();

    public void Dispose() => _backend?.Dispose();
}

/// <summary>A combination to register, with every way it was written in the workflows.</summary>
internal sealed record HotkeyEntry(GlobalHotkey Hotkey, IReadOnlyList<string> Texts);

/// <summary>A key (a Windows virtual-key code) with its modifiers.</summary>
internal readonly record struct GlobalHotkey(bool Ctrl, bool Alt, bool Shift, bool Win, ushort Key)
{
    /// <summary>A number of its own for each combination (what the system reports back); fits RegisterHotKey's range.</summary>
    public int Id => Key | (Ctrl ? 0x100 : 0) | (Alt ? 0x200 : 0) | (Shift ? 0x400 : 0) | (Win ? 0x800 : 0);

    public static GlobalHotkey From(Hotkey hotkey) => new(
        hotkey.Modifiers.Contains((ushort)0x11),
        hotkey.Modifiers.Contains((ushort)0x12),
        hotkey.Modifiers.Contains((ushort)0x10),
        hotkey.Modifiers.Contains((ushort)0x5B),
        hotkey.Key);
}

/// <summary>One system's way to listen to key combinations.</summary>
internal interface IHotkeyBackend : IDisposable
{
    /// <summary>The combination with this <see cref="GlobalHotkey.Id"/> was pressed.</summary>
    event Action<int>? Pressed;

    /// <summary>The combination couldn't be registered, and why.</summary>
    event Action<int, string>? Failed;

    /// <summary>Replaces what is listened to.</summary>
    void Set(IReadOnlyList<GlobalHotkey> hotkeys);
}

/// <summary>Windows: hot keys belong to the thread that registers them, so one thread registers and waits for them.</summary>
internal sealed partial class WindowsHotkeys : IHotkeyBackend
{
    private const uint WmHotkey = 0x0312;
    private const uint WmApply = 0x8001;
    private const uint WmQuit = 0x0012;
    private const uint ModAlt = 1;
    private const uint ModControl = 2;
    private const uint ModShift = 4;
    private const uint ModWin = 8;
    private const uint ModNoRepeat = 0x4000;
    private const int AlreadyRegistered = 1409;

    private readonly ManualResetEventSlim _ready = new();
    private volatile IReadOnlyList<GlobalHotkey> _wanted = [];
    private Thread? _thread;
    private uint _threadId;

    public event Action<int>? Pressed;

    public event Action<int, string>? Failed;

    public void Set(IReadOnlyList<GlobalHotkey> hotkeys)
    {
        _wanted = hotkeys;
        if (_thread is null)
        {
            if (hotkeys.Count == 0)
            {
                return;
            }

            _thread = new Thread(Run) { IsBackground = true, Name = "DeckHost hotkeys" };
            _thread.Start();
        }

        _ready.Wait();
        PostThreadMessageW(_threadId, WmApply, 0, 0);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();

        // Makes the thread's message queue, so a message posted from now on isn't lost.
        PeekMessageW(out _, 0, 0, 0, 0);
        _ready.Set();
        var registered = new List<int>();
        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            if (message.Id == WmHotkey)
            {
                Pressed?.Invoke((int)message.WParam);
            }
            else if (message.Id == WmApply)
            {
                foreach (var id in registered)
                {
                    UnregisterHotKey(0, id);
                }

                registered.Clear();
                foreach (var hotkey in _wanted)
                {
                    var modifiers = ModNoRepeat | (hotkey.Ctrl ? ModControl : 0) | (hotkey.Alt ? ModAlt : 0) | (hotkey.Shift ? ModShift : 0) | (hotkey.Win ? ModWin : 0);
                    if (RegisterHotKey(0, hotkey.Id, modifiers, hotkey.Key))
                    {
                        registered.Add(hotkey.Id);
                        continue;
                    }

                    var error = Marshal.GetLastPInvokeError();
                    Failed?.Invoke(hotkey.Id, error == AlreadyRegistered ? "another app (or Windows) already uses it." : new Win32Exception(error).Message);
                }
            }
        }

        foreach (var id in registered)
        {
            UnregisterHotKey(0, id);
        }
    }

    public void Dispose()
    {
        if (_thread is { } thread)
        {
            _ready.Wait();
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
            thread.Join(TimeSpan.FromSeconds(1));
        }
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

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint window, int id);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Message message, nint window, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint thread, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}

/// <summary>macOS: Carbon hot keys, delivered on the main thread (<see cref="Set"/> must be called there).</summary>
internal sealed unsafe partial class MacHotkeys : IHotkeyBackend
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint KeyboardClass = 0x6B657962; // 'keyb'
    private const uint HotKeyPressed = 5;
    private const uint DirectObject = 0x2D2D2D2D; // '----'
    private const uint TypeHotKeyId = 0x686B6964; // 'hkid'
    private const uint Signature = 0x44634873; // 'DcHs'
    private const uint CommandKey = 0x100;
    private const uint ShiftKey = 0x200;
    private const uint OptionKey = 0x800;
    private const uint ControlKey = 0x1000;

    private static MacHotkeys? _current;
    private readonly List<nint> _registered = [];
    private nint _handler;

    public event Action<int>? Pressed;

    public event Action<int, string>? Failed;

    public void Set(IReadOnlyList<GlobalHotkey> hotkeys)
    {
        Unregister();
        if (hotkeys.Count == 0)
        {
            return;
        }

        _current = this;
        var target = GetApplicationEventTarget();
        if (_handler == 0)
        {
            var type = new EventType { Class = KeyboardClass, Kind = HotKeyPressed };
            if (InstallEventHandler(target, &OnEvent, 1, &type, 0, out _handler) != 0)
            {
                _handler = 0;
                foreach (var hotkey in hotkeys)
                {
                    Failed?.Invoke(hotkey.Id, "macOS refused to listen to it.");
                }

                return;
            }
        }

        foreach (var hotkey in hotkeys)
        {
            if (SystemControl.MacKeyCode(hotkey.Key) is not { } code)
            {
                Failed?.Invoke(hotkey.Id, "this key can't be a hotkey on macOS.");
                continue;
            }

            var modifiers = (hotkey.Win ? CommandKey : 0) | (hotkey.Shift ? ShiftKey : 0) | (hotkey.Alt ? OptionKey : 0) | (hotkey.Ctrl ? ControlKey : 0);
            if (RegisterEventHotKey((uint)code, modifiers, new HotKeyId { Signature = Signature, Id = (uint)hotkey.Id }, target, 0, out var reference) == 0)
            {
                _registered.Add(reference);
            }
            else
            {
                Failed?.Invoke(hotkey.Id, "another app (or macOS) already uses it.");
            }
        }
    }

    [UnmanagedCallersOnly]
    private static int OnEvent(nint next, nint @event, nint data)
    {
        HotKeyId id;
        if (GetEventParameter(@event, DirectObject, TypeHotKeyId, null, (nuint)sizeof(HotKeyId), null, &id) == 0 && id.Signature == Signature)
        {
            try
            {
                _current?.Pressed?.Invoke((int)id.Id);
            }
            catch (Exception ex)
            {
                // Nothing may escape into Carbon.
                System.Diagnostics.Trace.WriteLine($"DeckHost: hotkey failed ({ex.Message}).");
            }
        }

        return 0;
    }

    private void Unregister()
    {
        foreach (var reference in _registered)
        {
            _ = UnregisterEventHotKey(reference);
        }

        _registered.Clear();
    }

    public void Dispose()
    {
        Unregister();
        if (_handler != 0)
        {
            _ = RemoveEventHandler(_handler);
            _handler = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventType
    {
        public uint Class;
        public uint Kind;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HotKeyId
    {
        public uint Signature;
        public uint Id;
    }

    [LibraryImport(Carbon)]
    private static partial nint GetApplicationEventTarget();

    [LibraryImport(Carbon)]
    private static partial int InstallEventHandler(nint target, delegate* unmanaged<nint, nint, nint, int> handler, nuint count, EventType* types, nint data, out nint reference);

    [LibraryImport(Carbon)]
    private static partial int RemoveEventHandler(nint reference);

    [LibraryImport(Carbon)]
    private static partial int RegisterEventHotKey(uint keyCode, uint modifiers, HotKeyId id, nint target, uint options, out nint reference);

    [LibraryImport(Carbon)]
    private static partial int UnregisterEventHotKey(nint reference);

    [LibraryImport(Carbon)]
    private static partial int GetEventParameter(nint @event, uint name, uint type, uint* actualType, nuint size, nuint* actualSize, void* data);
}

/// <summary>
/// Linux with X11: key grabs on the root window, on a connection and thread of their own. The thread sleeps
/// until the server or <see cref="Set"/> has something for it.
/// </summary>
internal sealed unsafe partial class X11Hotkeys : IHotkeyBackend
{
    private const string LibX11 = "libX11.so.6";
    private const string LibC = "libc";
    private const int KeyPress = 2;
    private const int KeyRelease = 3;
    private const int GrabModeAsync = 1;
    private const uint ShiftMask = 1;
    private const uint LockMask = 2;
    private const uint ControlMask = 4;
    private const uint AltMask = 8;
    private const uint NumLockMask = 16;
    private const uint SuperMask = 64;
    private const uint UsedMasks = ShiftMask | ControlMask | AltMask | SuperMask;
    private const short PollIn = 1;

    // Offsets in Xlib's XKeyEvent and XErrorEvent on 64-bit systems; an XEvent is 24 longs.
    private const int EventSize = 192;
    private const int StateOffset = 80;
    private const int KeyCodeOffset = 84;
    private const int ErrorDisplayOffset = 8;

    // Caps Lock and Num Lock count as modifiers: grab with and without them.
    private static readonly uint[] LockVariants = [0, LockMask, NumLockMask, LockMask | NumLockMask];

    private static nint _grabbing;
    private static int _grabErrors;
    private static nint _previousHandler;

    private readonly int[] _wake = new int[2];
    private volatile IReadOnlyList<GlobalHotkey> _wanted = [];
    private volatile bool _stopping;
    private Thread? _thread;

    public event Action<int>? Pressed;

    public event Action<int, string>? Failed;

    public void Set(IReadOnlyList<GlobalHotkey> hotkeys)
    {
        _wanted = hotkeys;
        if (_thread is null)
        {
            if (hotkeys.Count == 0)
            {
                return;
            }

            fixed (int* ends = _wake)
            {
                if (pipe(ends) != 0)
                {
                    return;
                }
            }

            _thread = new Thread(Run) { IsBackground = true, Name = "DeckHost hotkeys" };
            _thread.Start();
        }

        Wake();
    }

    private void Wake()
    {
        byte one = 1;
        _ = write(_wake[1], &one, 1);
    }

    private void Run()
    {
        nint display;
        try
        {
            display = XOpenDisplay(0);
        }
        catch (DllNotFoundException)
        {
            display = 0;
        }

        if (display == 0)
        {
            foreach (var hotkey in _wanted)
            {
                Failed?.Invoke(hotkey.Id, "the X11 display couldn't be opened.");
            }

            return;
        }

        var root = XDefaultRootWindow(display);

        // A held key repeats its press without releases in between, so it is one press here.
        _ = XkbSetDetectableAutoRepeat(display, 1, null);
        var grabbed = new Dictionary<(byte KeyCode, uint Modifiers), int>();
        var down = new HashSet<uint>();
        var buffer = stackalloc byte[EventSize];
        var waits = stackalloc PollFd[2];
        while (!_stopping)
        {
            while (XPending(display) > 0)
            {
                _ = XNextEvent(display, buffer);
                var type = *(int*)buffer;
                var keyCode = *(uint*)(buffer + KeyCodeOffset);
                if (type == KeyRelease)
                {
                    down.Remove(keyCode);
                }
                else if (type == KeyPress && down.Add(keyCode) &&
                         grabbed.TryGetValue(((byte)keyCode, *(uint*)(buffer + StateOffset) & UsedMasks), out var id))
                {
                    Pressed?.Invoke(id);
                }
            }

            waits[0] = new PollFd { Fd = XConnectionNumber(display), Events = PollIn };
            waits[1] = new PollFd { Fd = _wake[0], Events = PollIn };
            _ = poll(waits, 2, -1);
            if (waits[1].Returned != 0)
            {
                byte ignored;
                _ = read(_wake[0], &ignored, 1);
                Apply(display, root, grabbed);
                down.Clear();
            }
        }

        _ = XCloseDisplay(display);
    }

    private void Apply(nint display, nuint root, Dictionary<(byte KeyCode, uint Modifiers), int> grabbed)
    {
        foreach (var (key, _) in grabbed)
        {
            foreach (var locks in LockVariants)
            {
                _ = XUngrabKey(display, key.KeyCode, key.Modifiers | locks, root);
            }
        }

        grabbed.Clear();
        foreach (var hotkey in _wanted)
        {
            var name = SystemControl.LinuxKeyName(hotkey.Key);
            var keyCode = name is null ? (byte)0 : XKeysymToKeycode(display, XStringToKeysym(name));
            if (keyCode == 0)
            {
                Failed?.Invoke(hotkey.Id, "this keyboard has no such key.");
                continue;
            }

            var modifiers = (hotkey.Ctrl ? ControlMask : 0) | (hotkey.Alt ? AltMask : 0) | (hotkey.Shift ? ShiftMask : 0) | (hotkey.Win ? SuperMask : 0);
            if (Grab(display, root, keyCode, modifiers))
            {
                grabbed[(keyCode, modifiers)] = hotkey.Id;
            }
            else
            {
                Failed?.Invoke(hotkey.Id, "another app (or the desktop) already uses it.");
            }
        }

        _ = XSync(display, 0);
    }

    /// <summary>
    /// Grabs one combination. A combination that is taken comes back as an X error, and Xlib's own handler ends the
    /// program on one, so ours is in place meanwhile (errors of other connections go to the handler that was there).
    /// </summary>
    private static bool Grab(nint display, nuint root, byte keyCode, uint modifiers)
    {
        _grabbing = display;
        _grabErrors = 0;
        _previousHandler = XSetErrorHandler((nint)(delegate* unmanaged<nint, byte*, int>)&OnError);
        try
        {
            foreach (var locks in LockVariants)
            {
                _ = XGrabKey(display, keyCode, modifiers | locks, root, 0, GrabModeAsync, GrabModeAsync);
            }

            _ = XSync(display, 0);
        }
        finally
        {
            _ = XSetErrorHandler(_previousHandler);
        }

        if (_grabErrors == 0)
        {
            return true;
        }

        foreach (var locks in LockVariants)
        {
            _ = XUngrabKey(display, keyCode, modifiers | locks, root);
        }

        return false;
    }

    [UnmanagedCallersOnly]
    private static int OnError(nint display, byte* error)
    {
        if (*(nint*)(error + ErrorDisplayOffset) == _grabbing)
        {
            Interlocked.Increment(ref _grabErrors);
            return 0;
        }

        return _previousHandler == 0 ? 0 : ((delegate* unmanaged<nint, byte*, int>)_previousHandler)(display, error);
    }

    public void Dispose()
    {
        if (_thread is { } thread)
        {
            _stopping = true;
            Wake();
            if (thread.Join(TimeSpan.FromSeconds(1)))
            {
                _ = close(_wake[0]);
                _ = close(_wake[1]);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Returned;
    }

    [LibraryImport(LibX11)]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport(LibX11)]
    private static partial nuint XDefaultRootWindow(nint display);

    [LibraryImport(LibX11)]
    private static partial int XConnectionNumber(nint display);

    [LibraryImport(LibX11)]
    private static partial int XPending(nint display);

    [LibraryImport(LibX11)]
    private static partial int XNextEvent(nint display, byte* @event);

    [LibraryImport(LibX11)]
    private static partial int XSync(nint display, int discard);

    [LibraryImport(LibX11)]
    private static partial int XGrabKey(nint display, int keyCode, uint modifiers, nuint window, int ownerEvents, int pointerMode, int keyboardMode);

    [LibraryImport(LibX11)]
    private static partial int XUngrabKey(nint display, int keyCode, uint modifiers, nuint window);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint XStringToKeysym(string name);

    [LibraryImport(LibX11)]
    private static partial byte XKeysymToKeycode(nint display, nuint keysym);

    [LibraryImport(LibX11)]
    private static partial int XkbSetDetectableAutoRepeat(nint display, int detectable, int* supported);

    [LibraryImport(LibX11)]
    private static partial nint XSetErrorHandler(nint handler);

    [LibraryImport(LibC)]
    private static partial int pipe(int* ends);

    [LibraryImport(LibC)]
    private static partial int poll(PollFd* waits, nuint count, int timeout);

    [LibraryImport(LibC)]
    private static partial nint read(int fd, byte* buffer, nuint count);

    [LibraryImport(LibC)]
    private static partial nint write(int fd, byte* buffer, nuint count);

    [LibraryImport(LibC)]
    private static partial int close(int fd);
}
