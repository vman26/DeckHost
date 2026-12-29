using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace DeckHost.App.Platform;

/// <summary>An AI app of the user's own that works with their plan and takes MCP servers from a command.</summary>
/// <param name="Name">Its name, also in the list of DeckHost settings → Local API and AI.</param>
/// <param name="Plan">The plan it works with, for the list the user picks from.</param>
/// <param name="Command">The program's name.</param>
/// <param name="ServerOptions">Options for its <c>mcp add</c> and <c>mcp remove</c>, so that they count for all of the user's folders.</param>
internal sealed record AiApp(string Name, string Plan, string Command, string InstallPage, IReadOnlyList<string> ServerOptions)
{
    /// <summary>DeckHost's name in the app.</summary>
    public const string ServerName = "deckhost";

    /// <summary>The scheme of a link that opens it with a question filled in, and the app on macOS and Linux that takes it.</summary>
    public (string Scheme, string MacHandler, string LinuxHandler)? Link { get; init; }

    public string Title => $"{Plan} ({Name})";

    public static IReadOnlyList<AiApp> All { get; } =
    [
        new("Codex", "ChatGPT", "codex", "https://developers.openai.com/codex/cli/", []),
        new("Claude Code", "Claude Pro or Max", "claude", "https://code.claude.com/docs/en/setup", ["--scope", "user"]) { Link = ("claude-cli", "Claude Code URL Handler.app", "claude-code-url-handler.desktop") },
        new("Copilot CLI", "GitHub Copilot", "copilot", "https://docs.github.com/en/copilot/how-tos/copilot-cli/install-copilot-cli", []),
        new("Antigravity CLI", "Google AI", "agy", "https://antigravity.google/docs/cli/install", []),
    ];

    public IReadOnlyList<string> RemoveArguments => ["mcp", "remove", .. ServerOptions, ServerName];

    public IReadOnlyList<string> AddArguments(string deckHost, string appId) => ["mcp", "add", .. ServerOptions, ServerName, "--", deckHost, Mcp.McpHost.Argument, appId];

    /// <summary>The same, to run by hand in a terminal.</summary>
    public string AddCommand(string deckHost, string appId) => string.Join(' ', AddArguments(deckHost, appId).Select(argument => argument == deckHost ? $"\"{argument}\"" : argument).Prepend(Command));
}

/// <summary>Finds, sets up and opens the user's AI apps, unchanged and signed in by the user. Tests put another one in its place.</summary>
internal interface IAiApps
{
    /// <summary>The app's path; null when it isn't installed.</summary>
    string? Find(AiApp app);

    /// <summary>Runs one of its commands and waits. Throws with its own message when it fails.</summary>
    void Run(string program, IReadOnlyList<string> arguments);

    /// <summary>Opens it in a terminal, with a question filled in (not sent) when it can take one.</summary>
    void Open(AiApp app, string program, string question);
}

internal sealed class AiApps : IAiApps
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? Find(AiApp app) => Candidates(app.Command, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("PATH"), Home, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
        .FirstOrDefault(File.Exists);

    /// <summary>Where it can be: on the PATH, or where installers put it (a program started from the desktop often has a shorter PATH).</summary>
    internal static IEnumerable<string> Candidates(string command, bool windows, string? path, string home, string localData, string roamingData)
    {
        var folders = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(home, ".local", "bin"))
            .Concat(windows
                ? [Path.Combine(localData, "Microsoft", "WinGet", "Links"), Path.Combine(roamingData, "npm")]
                : ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"])
            .Where(Path.IsPathRooted);
        string[] names = windows ? [$"{command}.exe", $"{command}.cmd"] : [command];
        return folders.SelectMany(folder => names.Select(name => Path.Combine(folder, name)));
    }

    public void Run(string program, IReadOnlyList<string> arguments) => ExternalTool.Run(program, arguments, CommandTimeout);

    /// <summary>The link Claude Code opens itself with, in the user's own terminal (code.claude.com/docs/en/deep-links).</summary>
    internal static string LinkTo(string scheme, string question) => $"{scheme}://open?q={Uri.EscapeDataString(question)}";

    public void Open(AiApp app, string program, string question)
    {
        // An app registers its link the first time it is used. Without one it starts in a plain terminal, where the user signs in.
        if (app.Link is { } link && HandlesLinks(link))
        {
            Start(new ProcessStartInfo(LinkTo(link.Scheme, question)) { UseShellExecute = true });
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

    private static bool HandlesLinks((string Scheme, string MacHandler, string LinuxHandler) link)
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{link.Scheme}\shell\open\command");
            return key is not null;
        }

        if (OperatingSystem.IsMacOS())
        {
            return Directory.Exists(Path.Combine(Home, "Applications", link.MacHandler));
        }

        return ExternalTool.Exists("xdg-open") && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "applications", link.LinuxHandler));
    }
}
