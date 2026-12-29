using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DeckHost.Plugin.AiSessions;

/// <summary>Something the user has to solve before the hooks can be added.</summary>
internal sealed class ConnectException(string message) : Exception(message);

/// <summary>
/// Adds DeckHost's hooks to an app's own settings file and takes them out again. Everything else in the
/// file stays as it is, and the file is copied to <c>backups</c> before each change. A file that isn't
/// valid JSON is left alone.
/// </summary>
internal sealed partial class HookInstaller(HookRelay relay, string home, Func<string, string?>? environment = null, Func<Version?>? claudeVersion = null)
{
    /// <summary>Claude Code reports interrupted turns from here on; an older one warns about an event it doesn't know.</summary>
    private static readonly Version ClaudeInterrupt = new(2, 1, 335);
    private const int ReportTimeoutSeconds = 10;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;
    private readonly Lazy<Version?> _claudeVersion = new(claudeVersion ?? FindClaudeVersion);

    /// <summary>The settings file the hooks go in (for Copilot CLI, a file of DeckHost's own).</summary>
    public string FileOf(AgentApp app) => app.Id switch
    {
        "claude" => Path.Combine(FolderOf("CLAUDE_CONFIG_DIR", ".claude"), "settings.json"),
        "codex" => Path.Combine(FolderOf("CODEX_HOME", ".codex"), "hooks.json"),
        "copilot" => Path.Combine(FolderOf("COPILOT_HOME", ".copilot"), "hooks", "deckhost.json"),
        "cursor" => Path.Combine(home, ".cursor", "hooks.json"),
        _ => Path.Combine(home, ".gemini", "config", "hooks.json"),
    };

