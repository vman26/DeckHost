namespace DeckHost.Plugin.AiSessions;

/// <summary>
/// The small script the apps run as their hook. It passes the report on to DeckHost with curl and
/// prints DeckHost's reply. Without DeckHost it prints a reply that changes nothing, and it always
/// succeeds, so an app never waits for or complains about a DeckHost that isn't running.
/// The hook command only names the script: the port and the key are in <c>connection</c>, which exists
/// while the plugin runs, so the app's settings stay the same (Codex asks to review a changed hook).
/// </summary>
internal sealed class HookRelay(string folder)
{
    /// <summary>Part of every hook command DeckHost adds; how its hooks are found again.</summary>
    public const string Marker = "deckhost-hook";

    /// <summary>How long an app may keep a permission hook running. The script gives up a little earlier.</summary>
    public const int PermissionTimeoutSeconds = 600;

    private const string UnixScript = """
        #!/bin/sh
        # Reports what an AI agent is doing to DeckHost (AI Sessions plugin). Usage: deckhost-hook.sh <app> <event>
        case "$1 $2" in
          "cursor beforeSubmitPrompt") reply='{"continue":true}' ;;
          "antigravity Stop") reply='{"decision":"stop"}' ;;
          *) reply='{}' ;;
        esac
        connection="$(dirname "$0")/connection"
        if [ -f "$connection" ]; then
          answer=$(curl -K "$connection" -H "X-Agent: $1" -H "X-Event: $2" -H "X-Attended: $CLAUDE_CODE_SESSION_ATTENDED" --data-binary @- 2>/dev/null) && [ -n "$answer" ] && reply=$answer
        fi
        printf '%s\n' "$reply"
        exit 0

        """;

    private const string WindowsScript = """
        @echo off
        rem Reports what an AI agent is doing to DeckHost (AI Sessions plugin). Usage: deckhost-hook.cmd <app> <event>
        setlocal DisableDelayedExpansion
        if not exist "%~dp0connection" goto neutral
        "%SystemRoot%\System32\curl.exe" -K "%~dp0connection" -H "X-Agent: %~1" -H "X-Event: %~2" -H "X-Attended: %CLAUDE_CODE_SESSION_ATTENDED%" --data-binary @- 2>nul
        if not errorlevel 1 exit /b 0
        :neutral
        if "%~1 %~2"=="cursor beforeSubmitPrompt" (echo {"continue":true}) else if "%~1 %~2"=="antigravity Stop" (echo {"decision":"stop"}) else (echo {})
        exit /b 0

        """;

    public string Folder => folder;

    public string ScriptPath => Path.Combine(folder, Marker + (OperatingSystem.IsWindows() ? ".cmd" : ".sh"));

    private string ConnectionPath => Path.Combine(folder, "connection");

    /// <summary>Writes the script; called at start too, so an update of the plugin brings its own.</summary>
    public void WriteScript()
    {
        Directory.CreateDirectory(folder);
        var windows = OperatingSystem.IsWindows();
        File.WriteAllText(ScriptPath, (windows ? WindowsScript : UnixScript).ReplaceLineEndings(windows ? "\r\n" : "\n"));
        if (!windows)
        {
            File.SetUnixFileMode(ScriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Tells the script where DeckHost listens. Only this user can read the key.</summary>
    public void WriteConnection(int port, string key)
    {
        Directory.CreateDirectory(folder);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var writer = new StreamWriter(ConnectionPath, options);
        writer.Write($"""
            url = "http://127.0.0.1:{port}/hook"
            header = "Authorization: Bearer {key}"
            header = "Content-Type: application/json"
            header = "Expect:"
            noproxy = "127.0.0.1"
            connect-timeout = 2
            max-time = {PermissionTimeoutSeconds - 10}
            silent
            fail

            """.ReplaceLineEndings("\n"));
    }

    public void RemoveConnection()
    {
        try
        {
            File.Delete(ConnectionPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The script finds nobody listening then.
        }
    }

    /// <summary>The command for apps that run hooks with sh (and with cmd on Windows).</summary>
    public string ShellCommand(AgentApp app, string eventName) => OperatingSystem.IsWindows()
        ? $"{(ScriptPath.Contains(' ') ? $"\"{ScriptPath}\"" : ScriptPath)} {app.Id} {eventName}"
        : $"sh '{ScriptPath.Replace("'", @"'\''")}' {app.Id} {eventName}";

    /// <summary>The command for apps that run hooks with PowerShell on Windows.</summary>
    public string PowerShellCommand(AgentApp app, string eventName) =>
        $"& '{ScriptPath.Replace("'", "''")}' {app.Id} {eventName}";
}
