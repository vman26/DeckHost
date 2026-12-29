using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace DeckHost.App.Platform;

/// <summary>The Claude Code program the user installed, unchanged and signed in by the user. Tests put another one in its place.</summary>
internal interface IClaudeCode
{
    /// <summary>Its path; null when it isn't installed.</summary>
    string? Find();

    /// <summary>Runs one of its commands and waits. Throws with its own message when it fails.</summary>
    void Run(string program, IReadOnlyList<string> arguments);

    /// <summary>Opens it in a terminal, with a question filled in (not sent) when it can take one.</summary>
    void Open(string program, string question);
}

internal sealed class ClaudeCode : IClaudeCode
{
    private const string LinkScheme = "claude-cli";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? Find() => Candidates(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("PATH"), Home, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
        .FirstOrDefault(File.Exists);

    /// <summary>Where it can be: on the PATH, or where its installers put it (a program started from the desktop often has a shorter PATH).</summary>
    internal static IEnumerable<string> Candidates(bool windows, string? path, string home, string localData, string roamingData)
    {
        var folders = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(home, ".local", "bin"))
            .Concat(windows
                ? [Path.Combine(localData, "Microsoft", "WinGet", "Links"), Path.Combine(roamingData, "npm")]
                : ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"])
            .Where(Path.IsPathRooted);
        string[] names = windows ? ["claude.exe", "claude.cmd"] : ["claude"];
        return folders.SelectMany(folder => names.Select(name => Path.Combine(folder, name)));
    }

    public void Run(string program, IReadOnlyList<string> arguments) => ExternalTool.Run(program, arguments, CommandTimeout);

    /// <summary>The link Claude Code opens itself with, in the user's own terminal (code.claude.com/docs/en/deep-links).</summary>
    internal static string Link(string question) => $"{LinkScheme}://open?q={Uri.EscapeDataString(question)}";

    public void Open(string program, string question)
    {
        // Claude Code registers its link the first time it is used. Before that it starts in a plain terminal, where the user signs in.
        if (HandlesLinks())
        {
            Start(new ProcessStartInfo(Link(question)) { UseShellExecute = true });
        }
        else if (OperatingSystem.IsWindows())
        {
            Start(new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = Home });
        }
        else if (OperatingSystem.IsMacOS())
        {
            Start(new ProcessStartInfo("open") { ArgumentList = { "-a", "Terminal", program } });
        }
        else
        {
            var terminal = ExternalTool.FirstAvailable("x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal", "kitty", "alacritty", "xterm")
                ?? throw new InvalidOperationException("No terminal was found.");
            Start(new ProcessStartInfo(terminal) { ArgumentList = { terminal == "gnome-terminal" ? "--" : "-e", program }, WorkingDirectory = Home });
        }
    }

    private static void Start(ProcessStartInfo start)
    {
        try
        {
            Process.Start(start)?.Dispose();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private static bool HandlesLinks()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{LinkScheme}\shell\open\command");
            return key is not null;
        }

        if (OperatingSystem.IsMacOS())
        {
            return Directory.Exists(Path.Combine(Home, "Applications", "Claude Code URL Handler.app"));
        }

        return ExternalTool.Exists("xdg-open") && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "applications", "claude-code-url-handler.desktop"));
    }
}