    public bool IsConnected(AgentApp app)
    {
        try
        {
            return File.Exists(FileOf(app)) && File.ReadAllText(FileOf(app)).Contains(HookRelay.Marker, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What <see cref="Connect"/> would add to an empty file, to show before it is added.</summary>
    public string Preview(AgentApp app)
    {
        var root = new JsonObject();
        Add(app, root);
        return root.ToJsonString(Readable);
    }

    public void Connect(AgentApp app) => Change(app, root =>
    {
        Remove(app, root);
        Add(app, root);
    });

    public void Disconnect(AgentApp app)
    {
        if (app == AgentApp.Copilot)
        {
            File.Delete(FileOf(app));
        }
        else if (File.Exists(FileOf(app)))
        {
            Change(app, root => Remove(app, root));
        }
    }

    private string FolderOf(string variable, string name) =>
        _environment(variable) is { Length: > 0 } folder ? folder : Path.Combine(home, name);

    private void Change(AgentApp app, Action<JsonObject> change)
    {
        var path = FileOf(app);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // A settings file kept in a dotfiles folder is a link: change the file it points to.
        if (File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target)
        {
            path = target.FullName;
        }

        var before = File.Exists(path) ? File.ReadAllText(path) : "";
        JsonObject root;
        try
        {
            root = string.IsNullOrWhiteSpace(before) ? [] : JsonNode.Parse(before) as JsonObject ?? throw new JsonException("not an object");
            change(root);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new ConnectException($"{path} doesn't look the way {app.Name} describes it, so DeckHost left it alone. Fix the file and try again.");
        }

        if (before.Length > 0)
        {
            var backups = Path.Combine(relay.Folder, "backups");
            Directory.CreateDirectory(backups);
            File.Copy(path, Path.Combine(backups, $"{app.Id}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), overwrite: true);
        }

        var temporary = path + ".deckhost-tmp";
        if (before.Length > 0)
        {
            // Keeps the file's permissions.
            File.Copy(path, temporary, overwrite: true);
        }

        File.WriteAllText(temporary, root.ToJsonString(Readable) + "\n");
        File.Move(temporary, path, overwrite: true);
    }

    private void Add(AgentApp app, JsonObject root)
    {
        switch (app.Id)
        {
            case "claude":
                foreach (var name in ClaudeEvents())
                {
                    var hook = OperatingSystem.IsWindows()
                        ? new JsonObject { ["type"] = "command", ["shell"] = "powershell", ["command"] = relay.PowerShellCommand(app, name) }
                        : new JsonObject { ["type"] = "command", ["command"] = relay.ShellCommand(app, name) };
                    AddGroup(root, name, WithTimeout(hook, name), name == "Notification" ? "permission_prompt|elicitation_dialog|elicitation_url_dialog|agent_needs_input" : null);
                }

                break;
            case "codex":
                foreach (var name in (string[])["SessionStart", "UserPromptSubmit", "PermissionRequest", "PostToolUse", "Stop", "Interrupt", "SessionEnd"])
                {
                    AddGroup(root, name, WithTimeout(new JsonObject { ["type"] = "command", ["command"] = relay.ShellCommand(app, name) }, name));
                }

                break;
            case "copilot":
                root["version"] ??= 1;
                foreach (var name in (string[])["sessionStart", "userPromptSubmitted", "postToolUse", "notification", "agentStop", "sessionEnd"])
                {
                    ListOf(root, "hooks", name).Add(new JsonObject
                    {
                        ["type"] = "command",
                        ["bash"] = relay.ShellCommand(app, name),
                        ["powershell"] = relay.PowerShellCommand(app, name),
                        ["timeoutSec"] = ReportTimeoutSeconds,
                    });
                }

                break;
            case "cursor":
                root["version"] ??= 1;
                foreach (var name in (string[])["sessionStart", "beforeSubmitPrompt", "postToolUse", "stop", "sessionEnd"])
                {
                    ListOf(root, "hooks", name).Add(new JsonObject
                    {
                        ["command"] = OperatingSystem.IsWindows() ? relay.PowerShellCommand(app, name) : relay.ShellCommand(app, name),
                        ["timeout"] = ReportTimeoutSeconds,
                    });
                }

                break;
            default:
                foreach (var name in (string[])["SessionStart", "PreInvocation", "Stop"])
                {
                    ListOf(root, "deckhost", name).Add(new JsonObject { ["type"] = "command", ["command"] = relay.ShellCommand(app, name), ["timeout"] = ReportTimeoutSeconds });
                }

                break;
        }
    }

    private IEnumerable<string> ClaudeEvents()
    {
        string[] names = ["SessionStart", "UserPromptSubmit", "PermissionRequest", "PostToolUse", "PostToolUseFailure", "Notification", "Stop", "StopFailure", "SessionEnd"];
        return _claudeVersion.Value is { } version && version >= ClaudeInterrupt ? [.. names, "Interrupt"] : names;
    }

    private static JsonObject WithTimeout(JsonObject hook, string name)
    {
        // Codex allows these two at most 3 seconds.
        hook["timeout"] = name switch
        {
            "PermissionRequest" => HookRelay.PermissionTimeoutSeconds,
            "Interrupt" or "SessionEnd" => 3,
            _ => ReportTimeoutSeconds,
        };
        if (name is "PostToolUse" or "PostToolUseFailure")
        {
            // The agent goes on without waiting for the report.
            hook["async"] = true;
        }

        return hook;
    }

    private static void AddGroup(JsonObject root, string name, JsonObject hook, string? matcher = null)
    {
        var group = new JsonObject();
        if (matcher is not null)
        {
            group["matcher"] = matcher;
        }

        group["hooks"] = new JsonArray(hook);
        ListOf(root, "hooks", name).Add(group);
    }

    private static JsonArray ListOf(JsonObject root, string section, string name)
    {
        var hooks = root[section] as JsonObject ?? (root[section] is null ? new JsonObject() : throw new JsonException($"{section} is not an object"));
        root[section] ??= hooks;
        var list = hooks[name] as JsonArray ?? (hooks[name] is null ? new JsonArray() : throw new JsonException($"{name} is not a list"));
        hooks[name] ??= list;
        return list;
    }

    /// <summary>Takes out DeckHost's hooks, and the lists that are empty without them.</summary>
    private static void Remove(AgentApp app, JsonObject root)
    {
        if (app == AgentApp.Antigravity)
        {
            root.Remove("deckhost");
            return;
        }

        if (root["hooks"] is not JsonObject hooks)
        {
            return;
        }

        foreach (var name in hooks.Select(static pair => pair.Key).ToList())
        {
            if (hooks[name] is not JsonArray list)
            {
                continue;
            }

            var changed = false;
            foreach (var entry in list.OfType<JsonObject>().ToList())
            {
                if (entry["hooks"] is JsonArray nested)
                {
                    var ours = nested.OfType<JsonObject>().Where(IsOurs).ToList();
                    ours.ForEach(hook => nested.Remove(hook));
                    changed |= ours.Count > 0;
                    if (ours.Count > 0 && nested.Count == 0)
                    {
                        list.Remove(entry);
                    }
                }
                else if (IsOurs(entry))
                {
                    list.Remove(entry);
                    changed = true;
                }
            }

            if (changed && list.Count == 0)
            {
                hooks.Remove(name);
            }
        }

        if (hooks.Count == 0)
        {
            root.Remove("hooks");
        }
    }

    private static bool IsOurs(JsonObject hook) =>
        hook["command"] is JsonValue value && value.TryGetValue<string>(out var command) && command.Contains(HookRelay.Marker, StringComparison.Ordinal);

    private static Version? FindClaudeVersion()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var program in (string[])["claude", Path.Combine(home, ".local", "bin", OperatingSystem.IsWindows() ? "claude.exe" : "claude")])
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(program, "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
                if (process is null)
                {
                    continue;
                }

                var output = process.StandardOutput.ReadLineAsync();
                if (output.Wait(TimeSpan.FromSeconds(5)) && ParseVersion(output.Result) is { } version)
                {
                    return version;
                }

                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                // Not installed there.
            }
        }

        return null;
    }

    /// <summary>"2.1.358 (Claude Code)".</summary>
    internal static Version? ParseVersion(string? output) =>
        output is not null && VersionPattern().Match(output) is { Success: true } match ? Version.Parse(match.Value) : null;

    [GeneratedRegex(@"\d{1,5}\.\d{1,5}\.\d{1,5}")]
    private static partial Regex VersionPattern();
}
