using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DeckHost.App.Platform;

/// <summary>A program the user can start, as Launch App starts it.</summary>
/// <param name="Name">What the system calls it ("Visual Studio Code").</param>
/// <param name="Path">What to start: a program, a shortcut, an app bundle or a <c>shell:AppsFolder</c> address.</param>
/// <param name="Arguments">What it needs with it (a Flatpak's id), or empty.</param>
/// <param name="IconPath">A picture of its icon, or null.</param>
internal sealed record UsedProgram(string Name, string Path, string Arguments = "", string? IconPath = null);

/// <summary>What the system remembers about how a program is used.</summary>
/// <param name="Runs">How often it was started; only compared with the other programs of the same system.</param>
/// <param name="IsPinned">On the taskbar or in the Dock.</param>
internal sealed record ProgramUse(UsedProgram Program, int Runs = 0, DateTimeOffset? LastUsed = null, bool IsPinned = false, bool IsRunning = false);

/// <summary>
/// The programs somebody uses most, for filling a first deck: from what the system itself keeps for its Start menu,
/// Dock or launcher. It is only read, once, when the welcome guide asks; nothing of it is kept or sent.
/// </summary>
internal static partial class UsedPrograms
{
    /// <summary>More than fits in the guide's card is no help there.</summary>
    internal const int MaxFound = 16;

    private const double PinnedBonus = 10;
    private const double RunningBonus = 5;
    private static readonly TimeSpan ThisWeek = TimeSpan.FromDays(7);
    private static readonly TimeSpan ThisMonth = TimeSpan.FromDays(31);

    /// <summary>The most used programs, first the one used most, with their icons. Takes a moment: not on the UI thread.</summary>
    public static IReadOnlyList<UsedProgram> Find()
    {
        IReadOnlyList<ProgramUse> uses = OperatingSystem.IsWindows() ? OnWindows()
            : OperatingSystem.IsMacOS() ? OnMac()
            : OperatingSystem.IsLinux() ? OnLinux()
            : [];
        var running = ForegroundAppWatcher.GetRunningApps().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ranked = Rank(
            uses.Select(use => use with { IsRunning = running.Contains(use.Program.Name) || running.Contains(RunningApps.ProcessName(use.Program.Path)) }),
            DateTimeOffset.Now);
        return [.. ranked.Select(static program => program with { IconPath = IconOf(program) })];
    }

    private static string? IconOf(UsedProgram program) =>
        OperatingSystem.IsWindows() ? WindowsIcon(program)
        : OperatingSystem.IsMacOS() ? MacIcon(program)
        : LinuxIcon(program);

    /// <summary>
    /// Orders programs by use (pure): how often, less for one that wasn't used lately, and a bit more for one that is
    /// pinned or open now. One that was never used is left out, also when it is pinned (many come with the computer),
    /// unless the system says nothing about use at all.
    /// </summary>
    internal static IReadOnlyList<UsedProgram> Rank(IEnumerable<ProgramUse> uses, DateTimeOffset now)
    {
        var all = uses.Where(static use => !IsDeckHost(use.Program)).ToList();
        var knowsUse = all.Any(static use => use.Runs > 0);
        return [.. all.Where(use => use.Runs > 0 || use.IsRunning || (use.IsPinned && !knowsUse))
            .OrderByDescending(use => Score(use, now))
            .ThenBy(static use => use.Program.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(static use => use.Program)
            .DistinctBy(static program => program.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxFound)];
    }

    private static double Score(ProgramUse use, DateTimeOffset now)
    {
        var age = now - use.LastUsed;
        var recent = age is null || age <= ThisWeek ? 1 : age <= ThisMonth ? 0.5 : 0.1;
        return (use.Runs * recent) + (use.IsPinned ? PinnedBonus : 0) + (use.IsRunning ? RunningBonus : 0);
    }

    private static bool IsDeckHost(UsedProgram program) =>
        program.Name.StartsWith("DeckHost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(program.Path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Copies an icon next to the user's other pictures, because the one that was found may be in a cache or go with
    /// an update of the program. Null when there is none or it can't be copied.
    /// </summary>
    public static string? KeepIcon(UsedProgram program, string folder)
    {
        if (program.IconPath is not { } icon)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(folder);
            var kept = System.IO.Path.Combine(folder, FileNameFor(program.Name) + System.IO.Path.GetExtension(icon));
            File.Copy(icon, kept, overwrite: true);
            return kept;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A file name for a program's icon (pure).</summary>
    internal static string FileNameFor(string name) =>
        string.Concat(name.Trim().Select(static character => char.IsLetterOrDigit(character) || character is '-' or ' ' ? character : '_'));
}
