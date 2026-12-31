using DeckHost.Contracts.Models;
using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DeckHost.App.Platform;

/// <summary>Application settings (start at sign-in, tray behavior), stored in <c>%AppData%/DeckHost/settings.json</c>.</summary>
/// <param name="CloseToTray">
/// On by default where a tray icon is always available (Windows, macOS). Linux desktops without a
/// status-notifier tray (plain GNOME) would leave no way back to a hidden window, so it starts off there.
/// </param>
/// <param name="CheckForUpdates">Check GitHub for a new DeckHost release now and then.</param>
/// <param name="IncludePrereleases">Offer pre-releases too; by default only to someone running one.</param>
/// <param name="SkippedVersion">A release the user chose to skip: not announced again (a newer one is).</param>
/// <param name="ShowDebugPanel">Show the debug panel next to the editor (control capabilities, runtime connection and log).</param>
/// <param name="CrashesSeenUntil">Crash reports up to this time were shown to the user (newer ones are offered on start).</param>
/// <param name="OfferCrashReports">After a crash, offer to report it on the next start (nothing is ever sent without asking).</param>
/// <param name="WelcomeShown">The welcome guide was shown (it opens by itself on the first start only).</param>
/// <param name="AutoUpdatePlugins">Install plugin updates from the store catalogs by themselves.</param>
/// <param name="InstallUpdatesAutomatically">Download a new DeckHost in the background and install it when DeckHost closes.</param>
/// <param name="OnlyCompatibleActions">The action list shows only the actions made for the selected control.</param>
/// <param name="DeviceSimulator">Developer option: let device simulator windows connect (More → Device simulator).</param>
/// <param name="CollapsedPluginSections">The sections of the Plugins page the user opened (<c>open:…</c>; the ids without it are from versions whose sections were open at first).</param>
/// <param name="DesktopDeckOnTop">The desktop deck window stays on top of other windows.</param>
/// <param name="DesktopDeckDevice">The device the desktop deck shows (null: the Web Deck).</param>
/// <param name="TrayNoticeShown">The user was told once that closing the window keeps DeckHost running in the tray.</param>
/// <param name="FollowInProfileList">The profile list opens the levels above the page or folder on the canvas, and closes them again.</param>
/// <param name="HoverOpenSeconds">How long a dragged control rests on a page in the list, New page, a Folder key or Back before it opens (<c>HoverToOpen</c>; 0.5–10 s).</param>
/// <param name="LastSeenVersion">The DeckHost version (without build metadata) last started: a newer one opens What's new once (null: none yet, a fresh install).</param>
/// <param name="WhenLocked">What the devices do while the computer is locked (<see cref="LockedDeckModes"/>).</param>
/// <param name="LockBackground">What the keys show while the computer is locked, with <see cref="LockedDeckModes.Background"/>.</param>
/// <param name="SleepAfterMinutes">A device nobody used for this many minutes goes dark until it is used again (0: never).</param>
/// <param name="DimAfterMinutes">A device nobody used for this many minutes dims (0: never).</param>
/// <param name="DimPercent">How bright a dimmed device stays, as a share of its own brightness.</param>
/// <param name="LockBacklight">How bright the lock background is, as a share of the device's own brightness.</param>
/// <param name="WorkflowGuideShown">The workflow editor's guide was shown (it opens by itself the first time only).</param>
public sealed record AppSettingsData(
    bool StartMinimized = true,
    bool? CloseToTray = null,
    bool CheckForUpdates = true,
    bool? IncludePrereleases = null,
    string? SkippedVersion = null,
    DateTimeOffset? LastUpdateCheck = null,
    bool ShowDebugPanel = false,
    DateTimeOffset? CrashesSeenUntil = null,
    bool OfferCrashReports = true,
    bool WelcomeShown = false,
    string Theme = AppTheme.Dark,
    bool AutoUpdatePlugins = false,
    bool InstallUpdatesAutomatically = false,
    bool DeviceSimulator = false,
    bool OnlyCompatibleActions = false,
    string[]? CollapsedPluginSections = null,
    bool DesktopDeckOnTop = true,
    string? DesktopDeckDevice = null,
    bool TrayNoticeShown = false,
    string? LastSeenVersion = null,
    double HoverOpenSeconds = 3,
    string WhenLocked = LockedDeckModes.Off,
    ProfileBackground? LockBackground = null,
    int SleepAfterMinutes = 0,
    int DimAfterMinutes = 0,
    int DimPercent = DeckHost.Core.Models.IdleBehavior.DefaultDimPercent,
    int LockBacklight = 100,
    bool SystemTitleBar = false,
    bool FollowInProfileList = true,
    bool WorkflowGuideShown = false)
{
    /// <summary>The lowest dimmed brightness offered: darker than this is what turning off is for.</summary>
    public const int MinimumBacklight = 5;

    /// <summary>What a device does while nobody uses it, as the host wants it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DeckHost.Core.Models.IdleBehavior IdleBehavior =>
        new(Minutes(DimAfterMinutes), Math.Clamp(DimPercent, MinimumBacklight, 100), Minutes(SleepAfterMinutes));

    private static TimeSpan? Minutes(int minutes) => minutes > 0 ? TimeSpan.FromMinutes(minutes) : null;

    public bool KeepsRunningInTray => CloseToTray ?? !OperatingSystem.IsLinux();

    /// <summary>The language DeckHost is shown in: a code (<c>de</c>), or <c>system</c> (used from the next start).</summary>
    public string Language { get; init; } = Localization.Languages.System;

    /// <summary>Look new USB devices up in the list of devices other people taught DeckHost.</summary>
    public bool RecognizeSharedDevices { get; init; } = true;

    /// <summary>The shared devices the user said no to, by their id.</summary>
    public string[]? RefusedSharedDevices { get; init; }
}

