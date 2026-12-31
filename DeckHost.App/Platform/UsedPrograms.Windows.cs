using Microsoft.Win32;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>
/// Windows: the shortcuts of the Start menu and the taskbar, and how often each was started, which Windows counts for
/// its own Start menu (UserAssist). Apps from the Store have no shortcut; Windows starts them by their id.
/// </summary>
internal static partial class UsedPrograms
{
    internal const string StoreAppPrefix = @"shell:AppsFolder\";
    private const string LinkSuffix = ".lnk";
    private const string UserAssist = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
    private const string TaskbarFolder = @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar";

    /// <summary>What Windows counts in: programs, and shortcuts.</summary>
    private static readonly string[] Counts = ["{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}", "{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}"];

    // The value of a count, since Windows 7: runs at 4, the time of the last one at 60.
    private const int RunsAt = 4;
    private const int LastRunAt = 60;
    private const int CountLength = 72;

    private const int IconOnly = 0x4; // SIIGBF_ICONONLY
    private const int StoreIconSize = 128;

    [SupportedOSPlatform("windows")]
    private static List<ProgramUse> OnWindows() => OnShellThread(static () =>
    {
        var start = new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms }.SelectMany(static folder => LinksIn(Environment.GetFolderPath(folder), deep: true));
        var pinned = LinksIn(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), TaskbarFolder), deep: false);
        var programs = start.Select(static link => (Link: link, IsPinned: false))
            .Concat(pinned.Select(static link => (Link: link, IsPinned: true)))
            .Select(static item => (item.Link, item.IsPinned, Path: ProgramOfLink(item.Link)))
            .Where(static item => item.Path is not null)
            .Select(static item => (item.IsPinned, Program: new UsedProgram(Path.GetFileNameWithoutExtension(item.Link), item.Path!)));
        return CombineUse(programs, ReadCounts(), StoreApp);
    }) ?? [];

    /// <summary>What Windows counted for one program: its path, a shortcut's path or an app's id.</summary>
    internal sealed record WindowsCount(string Name, int Runs, DateTimeOffset? LastUsed);

    /// <summary>
    /// Brings the shortcuts and the counts together (pure). Starting a shortcut counts for the shortcut and for its program,
    /// so the highest one says how often; a program that no shortcut leads to (an installer) isn't offered.
    /// </summary>
    /// <param name="storeApp">The app with an id such as <c>Microsoft.WindowsTerminal_8wekyb3d8bbwe!App</c>, or null.</param>
    internal static List<ProgramUse> CombineUse(IEnumerable<(bool IsPinned, UsedProgram Program)> programs, IEnumerable<WindowsCount> counts, Func<string, UsedProgram?> storeApp)
    {
        var uses = programs.GroupBy(static item => item.Program.Path, StringComparer.OrdinalIgnoreCase)
            .Select(static same => new ProgramUse(same.First().Program, IsPinned: same.Any(static item => item.IsPinned)))
            .ToList();
        foreach (var count in counts.Where(static count => count.Runs > 0))
        {
            var isLink = count.Name.EndsWith(LinkSuffix, StringComparison.OrdinalIgnoreCase);
            var name = isLink ? count.Name.Split('\\')[^1][..^LinkSuffix.Length] : count.Name;
            var index = uses.FindIndex(use => string.Equals(use.Program.Path, count.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(use.Program.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                var use = uses[index];
                uses[index] = use with
                {
                    Runs = Math.Max(use.Runs, count.Runs),
                    LastUsed = use.LastUsed is { } last && (count.LastUsed is null || last > count.LastUsed) ? last : count.LastUsed,
                };
            }
            else if (!isLink && count.Name.Contains('!') && storeApp(count.Name) is { } app)
            {
                uses.Add(new ProgramUse(app, count.Runs, count.LastUsed));
            }
        }

        return uses;
    }

    private static IEnumerable<string> LinksIn(string folder, bool deep) => folder.Length > 0 && Directory.Exists(folder)
        ? Directory.EnumerateFiles(folder, "*" + LinkSuffix, new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true })
        : [];

    [SupportedOSPlatform("windows")]
    private static List<WindowsCount> ReadCounts()
    {
        var counts = new List<WindowsCount>();
        foreach (var id in Counts)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"{UserAssist}\{id}\Count");
                foreach (var name in key?.GetValueNames() ?? [])
                {
                    if (key!.GetValue(name) is byte[] value && ReadCount(name, value, KnownFolder) is { } count)
                    {
                        counts.Add(count);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Without the counts, what is pinned or open is still offered.
            }
        }

        return counts;
    }

    /// <summary>One count (pure): the name is written in ROT13 and may start with the id of a folder.</summary>
    internal static WindowsCount? ReadCount(string name, ReadOnlySpan<byte> value, Func<Guid, string?> knownFolder)
    {
        if (value.Length < CountLength)
        {
            return null;
        }

        var plain = string.Concat(name.Select(Rot13));
        if (plain.StartsWith('{') && plain.IndexOf('}') is > 0 and var end && Guid.TryParse(plain[..(end + 1)], out var id))
        {
            if (knownFolder(id) is not { } folder)
            {
                return null;
            }

            plain = folder + plain[(end + 1)..];
        }

        var time = BinaryPrimitives.ReadInt64LittleEndian(value[LastRunAt..]);
        return new WindowsCount(
            plain,
            BinaryPrimitives.ReadInt32LittleEndian(value[RunsAt..]),
            time > 0 && time < DateTime.MaxValue.ToFileTimeUtc() ? DateTimeOffset.FromFileTime(time) : null);
    }

    private static char Rot13(char letter) => letter switch
    {
        >= 'a' and <= 'z' => (char)('a' + ((letter - 'a' + 13) % 26)),
        >= 'A' and <= 'Z' => (char)('A' + ((letter - 'A' + 13) % 26)),
        _ => letter,
    };

    [SupportedOSPlatform("windows")]
    private static string? KnownFolder(Guid id)
    {
        var result = SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var text);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(text) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    /// <summary>
    /// What Launch App starts for a shortcut: its program, whose name also says whether it runs, or the shortcut itself when it has
    /// arguments (Discord's starts an updater) or doesn't say. Null when it leads to something else: a manual, a website.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static string? ProgramOfLink(string link)
    {
        try
        {
            var shortcut = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)shortcut).Load(link, 0);
                var target = new StringBuilder(MaxPath);
                shortcut.GetPath(target, target.Capacity, IntPtr.Zero, 0);
                var arguments = new StringBuilder(MaxArguments);
                shortcut.GetArguments(arguments, arguments.Capacity);
                return PickTarget(link, target.ToString(), arguments.ToString(), File.Exists);
            }
            finally
            {
                Marshal.FinalReleaseComObject(shortcut);
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>The choice in <see cref="ProgramOfLink"/> (pure).</summary>
    internal static string? PickTarget(string link, string target, string arguments, Func<string, bool> exists)
    {
        if (target.Length == 0)
        {
            return link;
        }

        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !exists(target))
        {
            return null;
        }

        return arguments.Trim().Length == 0 ? target : link;
    }

    /// <summary>An app from the Store by its id, with the name Windows shows; null when it isn't in the Start menu.</summary>
    [SupportedOSPlatform("windows")]
    internal static UsedProgram? StoreApp(string id)
    {
        var path = StoreAppPrefix + id;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out var item) != 0)
        {
            return null;
        }

        try
        {
            if (((IShellItem)item).GetDisplayName(0, out var text) != 0)
            {
                return null;
            }

            var name = Marshal.PtrToStringUni(text);
            Marshal.FreeCoTaskMem(text);
            return string.IsNullOrWhiteSpace(name) ? null : new UsedProgram(name, path);
        }
        finally
        {
            Marshal.FinalReleaseComObject(item);
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsIcon(UsedProgram program) =>
        program.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && AppIcons.ForWindows(program.Path, FileNameFor(program.Name)) is { } icon
            ? icon
            : OnShellThread(() => AppIcons.Keep(ShellIcon(program.Path), FileNameFor(program.Name)));

    /// <summary>The icon the Start menu shows for a shortcut or an app, as PNG.</summary>
    [SupportedOSPlatform("windows")]
    internal static byte[]? ShellIcon(string path)
    {
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var item) != 0)
        {
            return null;
        }

        try
        {
            return ((IShellItemImageFactory)item).GetImage(new ImageSize { Width = StoreIconSize, Height = StoreIconSize }, IconOnly, out var bitmap) == 0
                ? AppIcons.EncodeAndDelete(bitmap)
                : null;
        }
        finally
        {
            Marshal.FinalReleaseComObject(item);
        }
    }

    /// <summary>Runs something on a thread of the kind the Windows shell's objects are made for.</summary>
    [SupportedOSPlatform("windows")]
    internal static T? OnShellThread<T>(Func<T?> work)
        where T : class
    {
        T? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
            {
                // Nothing to offer then.
            }
        })
        { IsBackground = true, Name = "Programs" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private const int MaxPath = 1024;
    private const int MaxArguments = 2048;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid type, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageSize
    {
        public int Width;
        public int Height;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(ImageSize size, int flags, out IntPtr bitmap);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr bindContext, in Guid handler, in Guid type, out IntPtr result);

        [PreserveSig]
        int GetParent(out IntPtr parent);

        [PreserveSig]
        int GetDisplayName(uint kind, out IntPtr name);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLink;

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, IntPtr findData, uint flags);

        void GetIDList(out IntPtr list);

        void SetIDList(IntPtr list);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int length);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int length);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int length);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out short hotkey);

        void SetHotkey(short hotkey);

        void GetShowCmd(out int show);

        void SetShowCmd(int show);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, out int index);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
