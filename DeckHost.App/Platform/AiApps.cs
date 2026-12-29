using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeckHost.App.Platform;

/// <summary>An AI app of the user's own that takes MCP servers: from a command, as a desktop extension or in a file.</summary>
/// <param name="Name">Its name, also in the list of DeckHost settings → Local API and AI.</param>
/// <param name="Plan">The plan it works with, for the list the user picks from; empty when it has none.</param>
/// <param name="Command">The program's name; empty for an app without a terminal.</param>
/// <param name="ServerOptions">Options for its <c>mcp add</c> and <c>mcp remove</c>, so that they count for all of the user's folders.</param>
internal sealed record AiApp(string Name, string Plan, string Command, string InstallPage, IReadOnlyList<string> ServerOptions)
{
    /// <summary>DeckHost's name in the app.</summary>
    public const string ServerName = "deckhost";

    /// <summary>The scheme of a link that opens it with a question filled in, and the app on macOS and Linux that takes it.</summary>
    public (string Scheme, string MacHandler, string LinuxHandler)? Link { get; init; }

    /// <summary>The scheme of a desktop app's own links; null for an app in a terminal.</summary>
    public string? DesktopScheme { get; init; }

    /// <summary>For an app in a terminal: the company's desktop app, which people easily take for the same program.</summary>
    public string DesktopName { get; init; } = string.Empty;

    /// <summary>Claude installs extensions on Windows and macOS (github.com/modelcontextprotocol/mcpb).</summary>
    public bool WorksHere => DesktopScheme is null || !OperatingSystem.IsLinux();

    /// <summary>Its MCP servers file in the user's folder, for an app that is connected through that.</summary>
    public string? ConfigFile { get; init; }

    /// <summary>The user adds DeckHost there, with steps to follow.</summary>
    public bool IsByHand => DesktopScheme is null && ConfigFile is null && Command.Length == 0;

    /// <summary>Whether DeckHost can open it.</summary>
    public bool CanOpen => DesktopScheme is not null || Command.Length > 0;

    public string Title => Plan.Length > 0 ? $"{Plan} ({Name})" : InstallPage.Length == 0 ? T("Another AI app") : Name;

    public static AiApp ClaudeDesktop { get; } = new("Claude Desktop", "Claude", string.Empty, "https://claude.com/download", []) { DesktopScheme = "claude" };

    public static AiApp Other { get; } = new("Another AI app", string.Empty, string.Empty, string.Empty, []);

    public static IReadOnlyList<AiApp> All { get; } =
    [
        new("Codex", "ChatGPT", "codex", "https://developers.openai.com/codex/cli/", []) { DesktopName = "ChatGPT" },
        ClaudeDesktop,
        new("Claude Code", "Claude Pro or Max", "claude", "https://code.claude.com/docs/en/setup", ["--scope", "user"]) { Link = ("claude-cli", "Claude Code URL Handler.app", "claude-code-url-handler.desktop"), DesktopName = ClaudeDesktop.Name },
        new("Copilot CLI", "GitHub Copilot", "copilot", "https://docs.github.com/en/copilot/how-tos/copilot-cli/install-copilot-cli", []) { DesktopName = "GitHub Copilot" },
        new("Antigravity CLI", "Google AI", "agy", "https://antigravity.google/docs/cli/install", []) { DesktopName = "Antigravity" },
        new("Cursor", string.Empty, string.Empty, "https://cursor.com/downloads", []) { ConfigFile = Path.Combine(".cursor", "mcp.json") },
        new("LM Studio", string.Empty, string.Empty, "https://lmstudio.ai/download", []),
        Other,
    ];

    public IReadOnlyList<string> RemoveArguments => ["mcp", "remove", .. ServerOptions, ServerName];

    public IReadOnlyList<string> AddArguments(string deckHost, string appId) => ["mcp", "add", .. ServerOptions, ServerName, "--", deckHost, Mcp.McpHost.Argument, appId];
}

/// <summary>Finds, sets up and opens the user's AI apps, unchanged and signed in by the user. Tests put another one in its place.</summary>
internal interface IAiApps
{
    /// <summary>The app's path (a desktop app: its scheme, one with a file: that file); null when it isn't installed. DeckHost doesn't look for one the user connects by hand.</summary>
    string? Find(AiApp app);

    /// <summary>Runs one of its commands and waits. Throws with its own message when it fails.</summary>
    void Run(string program, IReadOnlyList<string> arguments);

    /// <summary>Opens it (in a terminal, unless it is a desktop app), with a question, when there is one and it can take it, filled in and not sent.</summary>
    void Open(AiApp app, string program, string question);
}

internal sealed partial class AiApps : IAiApps
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? Find(AiApp app) => app.DesktopScheme is { } scheme
        ? OpensLinks(scheme) ? scheme : null
        : app.IsByHand ? string.Empty
        : app.ConfigFile is { } file ? Directory.Exists(Path.GetDirectoryName(Path.Combine(Home, file))) ? Path.Combine(Home, file) : null
        : Candidates(app.Command, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("PATH"), Home, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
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

    /// <summary>A new chat in Claude Desktop with the question filled in (support.claude.com/en/articles/14729294).</summary>
    internal static string DesktopLinkTo(string scheme, string question) => question.Length == 0 ? $"{scheme}://claude.ai/new" : $"{scheme}://claude.ai/new?q={Uri.EscapeDataString(question)}";

    public void Open(AiApp app, string program, string question)
    {
        if (app.DesktopScheme is { } scheme)
        {
            Start(new ProcessStartInfo(DesktopLinkTo(scheme, question)) { UseShellExecute = true });
            return;
        }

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

    /// <summary>Whether an installed app opens links with this scheme. Also finds apps from the Microsoft Store, which have no path to look for.</summary>
    internal static bool OpensLinks(string scheme)
    {
        if (OperatingSystem.IsWindows())
        {
            var length = 0u;
            return AssocQueryString(AssocIsProtocol, AssocFriendlyAppName, scheme, null, null, ref length) >= 0 && length > 1;
        }

        return OperatingSystem.IsMacOS() && MacNative.HasAppFor($"{scheme}://");
    }

    // ASSOCF_IS_PROTOCOL and ASSOCSTR_FRIENDLYAPPNAME. Without a buffer it answers S_FALSE and the length; an error when there is no app.
    private const uint AssocIsProtocol = 0x1000;
    private const uint AssocFriendlyAppName = 4;

    [LibraryImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AssocQueryString(uint flags, uint what, string scheme, string? extra, char[]? result, ref uint length);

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