/// <summary>DeckHost's look: dark (as designed), light, or the system's choice.</summary>
public static class AppTheme
{
    public const string Dark = "dark";
    public const string Light = "light";
    public const string System = "system";

    public static Avalonia.Styling.ThemeVariant ToVariant(string? theme) => theme switch
    {
        Light => Avalonia.Styling.ThemeVariant.Light,
        System => Avalonia.Styling.ThemeVariant.Default,
        _ => Avalonia.Styling.ThemeVariant.Dark,
    };
}

public static class AppSettings
{
    /// <summary>Passed by the sign-in entry, so DeckHost knows it was started at sign-in.</summary>
    public const string StartupArgument = "--startup";

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "DeckHost";
    private const string MacLaunchAgentLabel = "app.deckhost.DeckHost";

    private static string LinuxAutostartPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config ? config : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart",
        "deckhost.desktop");

    private static string MacLaunchAgentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", MacLaunchAgentLabel + ".plist");

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "settings.json");

    public static bool CanStartAtLogin =>
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && Environment.ProcessPath is not null;

    public static AppSettingsData Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<AppSettingsData>(File.ReadAllText(SettingsPath)) ?? new AppSettingsData();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new AppSettingsData();
    }

    public static void Save(AppSettingsData settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Whether this user's sign-in starts DeckHost (Windows Run key, XDG autostart entry or macOS LaunchAgent).</summary>
    public static bool IsStartAtLoginEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) is string command && command.Length > 0;
        }

        if (OperatingSystem.IsLinux())
        {
            return File.Exists(LinuxAutostartPath);
        }

        return OperatingSystem.IsMacOS() && File.Exists(MacLaunchAgentPath);
    }

    /// <summary>Adds or removes DeckHost's sign-in entry for the current user (no admin rights needed).</summary>
    public static void SetStartAtLogin(bool enabled)
    {
        // From an AppImage the process lives in a temporary mount: start the file the user has. A
        // Velopack install on Windows: its launcher, whose path survives updates (current\ is replaced).
        var exe = AppImage.Path ?? AppUpdater.StableLauncher ?? Environment.ProcessPath;
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (enabled && exe is not null)
            {
                key.SetValue(RunValueName, $"\"{exe}\" {StartupArgument}");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            WriteOrDelete(LinuxAutostartPath, enabled && exe is not null ? LinuxAutostartEntry(exe) : null);
        }
        else if (OperatingSystem.IsMacOS())
        {
            WriteOrDelete(MacLaunchAgentPath, enabled && exe is not null ? MacLaunchAgent(exe) : null);
        }
    }

    /// <summary>
    /// Points start at sign-in at this DeckHost again: turned on by <paramref name="migration"/> (the old
    /// setup's uninstaller removed it), or rewritten when it names another program (the install moved).
    /// </summary>
    internal static void RepairStartAtLogin(MigrationNote? migration)
    {
        try
        {
            if (migration?.StartAtLogin == true || (IsStartAtLoginEnabled() && !StartAtLoginPointsHere()))
            {
                SetStartAtLogin(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Left as it is; the setting can be turned on again by hand.
        }
    }

    private static bool StartAtLoginPointsHere()
    {
        var exe = AppImage.Path ?? AppUpdater.StableLauncher ?? Environment.ProcessPath;
        if (exe is null)
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) is string command && command.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }

        var entry = OperatingSystem.IsLinux() ? LinuxAutostartPath : MacLaunchAgentPath;
        return !File.Exists(entry) || File.ReadAllText(entry).Contains(exe, StringComparison.Ordinal);
    }

    /// <summary>An XDG autostart entry (freedesktop.org Desktop Entry).</summary>
    internal static string LinuxAutostartEntry(string exe) => $"""
        [Desktop Entry]
        Type=Application
        Name=DeckHost
        Comment=Control surface host
        Exec="{exe.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}" {StartupArgument}
        Terminal=false
        X-GNOME-Autostart-enabled=true

        """;

    /// <summary>
    /// A LaunchAgent that starts DeckHost at sign-in. Inside an app bundle it opens the bundle,
    /// so macOS treats it as the app (Dock, permissions) rather than as a bare program.
    /// </summary>
    internal static string MacLaunchAgent(string exe)
    {
        var bundleEnd = exe.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal);
        string[] arguments = bundleEnd > 0
            ? ["/usr/bin/open", "-a", exe[..(bundleEnd + 4)], "--args", StartupArgument]
            : [exe, StartupArgument];
        var items = string.Concat(arguments.Select(argument => $"\n        <string>{System.Security.SecurityElement.Escape(argument)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{MacLaunchAgentLabel}</string>
                <key>ProgramArguments</key>
                <array>{items}
                </array>
                <key>RunAtLoad</key>
                <true/>
            </dict>
            </plist>

            """;
    }

    private static void WriteOrDelete(string path, string? content)
    {
        if (content is null)
        {
            File.Delete(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
