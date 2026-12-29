using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeckHost.App.Platform;

/// <summary>The Windows side of <see cref="AppVolume"/>: Core Audio sessions, the ones the volume mixer lists.</summary>
internal static partial class AppVolume
{
    private const int DataFlowRender = 0;
    private const int DeviceStateActive = 1;
    private const int ClsCtxAll = 0x17;
    private const int SessionExpired = 2;
    private const int Ok = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int MaxPathLength = 1024;
    private const string SystemSounds = "System sounds";

    /// <summary>Name and icon per program file: reading them opens the file.</summary>
    private static readonly Dictionary<string, (string Name, string? Icon)> Programs = new(StringComparer.OrdinalIgnoreCase);

    [SupportedOSPlatform("windows")]
    private static List<AudioStream>? ReadWindows()
    {
        try
        {
            return UseSessions(static sessions => sessions.ConvertAll(static session => session.Stream));
        }
        catch (Exception ex) when (IsAudioFailure(ex))
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<AudioStream> ChangeWindows(string app, Func<AudioApp, (double Level, bool Muted)> change) => UseSessions(sessions =>
    {
        var streams = sessions.ConvertAll(static session => session.Stream);
        if (Find(Merge(streams), app) is not { } target)
        {
            return streams;
        }

        var (level, muted) = change(target);
        var context = Guid.Empty;
        for (var i = 0; i < sessions.Count; i++)
        {
            if (IsOf(streams[i], target))
            {
                Marshal.ThrowExceptionForHR(sessions[i].Volume.SetMasterVolume((float)level, ref context));
                Marshal.ThrowExceptionForHR(sessions[i].Volume.SetMute(muted, ref context));
                streams[i] = streams[i] with { Level = level, Muted = muted };
            }
        }

        return streams;
    });

    private static bool IsAudioFailure(Exception ex) =>
        ex is COMException or InvalidCastException or InvalidComObjectException or NotSupportedException or UnauthorizedAccessException;

    /// <summary>Hands every live session of every active playback device to <paramref name="use"/> and releases them after it.</summary>
    [SupportedOSPlatform("windows")]
    private static T UseSessions<T>(Func<List<(AudioStream Stream, ISimpleAudioVolume Volume)>, T> use)
    {
        var owned = new List<object?>();
        try
        {
            // Every device: an app can play on another one than the default (Settings → Sound → Volume mixer).
            var enumerator = new SystemVolume.MMDeviceEnumerator();
            owned.Add(enumerator);
            Marshal.ThrowExceptionForHR(((SystemVolume.IMMDeviceEnumerator)(object)enumerator).EnumAudioEndpoints(DataFlowRender, DeviceStateActive, out var found));
            owned.Add(found);
            var devices = (IMMDeviceCollection)found!;
            Marshal.ThrowExceptionForHR(devices.GetCount(out var deviceCount));

            var sessions = new List<(AudioStream, ISimpleAudioVolume)>();
            for (var i = 0u; i < deviceCount; i++)
            {
                if (devices.Item(i, out var device) >= Ok && device is not null)
                {
                    owned.Add(device);
                    AddSessions((SystemVolume.IMMDevice)device, sessions, owned);
                }
            }

            return use(sessions);
        }
        finally
        {
            for (var i = owned.Count - 1; i >= 0; i--)
            {
                SystemVolume.Release(owned[i]);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AddSessions(SystemVolume.IMMDevice device, List<(AudioStream, ISimpleAudioVolume)> sessions, List<object?> owned)
    {
        var managerId = typeof(IAudioSessionManager2).GUID;
        if (device.Activate(ref managerId, ClsCtxAll, IntPtr.Zero, out var activated) < Ok)
        {
            // Unplugged meanwhile, or a device without sessions.
            return;
        }

        owned.Add(activated);
        if (activated is not IAudioSessionManager2 manager || manager.GetSessionEnumerator(out var listed) < Ok)
        {
            return;
        }

        owned.Add(listed);
        if (listed is not IAudioSessionEnumerator list || list.GetCount(out var count) < Ok)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            if (list.GetSession(i, out var session) < Ok)
            {
                continue;
            }

            owned.Add(session);
            if (session is IAudioSessionControl2 control && session is ISimpleAudioVolume volume &&
                control.GetState(out var state) >= Ok && state != SessionExpired &&
                volume.GetMasterVolume(out var level) >= Ok && volume.GetMute(out var muted) >= Ok &&
                Describe(control) is { } app)
            {
                sessions.Add((new AudioStream(string.Empty, app.Id, app.Name, Math.Clamp(level, 0f, 1f), muted, app.Icon), volume));
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static (string Id, string Name, string? Icon)? Describe(IAudioSessionControl2 control)
    {
        if (control.IsSystemSoundsSession() == Ok)
        {
            return (SystemSounds, SystemSounds, null);
        }

        // A session of several processes answers with a success code and the first one's id.
        if (control.GetProcessId(out var processId) < Ok || processId == 0 || ProgramOf(processId) is not { } path)
        {
            return null;
        }

        var id = Path.GetFileNameWithoutExtension(path);
        if (!Programs.TryGetValue(path, out var program))
        {
            program = (ProductName(path) ?? id, AppIcons.ForWindows(path, id));
            Programs[path] = program;
        }

        return (id, program.Name, program.Icon);
    }

    /// <summary>The file's description, which the Task Manager shows too ("Google Chrome").</summary>
    private static string? ProductName(string path)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            return string.IsNullOrEmpty(description) ? null : description;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static string? ProgramOf(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var path = new char[MaxPathLength];
            var length = (uint)path.Length;
            return QueryFullProcessImageNameW(process, 0, path, ref length) ? new string(path, 0, (int)length) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] path, ref uint length);

    // Only the methods used are named with their types; the others keep their place in the vtable.

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int Item(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object? device);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig]
        int GetAudioSessionControl(IntPtr sessionId, uint streamFlags, out IntPtr session);

        [PreserveSig]
        int GetSimpleAudioVolume(IntPtr sessionId, uint streamFlags, out IntPtr volume);

        [PreserveSig]
        int GetSessionEnumerator([MarshalAs(UnmanagedType.IUnknown)] out object? sessions);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig]
        int GetState(out int state);

        [PreserveSig]
        int GetDisplayName(out IntPtr name);

        [PreserveSig]
        int SetDisplayName(IntPtr name, IntPtr eventContext);

        [PreserveSig]
        int GetIconPath(out IntPtr path);

        [PreserveSig]
        int SetIconPath(IntPtr path, IntPtr eventContext);

        [PreserveSig]
        int GetGroupingParam(out Guid grouping);

        [PreserveSig]
        int SetGroupingParam(IntPtr grouping, IntPtr eventContext);

        [PreserveSig]
        int RegisterAudioSessionNotification(IntPtr notifications);

        [PreserveSig]
        int UnregisterAudioSessionNotification(IntPtr notifications);

        [PreserveSig]
        int GetSessionIdentifier(out IntPtr identifier);

        [PreserveSig]
        int GetSessionInstanceIdentifier(out IntPtr identifier);

        [PreserveSig]
        int GetProcessId(out uint processId);

        /// <summary>S_OK for the system sounds, S_FALSE for an app.</summary>
        [PreserveSig]
        int IsSystemSoundsSession();
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig]
        int SetMasterVolume(float level, ref Guid eventContext);

        [PreserveSig]
        int GetMasterVolume(out float level);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
