using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DeckHost.App.Platform;
using Tmds.DBus.Protocol;

namespace DeckHost.Tests;

/// <summary>Following the lock state and wake-ups through the system's events.</summary>
public sealed class SessionWatcherTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Test]
    public void LockedChanged_TheComputerLocksAndUnlocks_IsRaisedOncePerChange()
    {
        // Arrange
        var events = new FakeSessionEvents();
        var changes = new List<bool>();
        using var watcher = new SessionWatcher(events);
        watcher.LockedChanged += changes.Add;

        // Act
        foreach (var locked in new[] { false, true, true, false })
        {
            events.Report(locked);
        }

        // Assert
        Assert.That(changes, Is.EqualTo(new[] { true, false }));
    }

    [Test]
    public void IsLocked_TheStateIsNoLongerKnown_CountsAsUnlocked()
    {
        // Arrange
        var events = new FakeSessionEvents();
        using var watcher = new SessionWatcher(events);
        events.Report(true);

        // Act
        events.Report(null);

        // Assert
        Assert.That(watcher.IsLocked, Is.False);
    }

    [Test]
    public void Woke_AfterDispose_IsNotRaised()
    {
        // Arrange
        var events = new FakeSessionEvents();
        var woke = 0;
        var watcher = new SessionWatcher(events);
        watcher.Woke += () => woke++;
        events.WakeUp();
        watcher.Dispose();

        // Act
        events.WakeUp();

        // Assert
        Assert.That(woke, Is.EqualTo(1));
    }

    // ---------------------------------------------------------------- Windows

    [TestCase(0, true)]
    [TestCase(1, false)]
    [TestCase(-1, null)]
    public void ParseSessionInfo_WindowsSessionFlags_AreTheLockState(int flags, bool? expected)
    {
        // Arrange (level 1, padding, session id, session state, flags)
        int[] fields = [1, 0, 2, 0, flags, 0];

        // Act
        var locked = SessionWatcher.ParseSessionInfo(MemoryMarshal.AsBytes<int>(fields));

        // Assert
        Assert.That(locked, Is.EqualTo(expected));
    }

    [Test]
    [NonParallelizable]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void LockReported_WindowsSendsASessionChange_IsTheNewState()
    {
        // Arrange
        var warnings = new List<string>();
        var reported = new List<bool?>();
        using var events = new WindowsSessionEvents(warnings.Add);
        events.LockReported += reported.Add;
        events.Start();
        var window = events.Window;
        reported.Clear();

        // Act (as Windows does when the session locks and unlocks)
        SendMessageW(window, WindowsSessionEvents.WmSessionChange, WindowsSessionEvents.SessionLock, 0);
        SendMessageW(window, WindowsSessionEvents.WmSessionChange, WindowsSessionEvents.SessionUnlock, 0);

        // Assert
        Assert.That(warnings, Is.Empty, "Windows accepted the lock and power notifications");
        Assert.That(reported, Is.EqualTo(new bool?[] { true, false }));
    }

    [Test]
    [NonParallelizable]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void IsListening_ForegroundEventsOnWindows_TheHookIsAccepted()
    {
        // Act
        using var events = new WindowsForegroundEvents(static (_, _, _) => { });

        // Assert
        Assert.That(events.IsListening, Is.True);
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    // ---------------------------------------------------------------- macOS

    [Test]
    [NonParallelizable]
    [Platform("MacOsX")]
    [SupportedOSPlatform("macos")]
    public void Woke_TheWorkspaceSaysTheMacWokeUp_IsRaisedUntilDisposed()
    {
        // Arrange
        var woke = 0;
        var events = new MacSessionEvents();
        events.Woke += () => woke++;
        events.Start();

        // Act
        MacNative.PostToWorkspace(MacSessionEvents.DidWake);
        events.Dispose();
        MacNative.PostToWorkspace(MacSessionEvents.DidWake);

        // Assert
        Assert.That(woke, Is.EqualTo(1));
    }

    // ---------------------------------------------------------------- Linux

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public async Task LogindEvents_LockAndWakeUp_AreReported()
    {
        // Arrange
        using var bus = PrivateBus.Start();
        using var logind = await FakeLogind.StartAsync(bus.Address);
        string[] expected = ["locked False", "locked True", "woke"];
        var reported = new List<string>();
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var events = new LogindSessionEvents(bus.Address, message => Assert.Fail(message));
        void Note(string what)
        {
            reported.Add(what);
            if (reported.Count == expected.Length)
            {
                all.TrySetResult();
            }
        }

        events.LockReported += locked => Note($"locked {locked}");
        events.Woke += () => Note("woke");
        await events.StartAsync();

        // Act
        logind.SendLockedHint(true);
        logind.SendPrepareForSleep(true);
        logind.SendPrepareForSleep(false);

        // Assert
        await Task.WhenAny(all.Task, Task.Delay(Patience));
        Assert.That(reported, Is.EqualTo(expected));
    }

    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public async Task StartAsync_ABusWithoutLogind_WarnsAndCarriesOn()
    {
        // Arrange
        using var bus = PrivateBus.Start();
        var warnings = new List<string>();
        using var events = new LogindSessionEvents(bus.Address, warnings.Add);

        // Act
        await events.StartAsync();

        // Assert
        Assert.That(warnings, Has.Count.EqualTo(1));
    }

    private sealed class FakeSessionEvents : ISessionEvents
    {
        public event Action<bool?>? LockReported;

        public event Action? Woke;

        public void Start()
        {
        }

        public void Report(bool? locked) => LockReported?.Invoke(locked);

        public void WakeUp() => Woke?.Invoke();

        public void Dispose()
        {
        }
    }

    /// <summary>A D-Bus daemon of the test's own.</summary>
    private sealed class PrivateBus(Process daemon, string address) : IDisposable
    {
        public string Address { get; } = address;

        public static PrivateBus Start()
        {
            if (!ExternalTool.Exists("dbus-daemon"))
            {
                Assert.Ignore("dbus-daemon isn't installed.");
            }

            var start = new ProcessStartInfo("dbus-daemon", ["--session", "--nofork", "--print-address"]) { RedirectStandardOutput = true };
            var daemon = Process.Start(start)!;
            return new PrivateBus(daemon, daemon.StandardOutput.ReadLine()!);
        }

        public void Dispose()
        {
            daemon.Kill();
            daemon.Dispose();
        }
    }

    /// <summary>Answers and signals as logind does, for one unlocked session.</summary>
    private sealed class FakeLogind(DBusConnection connection) : IPathMethodHandler, IDisposable
    {
        private const string SessionPath = "/org/freedesktop/login1/session/_31";

        public string Path => LogindSessionEvents.ManagerPath;

        public bool HandlesChildPaths => true;

        public static async Task<FakeLogind> StartAsync(string address)
        {
            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            var logind = new FakeLogind(connection);
            connection.AddMethodHandler(logind);
            await connection.RequestNameAsync(LogindSessionEvents.Service);
            return logind;
        }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.Request.MemberAsString == "GetSession")
            {
                using var reply = context.CreateReplyWriter("o");
                reply.WriteObjectPath(SessionPath);
                context.Reply(reply.CreateMessage());
            }
            else if (context.Request.MemberAsString == "Get")
            {
                using var reply = context.CreateReplyWriter("v");
                reply.WriteVariantBool(false);
                context.Reply(reply.CreateMessage());
            }

            return ValueTask.CompletedTask;
        }

        public void SendPrepareForSleep(bool start)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteSignalHeader(null, LogindSessionEvents.ManagerPath, LogindSessionEvents.ManagerInterface, "PrepareForSleep", "b");
            writer.WriteBool(start);
            connection.TrySendMessage(writer.CreateMessage());
        }

        public void SendLockedHint(bool locked)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteSignalHeader(null, SessionPath, LogindSessionEvents.PropertiesInterface, "PropertiesChanged", "sa{sv}as");
            writer.WriteString(LogindSessionEvents.SessionInterface);
            writer.WriteDictionary(new Dictionary<string, VariantValue> { [LogindSessionEvents.LockedHint] = locked });
            writer.WriteArray(Array.Empty<string>());
            connection.TrySendMessage(writer.CreateMessage());
        }

        public void Dispose() => connection.Dispose();
    }
}

