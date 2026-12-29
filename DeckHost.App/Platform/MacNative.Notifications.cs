using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace DeckHost.App.Platform;

/// <summary>
/// Observing Cocoa notifications: an Objective-C class made at run time, whose one method hands the
/// notification to the observer's callback. AppKit delivers them on the main thread.
/// </summary>
internal static unsafe partial class MacNative
{
    private const string ObserverMethod = "deckHostNotified:";

    // NSNotificationSuspensionBehaviorDeliverImmediately: AppKit otherwise holds distributed notifications
    // back while DeckHost isn't the active app, which it never is when the screen locks.
    private const ulong DeliverImmediately = 4;

    private static readonly ConcurrentDictionary<IntPtr, Action<IntPtr>> Observers = new();

    private static readonly Lazy<IntPtr> ObserverClass = new(static () =>
    {
        var observerClass = objc_allocateClassPair(Class("NSObject"), "DeckHostNotificationObserver", 0);
        class_addMethod(observerClass, Selector(ObserverMethod), &OnNotification, "v@:@");
        objc_registerClassPair(observerClass);
        return observerClass;
    });

    /// <summary>Calls back with each NSNotification of this name from the workspace (apps, sleep).</summary>
    public static IDisposable ObserveWorkspace(string name, Action<IntPtr> notified) => Observe(WorkspaceCenter, name, notified, distributed: false);

    /// <summary>Calls back with each notification of this name that another program sends to all (the screen lock).</summary>
    public static IDisposable ObserveDistributed(string name, Action<IntPtr> notified) =>
        Observe(static () => Send(Class("NSDistributedNotificationCenter"), Selector("defaultCenter")), name, notified, distributed: true);

    /// <summary>(process id, executable name) of the app an NSWorkspaceDidActivateApplicationNotification is about.</summary>
    public static (int ProcessId, string Name)? AppOf(IntPtr notification)
    {
        var userInfo = Send(notification, Selector("userInfo"));
        var app = userInfo == IntPtr.Zero ? IntPtr.Zero : SendObject(userInfo, Selector("objectForKey:"), NativeString("NSWorkspaceApplicationKey"));
        return app == IntPtr.Zero ? null : (SendInt(app, Selector("processIdentifier")), AppName(app));
    }

    /// <summary>Sends a workspace notification to this process's own observers (tests).</summary>
    internal static void PostToWorkspace(string name)
    {
        RequireAppKit();
        var pool = objc_autoreleasePoolPush();
        try
        {
            SendTwo(WorkspaceCenter(), Selector("postNotificationName:object:"), NativeString(name), IntPtr.Zero);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    private static IntPtr WorkspaceCenter() => Send(Send(Class("NSWorkspace"), Selector("sharedWorkspace")), Selector("notificationCenter"));

    private static IntPtr NativeString(string value) => SendString(Class("NSString"), Selector("stringWithUTF8String:"), value);

    private static Observer Observe(Func<IntPtr> findCenter, string name, Action<IntPtr> notified, bool distributed)
    {
        RequireAppKit();
        var pool = objc_autoreleasePoolPush();
        try
        {
            var center = findCenter();
            var observer = Send(ObserverClass.Value, Selector("new"));
            Observers[observer] = notified;
            if (distributed)
            {
                AddDistributedObserver(center, Selector("addObserver:selector:name:object:suspensionBehavior:"), observer, Selector(ObserverMethod), NativeString(name), IntPtr.Zero, DeliverImmediately);
            }
            else
            {
                AddObserver(center, Selector("addObserver:selector:name:object:"), observer, Selector(ObserverMethod), NativeString(name), IntPtr.Zero);
            }

            return new Observer(center, observer);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnNotification(IntPtr self, IntPtr selector, IntPtr notification)
    {
        try
        {
            if (Observers.TryGetValue(self, out var notified))
            {
                notified(notification);
            }
        }
        catch (Exception ex)
        {
            // Nothing may escape into Cocoa.
            System.Diagnostics.Trace.WriteLine($"DeckHost: a macOS notification failed ({ex.Message}).");
        }
    }

    // The centers live as long as the process.
    private sealed class Observer(IntPtr center, IntPtr observer) : IDisposable
    {
        public void Dispose()
        {
            if (Observers.TryRemove(observer, out _))
            {
                SendObject(center, Selector("removeObserver:"), observer);
                Send(observer, Selector("release"));
            }
        }
    }

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr objc_allocateClassPair(IntPtr superclass, string name, nuint extraBytes);

    [LibraryImport(ObjC)]
    private static partial void objc_registerClassPair(IntPtr newClass);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial byte class_addMethod(IntPtr type, IntPtr selector, delegate* unmanaged<IntPtr, IntPtr, IntPtr, void> implementation, string types);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendTwo(IntPtr receiver, IntPtr selector, IntPtr first, IntPtr second);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void AddObserver(IntPtr center, IntPtr selector, IntPtr observer, IntPtr method, IntPtr name, IntPtr sender);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void AddDistributedObserver(IntPtr center, IntPtr selector, IntPtr observer, IntPtr method, IntPtr name, IntPtr sender, ulong suspensionBehavior);
}
