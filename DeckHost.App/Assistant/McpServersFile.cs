using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeckHost.App.Platform;

namespace DeckHost.App.Assistant;

/// <summary>The file in which an AI app such as Cursor keeps its MCP servers: <c>{"mcpServers": {"name": {"command", "args"}}}</c>.</summary>
internal static class McpServersFile
{
    private const string Servers = "mcpServers";
    internal const string BackupEnd = ".before-deckhost";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Only DeckHost's part, for a user who adds it by hand.</summary>
    public static string Example(string program, string appId) => new JsonObject { [Servers] = new JsonObject { [AiApp.ServerName] = Entry(program, appId) } }.ToJsonString(Readable);

    /// <summary>Adds DeckHost or replaces its entry; the rest stays as it was, and the file from before is kept next to it once.</summary>
    /// <exception cref="JsonException">It isn't plain JSON (it may have comments), so it is left alone.</exception>
    public static void Add(string path, string program, string appId)
    {
        var text = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        var root = string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? throw new JsonException();
        if (root[Servers] is not null and not JsonObject)
        {
            throw new JsonException();
        }

        var servers = root[Servers] as JsonObject;
        if (servers is null)
        {
            root[Servers] = servers = [];
        }

        var entry = Entry(program, appId);
        if (JsonNode.DeepEquals(servers[AiApp.ServerName], entry))
        {
            return;
        }

        servers[AiApp.ServerName] = entry;
        if (text.Length > 0 && !File.Exists(path + BackupEnd))
        {
            File.Copy(path, path + BackupEnd);
        }

        // Written in place, not moved over it: the file can be a link into the user's own settings folder.
        File.WriteAllText(path, root.ToJsonString(Readable));
    }

    private static JsonObject Entry(string program, string appId) => new() { ["command"] = program, ["args"] = new JsonArray(Mcp.McpHost.Argument, appId) };
}
