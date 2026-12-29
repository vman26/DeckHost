using System.Text;
using System.Text.Json;

namespace DeckHost.Plugin.AiSessions;

/// <summary>
/// Turns what each app sends its hooks into a <see cref="HookEvent"/>. Events and fields that aren't
/// known are ignored: the apps add new ones with their updates.
/// </summary>
internal static class HookTranslator
{
    /// <summary>A longer request can't be shown in full on a key, so the deck doesn't offer to allow it.</summary>
    public const int MaxText = 600;

    /// <summary>Claude Code asks these like a permission, but the answer is more than yes or no.</summary>
    private static readonly string[] Questions = ["AskUserQuestion", "ExitPlanMode"];

    /// <param name="eventName">The event as the hook command names it.</param>
    public static HookEvent? Translate(AgentApp app, string eventName, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        // Cursor can also run Claude Code's hooks: those sessions are Cursor's, which reports them itself.
        if (app == AgentApp.Claude && input.TryGetProperty("cursor_version", out _))
        {
            return null;
        }

        var session = app.Id switch
        {
            "cursor" => Text(input, "conversation_id", "session_id"),
            "antigravity" => Text(input, "conversationId"),
            "copilot" => Text(input, "sessionId", "session_id"),
            _ => Text(input, "session_id"),
        };
        if (session.Length == 0 || KindOf(app, eventName, input) is not { } kind)
        {
            return null;
        }

        var tool = Text(input, "tool_name", "toolName");
        var hasInput = input.TryGetProperty("tool_input", out var toolInput);
        return new HookEvent(kind, app, session, FolderOf(app, input))
        {
            Tool = tool,
            Text = hasInput && kind == HookKind.AskedPermission ? Describe(tool, toolInput) : "",
            ToolInput = hasInput ? KeyOf(toolInput) : "",
        };
    }

    private static HookKind? KindOf(AgentApp app, string eventName, JsonElement input) => (app.Id, eventName) switch
    {
        (_, "SessionStart" or "sessionStart") => HookKind.Started,
        (_, "SessionEnd" or "sessionEnd") => HookKind.Ended,
        (_, "UserPromptSubmit" or "userPromptSubmitted" or "beforeSubmitPrompt" or "PreInvocation") => HookKind.Prompted,
        (_, "PostToolUse" or "PostToolUseFailure" or "postToolUse") => HookKind.Progressed,
        ("claude" or "codex", "PermissionRequest") => Questions.Contains(Text(input, "tool_name")) ? HookKind.NeedsUser : HookKind.AskedPermission,
        (_, "Notification" or "notification") => Text(input, "notification_type") switch
        {
            "permission_prompt" or "elicitation_dialog" or "elicitation_url_dialog" or "agent_needs_input" => HookKind.NeedsUser,
            _ => null,
        },
        (_, "Interrupt") => HookKind.Interrupted,
        (_, "StopFailure") => HookKind.Failed,
        ("cursor", "stop") => Text(input, "status") switch
        {
            "error" => HookKind.Failed,
            "aborted" => HookKind.Interrupted,
            _ => HookKind.Finished,
        },
        ("antigravity", "Stop") when Text(input, "error").Length > 0 => HookKind.Failed,
        // Background work still runs: the agent goes on by itself.
        ("antigravity", "Stop") when input.TryGetProperty("fullyIdle", out var idle) && idle.ValueKind == JsonValueKind.False => HookKind.Progressed,
        (_, "Stop" or "agentStop") => HookKind.Finished,
        _ => null,
    };

    private static string FolderOf(AgentApp app, JsonElement input)
    {
        var list = app.Id switch { "cursor" => "workspace_roots", "antigravity" => "workspacePaths", _ => null };
        if (list is not null && input.TryGetProperty(list, out var folders) && folders.ValueKind == JsonValueKind.Array && folders.GetArrayLength() > 0 &&
            folders[0].ValueKind == JsonValueKind.String)
        {
            return folders[0].GetString()!;
        }

        return Text(input, "cwd");
    }

    /// <summary>What the user has to judge: the command, the file or the address; else the whole input.</summary>
    internal static string Describe(string tool, JsonElement input)
    {
        var text = input.ValueKind != JsonValueKind.Object
            ? input.ToString()
            : tool switch
            {
                "Bash" or "PowerShell" => Text(input, "command"),
                "Edit" or "Write" or "MultiEdit" => Text(input, "file_path"),
                "NotebookEdit" => Text(input, "notebook_path"),
                "WebFetch" => Text(input, "url"),
                _ => "",
            };
        return Clean(text.Length > 0 ? text : input.GetRawText());
    }

    /// <summary>One line, without the control and direction characters that could hide part of a command.</summary>
    private static string Clean(string text)
    {
        var line = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            var category = char.GetUnicodeCategory(character);
            if (character is '\n')
            {
                line.Append(" ⏎ ");
            }
            else if (character is '\r')
            {
                continue;
            }
            else if (category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format)
            {
                line.Append(character == '\t' ? ' ' : '\uFFFD');
            }
            else
            {
                line.Append(character);
            }

            if (line.Length > MaxText)
            {
                break;
            }
        }

        return line.ToString().Trim();
    }

    /// <summary>The input without its description, which not every event repeats.</summary>
    private static string KeyOf(JsonElement input) => input.ValueKind == JsonValueKind.Object && input.TryGetProperty("command", out var command)
        ? command.ToString()
        : input.GetRawText();

    private static string Text(JsonElement input, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            if (input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return "";
    }
}
