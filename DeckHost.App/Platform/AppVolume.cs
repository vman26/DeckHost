using DeckHost.Contracts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.Platform;

/// <summary>An app that has a sound stream, with one volume for all of its streams.</summary>
/// <param name="Id">The process name without .exe, as <see cref="ForegroundAppWatcher"/> reports it.</param>
/// <param name="Name">The name people know it by ("Google Chrome").</param>
/// <param name="Level">0..1, relative to the system volume.</param>
/// <param name="IconPath">A picture of the app's icon, when one was found; path data for an entry of the system.</param>
internal sealed record AudioApp(string Id, string Name, double Level, bool Muted, string? IconPath = null);

/// <summary>One sound stream of an app (a browser has several). <paramref name="Handle"/> is the system's own id.</summary>
internal sealed record AudioStream(string Handle, string Id, string Name, double Level, bool Muted, string? IconPath = null);

/// <summary>
/// The volume of each app, as in the Windows volume mixer: Core Audio sessions on every active
/// playback device on Windows, pactl's sink inputs on Linux (PulseAudio, and PipeWire through its
/// PulseAudio service). macOS has no volume per app.
/// The list starts with the master volume, so that it can be told from the system's own sounds.
/// <para>
/// Changing and <see cref="Refresh"/> block, so they stay off the host worker. <see cref="Read"/>
/// is for rendering: it answers with the last reading and refreshes an old one in the background.
/// </para>
/// </summary>
internal static partial class AppVolume
{
    /// <summary>Linux cuts a process name (what the focused app is known by) to this length.</summary>
    private const int LinuxProcessNameLength = 15;

    /// <summary>The volume of everything together, listed as if it were an app.</summary>
    internal const string MasterId = "Master volume";

    /// <summary>The sounds Windows makes itself. The id is saved with keys and hidden apps, so it keeps its older name.</summary>
    internal const string AlertsId = "System sounds";

    private const string AlertsName = "Alert sounds";

    private static readonly TimeSpan MaxAge = TimeSpan.FromMilliseconds(900);

    /// <summary>Held while talking to the system, so a reading from before a change can't replace the one after it.</summary>
    private static readonly Lock Gate = new();

    private static IReadOnlyList<AudioApp>? s_apps;
    private static long s_readAt = long.MinValue / 2;
    private static int s_refreshing;

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    private static bool IsFresh => Environment.TickCount64 - Volatile.Read(ref s_readAt) <= MaxAge.TotalMilliseconds;

