using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Platform;

namespace DeckHost.App.Assistant;

/// <summary>
/// The desktop extension that connects Claude Desktop to this DeckHost: a zip with a manifest and a server
/// (github.com/modelcontextprotocol/mcpb). Claude shows it and the user clicks Install. Its server only starts DeckHost's
/// own (<see cref="Mcp.McpHost"/>), with the Node.js that comes with Claude. The file holds no key, only the app's id, and
/// reads where DeckHost is from <see cref="ProgramFile"/>, so a DeckHost that moved needs no new extension.
/// Nothing in it is compressed: some versions of Claude wait forever on a compressed file (anthropics/claude-code#67865).
/// </summary>
internal static class ClaudeExtension
{
    internal const string FileName = "deckhost.mcpb";

    /// <summary>Next to the extension's file: the DeckHost that ran last, which is the one Claude starts.</summary>
    internal const string ProgramFile = "claude-program.txt";

    internal const string ManifestEntry = "manifest.json";
    internal const string ServerEntry = "server/index.js";
    private const string IconEntry = "icon.png";

    /// <summary>Longer than Claude usually thinks between two calls, shorter than going from Claude to a build.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    private static readonly DateTimeOffset VersionsCountFrom = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes it. False when the file already does the same, so what the user installed still works.</summary>
    public static bool Write(string path, string program, string appId, DateTimeOffset now)
    {
        var programFile = Path.Combine(Path.GetDirectoryName(path)!, ProgramFile);
        WriteProgram(programFile, program);
        var server = Server(programFile, appId, Quiet);
        if (ServerIn(path) == server)
        {
            return false;
        }

        var temporary = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(temporary), ZipArchiveMode.Create))
        {
            Add(zip, ManifestEntry, Manifest(now));
            Add(zip, ServerEntry, server);
            using var icon = zip.CreateEntry(IconEntry, CompressionLevel.NoCompression).Open();
            using var picture = AssetLoader.Open(new Uri("avares://DeckHost.App/Assets/deckhost-256.png"));
            picture.CopyTo(icon);
        }

        File.Move(temporary, path, overwrite: true);
        return true;
    }

    /// <summary>
    /// Notes where this DeckHost is, for an extension that was made before (by a build in another folder). Without an
    /// extension there is nothing to note.
    /// </summary>
    public static void NoteProgram(string folder, string program)
    {
        if (!File.Exists(Path.Combine(folder, FileName)))
        {
            return;
        }

        try
        {
            WriteProgram(Path.Combine(folder, ProgramFile), program);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Claude then starts the DeckHost that was noted before.
        }
    }

    private static void WriteProgram(string path, string program)
    {
        if (File.Exists(path) && File.ReadAllText(path) == program)
        {
            return;
        }

        // Claude may read it at any time: it finds the old file or the new one, never half of one.
        File.WriteAllText(path + ".tmp", program);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>
    /// Passes everything between Claude and DeckHost on, unchanged. Claude keeps this script open as long as it runs
    /// itself, so the script only has DeckHost open while Claude asks something and <paramref name="quiet"/> after:
    /// Windows locks a running program's files, and DeckHost couldn't be built or replaced until Claude was closed.
    /// A DeckHost started again first gets Claude's greeting, which it needs, and its second answer to that stays here.
    /// </summary>
    internal static string Server(string programFile, string appId, TimeSpan quiet) => $$"""
        // Starts DeckHost when Claude needs it and connects the two. Written by DeckHost.
        const { spawn } = require("node:child_process");
        const { readFileSync } = require("node:fs");
        const { createInterface } = require("node:readline");

        const quiet = {{(int)quiet.TotalMilliseconds}};
        const greetingAgain = "deckhost-greeting";
        const unanswered = new Set();
        let greeting;
        let greeted = false;
        let deckHost;
        let timer;

        const toClaude = (message) => process.stdout.write(JSON.stringify(message) + "\n");

        function stop(problem) {
          console.error(problem);
          for (const id of unanswered) {
            toClaude({ jsonrpc: "2.0", id, error: { code: -32000, message: problem } });
          }
          unanswered.clear();
        }

        function start() {
          let program;
          try {
            program = readFileSync({{JsonSerializer.Serialize(programFile)}}, "utf8").trim();
          } catch (error) {
            stop(`DeckHost wasn't found. Start DeckHost once and try again. (${error.message})`);
            return undefined;
          }
          const child = spawn(program, [{{JsonSerializer.Serialize(Mcp.McpHost.Argument)}}, {{JsonSerializer.Serialize(appId)}}], { stdio: ["pipe", "pipe", "ignore"], windowsHide: true });
          const started = { child, waiting: greeted ? [] : undefined };
          const ended = (problem) => {
            if (deckHost === started) {
              deckHost = undefined;
              stop(problem);
            }
          };
          child.on("error", (error) => ended(`DeckHost couldn't be started: ${error.message}`));
          child.on("close", () => ended("DeckHost closed before it answered. Try again."));
          child.stdin.on("error", () => {});
          createInterface({ input: child.stdout }).on("line", (line) => {
            const message = JSON.parse(line);
            if (message.id === greetingAgain) {
              child.stdin.write(JSON.stringify({ jsonrpc: "2.0", method: "notifications/initialized" }) + "\n");
              started.waiting.forEach((held) => child.stdin.write(held + "\n"));
              started.waiting = undefined;
              return;
            }
            process.stdout.write(line + "\n");
            if (message.method === undefined) {
              unanswered.delete(message.id);
              rest();
            }
          });
          if (greeted) {
            child.stdin.write(JSON.stringify({ ...greeting, id: greetingAgain }) + "\n");
          }
          return started;
        }

        function rest() {
          clearTimeout(timer);
          if (unanswered.size === 0 && deckHost) {
            timer = setTimeout(close, quiet);
          }
        }

        // It ends by itself when nothing can come anymore.
        function close() {
          clearTimeout(timer);
          deckHost?.child.stdin.end();
          deckHost = undefined;
        }

        createInterface({ input: process.stdin }).on("line", (line) => {
          if (line.trim() === "") {
            return;
          }
          const message = JSON.parse(line);
          const asks = message.method !== undefined && message.id !== undefined;
          if (message.method === "ping") {
            // Claude asks whether the connection still works. That is no reason to start DeckHost.
            toClaude({ jsonrpc: "2.0", id: message.id, result: {} });
            return;
          }
          if (message.method === "initialize") {
            greeting = message;
            greeted = false;
          }
          if (asks) {
            clearTimeout(timer);
            unanswered.add(message.id);
            deckHost ??= start();
          }
          if (deckHost?.waiting) {
            deckHost.waiting.push(line);
          } else {
            deckHost?.child.stdin.write(line + "\n");
          }
          if (message.method === "notifications/initialized") {
            greeted = true;
          }
        }).on("close", close);

        """;

    private static string Manifest(DateTimeOffset now) => JsonSerializer.Serialize(
        new
        {
            manifest_version = "0.2",
            name = "deckhost",
            display_name = "DeckHost",

            // Claude tells a changed extension from the installed one by its version.
            version = $"1.0.{(int)(now - VersionsCountFrom).TotalMinutes}",
            description = T("See and change the keys, knobs and workflows of your deck."),
            author = new { name = "DeckHost", url = "https://github.com/vman26/DeckHost" },
            documentation = "https://vman26.github.io/DeckHost/ask-deckhost/",
            icon = IconEntry,
            server = new
            {
                type = "node",
                entry_point = ServerEntry,
                mcp_config = new { command = "node", args = new[] { "${__dirname}/" + ServerEntry } },
            },
            tools_generated = true,
            compatibility = new { platforms = new[] { RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "darwin" : "win32" } },
        },
        Readable);

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.NoCompression).Open());
        writer.Write(text);
    }

    private static string? ServerIn(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Any(static entry => entry.CompressedLength != entry.Length))
            {
                return null;
            }

            using var reader = zip.GetEntry(ServerEntry) is { } entry ? new StreamReader(entry.Open()) : null;
            return reader?.ReadToEnd();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