/// <summary>What the focused-app events turn into.</summary>
public sealed class ForegroundAppWatcherTests
{
    private const int App = -1;

    [Test]
    public void IsNews_TheSameAppAndTitleAgain_IsNot()
    {
        // Arrange
        using var watcher = new ForegroundAppWatcher();
        watcher.IsNews(App, "Inbox");

        // Act
        var news = watcher.IsNews(App, "Inbox");

        // Assert
        Assert.That(news, Is.False);
    }

    [Test]
    public void IsNews_AnotherTitleOfTheSameApp_Is()
    {
        // Arrange
        using var watcher = new ForegroundAppWatcher();
        watcher.IsNews(App, "Inbox");

        // Act
        var news = watcher.IsNews(App, "Drafts");

        // Assert
        Assert.That(news, Is.True);
    }

    [Test]
    public void IsNews_BackToTheAppFromBeforeDeckHost_IsAgain()
    {
        // Arrange
        using var watcher = new ForegroundAppWatcher();
        watcher.IsNews(App, "Inbox");

        // Act
        var deckHost = watcher.IsNews(Environment.ProcessId, "DeckHost");
        var news = watcher.IsNews(App, "Inbox");

        // Assert
        Assert.That(deckHost, Is.False, "DeckHost's own window never counts");
        Assert.That(news, Is.True);
    }
}