    /// <summary>The apps with a sound stream at the last reading; null before the first one or when they can't be read.</summary>
    public static IReadOnlyList<AudioApp>? Read()
    {
        if (IsSupported && !IsFresh && Interlocked.Exchange(ref s_refreshing, 1) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    Refresh();
                }
                finally
                {
                    Volatile.Write(ref s_refreshing, 0);
                }
            });
        }

        return Volatile.Read(ref s_apps);
    }

    /// <summary>Reads the apps now, unless that just happened. Blocking.</summary>
    public static IReadOnlyList<AudioApp>? Refresh()
    {
        lock (Gate)
        {
            if (!IsFresh)
            {
                var streams = OperatingSystem.IsWindows() ? ReadWindows() : OperatingSystem.IsLinux() ? ReadLinux() : null;
                Remember(streams, SystemVolume.Refresh());
            }

            return s_apps;
        }
    }

    /// <summary>
    /// Changes the volume of the app called <paramref name="app"/> (see <see cref="Find"/>) on all of
    /// its streams: <paramref name="change"/> gets its state and returns the new one. False when the
    /// app has no sound stream now. Blocking.
    /// </summary>
    public static bool Change(string app, Func<AudioApp, (double Level, bool Muted)> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (Gate)
        {
            if (string.Equals(app, MasterId, StringComparison.OrdinalIgnoreCase))
            {
                return ChangeMaster(change);
            }

            var streams = OperatingSystem.IsWindows() ? ChangeWindows(app, change)
                : OperatingSystem.IsLinux() ? ChangeLinux(app, change)
                : throw new PlatformNotSupportedException(T("macOS has no volume per app."));
            Remember(streams, SystemVolume.Refresh());
            return Find(s_apps, app) is not null;
        }
    }

    private static bool ChangeMaster(Func<AudioApp, (double Level, bool Muted)> change)
    {
        if (SystemVolume.Refresh() is not { } now)
        {
            return false;
        }

        var (level, muted) = change(Master(now));
        SystemVolume.Set(level, muted);
        Volatile.Write(ref s_apps, WithMaster((s_apps ?? []).Where(static app => app.Id != MasterId), (level, muted)));
        return true;
    }

    private static AudioApp Master((double Level, bool Muted) volume) => new(MasterId, MasterId, volume.Level, volume.Muted, Icons.Speaker);

    /// <summary>The master volume first (when it can be read), the apps, and the system's own sounds last (pure).</summary>
    internal static IReadOnlyList<AudioApp> WithMaster(IEnumerable<AudioApp> apps, (double Level, bool Muted)? master) =>
    [
        .. master is { } volume ? [Master(volume)] : Array.Empty<AudioApp>(),
        .. apps.OrderBy(static app => app.Id == AlertsId),
    ];

    /// <summary>The master volume or the system's own sounds: their icon alone doesn't say which it is.</summary>
    internal static bool IsSystemEntry(string id) => id is MasterId or AlertsId;

    /// <summary>What to call an app on screen; <paramref name="id"/> is used for one that has no sound now.</summary>
    internal static string ShownName(string id, AudioApp? app = null) => (app?.Id ?? id) switch
    {
        MasterId => T("Master volume"),
        AlertsId => T("Alert sounds"),
        _ => app?.Name ?? id,
    };

    /// <summary>The state after moving the volume by <paramref name="percent"/>; turning up unmutes, like a volume key (pure).</summary>
    internal static (double Level, bool Muted) Step(AudioApp app, int percent) =>
        (Math.Clamp(Math.Round(app.Level * 100) + percent, 0, 100) / 100, app.Muted && percent <= 0);

    /// <summary>The app with this process name (with or without .exe) or name; null when it has no sound stream (pure).</summary>
    internal static AudioApp? Find(IReadOnlyList<AudioApp>? apps, string? name)
    {
        var wanted = (name ?? string.Empty).Trim();
        if (wanted.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            wanted = wanted[..^4];
        }

        if (apps is null || wanted.Length == 0)
        {
            return null;
        }

        return apps.FirstOrDefault(app => string.Equals(app.Id, wanted, StringComparison.OrdinalIgnoreCase)) ??
               apps.FirstOrDefault(app => string.Equals(app.Name, wanted, StringComparison.OrdinalIgnoreCase)) ??
               (wanted.Length == LinuxProcessNameLength
                   ? apps.FirstOrDefault(app => app.Id.StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
                   : null);
    }

    /// <summary>
    /// One entry per app, by name: the loudest stream's level, and muted only when every stream is (pure).
    /// </summary>
    internal static IReadOnlyList<AudioApp> Merge(IEnumerable<AudioStream> streams) =>
    [
        .. streams
            .GroupBy(static stream => stream.Id, StringComparer.OrdinalIgnoreCase)
            .Select(static group => new AudioApp(
                group.First().Id,
                group.First().Name,
                group.Max(static stream => stream.Level),
                group.All(static stream => stream.Muted),
                group.Select(static stream => stream.IconPath).FirstOrDefault(static icon => icon is not null)))
            .OrderBy(static app => app.Name, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>What to offer when an app is picked: apps with sound first, then the other open apps. Blocking.</summary>
    public static IReadOnlyList<string> Suggestions() => Suggest(Refresh() ?? [], ForegroundAppWatcher.GetRunningApps());

    /// <summary>Names of the apps with sound (the process name where two share a name), then the running ones not among them (pure).</summary>
    internal static IReadOnlyList<string> Suggest(IReadOnlyList<AudioApp> audible, IEnumerable<string> running) =>
    [
        .. audible.Select(app => audible.Count(other => string.Equals(other.Name, app.Name, StringComparison.OrdinalIgnoreCase)) > 1 ? app.Id : app.Name),
        .. running.Where(name => Find(audible, name) is null),
    ];

    private static void Remember(IEnumerable<AudioStream>? streams, (double Level, bool Muted)? master)
    {
        Volatile.Write(ref s_apps, streams is null ? null : WithMaster(Merge(streams), master));
        Volatile.Write(ref s_readAt, Environment.TickCount64);
    }

    // ---------------------------------------------------------------- Linux

    private static List<AudioStream>? ReadLinux() =>
        // LC_ALL=C: pactl translates its labels, and its JSON output isn't in every version.
        ExternalTool.Exists("pactl") && ExternalTool.TryRun("env", ["LC_ALL=C", "pactl", "list", "sink-inputs"]) is { } output
            ? [.. ParseSinkInputs(output).Select(static stream => stream with { IconPath = AppIcons.ForLinux(stream.IconPath, stream.Id) })]
            : null;

    private static IEnumerable<AudioStream> ChangeLinux(string app, Func<AudioApp, (double Level, bool Muted)> change)
    {
        if (!ExternalTool.Exists("pactl"))
        {
            throw new PlatformNotSupportedException(T("Install pactl (pulseaudio-utils) for app volumes."));
        }

        var streams = ReadLinux() ?? throw new InvalidOperationException(T("The sound service doesn't answer."));
        if (Find(Merge(streams), app) is not { } target)
        {
            return streams;
        }

        var (level, muted) = change(target);
        foreach (var stream in streams.Where(stream => IsOf(stream, target)))
        {
            ExternalTool.Run("pactl", ["set-sink-input-volume", stream.Handle, string.Create(CultureInfo.InvariantCulture, $"{level * 100:0}%")]);
            ExternalTool.Run("pactl", ["set-sink-input-mute", stream.Handle, muted ? "1" : "0"]);
        }

        return streams.Select(stream => IsOf(stream, target) ? stream with { Level = level, Muted = muted } : stream);
    }

    private static bool IsOf(AudioStream stream, AudioApp app) => string.Equals(stream.Id, app.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The streams in "pactl list sink-inputs" (C locale). <see cref="AudioStream.IconPath"/> holds the
    /// icon's theme name. Streams of no app (a loopback) are left out (pure).
    /// </summary>
    internal static IReadOnlyList<AudioStream> ParseSinkInputs(string output)
    {
        var streams = new List<AudioStream>();
        foreach (var block in SinkInputRegex().Split(output).Skip(1))
        {
            var handle = LeadingNumberRegex().Match(block).Value;
            var volume = VolumeRegex().Match(block);
            var properties = PropertyRegex().Matches(block)
                .GroupBy(static match => match.Groups[1].Value, StringComparer.Ordinal)
                .ToDictionary(static group => group.Key, static group => group.First().Groups[2].Value, StringComparer.Ordinal);
            var name = properties.GetValueOrDefault("application.name");
            var id = properties.GetValueOrDefault("application.process.binary") ?? name;
            if (handle.Length == 0 || !volume.Success || string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            streams.Add(new AudioStream(
                handle,
                id,
                string.IsNullOrWhiteSpace(name) ? id : name,
                Math.Clamp(int.Parse(volume.Groups[1].Value, CultureInfo.InvariantCulture) / 100d, 0, 1),
                MutedRegex().IsMatch(block),
                properties.GetValueOrDefault("application.icon_name")));
        }

        return streams;
    }

    [GeneratedRegex(@"^Sink Input #", RegexOptions.Multiline)]
    private static partial Regex SinkInputRegex();

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumberRegex();

    [GeneratedRegex(@"^\s*Volume:.*?(\d+)%", RegexOptions.Multiline)]
    private static partial Regex VolumeRegex();

    [GeneratedRegex(@"^\s*Mute:\s*yes", RegexOptions.Multiline)]
    private static partial Regex MutedRegex();

    [GeneratedRegex("^\\s*([a-z0-9._-]+) = \"(.*)\"\\s*$", RegexOptions.Multiline)]
    private static partial Regex PropertyRegex();
}
