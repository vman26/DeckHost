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

    private static readonly DateTimeOffset VersionsCountFrom = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes it. False when the file already does the same, so what the user installed still works.</summary>
    public static bool Write(string path, string program, string appId, DateTimeOffset now)
    {
        var programFile = Path.Combine(Path.GetDirectoryName(path)!, ProgramFile);
        WriteProgram(programFile, program);
        var server = Server(programFile, appId);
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

    internal static void WriteProgram(string path, string program)
    {
        if (File.Exists(path) && File.ReadAllText(path) == program)
        {
            return;
        }

        // Claude may read it at any time: it finds the old file or the new one, never half of one.
        File.WriteAllText(path + ".tmp", program);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Passes everything between Claude and DeckHost on, unchanged.</summary>
    internal static string Server(string programFile, string appId) => $$"""
        // Starts DeckHost and connects it to Claude. Written by DeckHost.
        const { spawn } = require("node:child_process");
        const { readFileSync } = require("node:fs");

        let program;
        try {
          program = readFileSync({{JsonSerializer.Serialize(programFile)}}, "utf8").trim();
        } catch (error) {
          console.error(`DeckHost wasn't found. Start DeckHost once and try again. (${error.message})`);
          process.exit(1);
        }

        const deckHost = spawn(program, [{{JsonSerializer.Serialize(Mcp.McpHost.Argument)}}, {{JsonSerializer.Serialize(appId)}}], { stdio: ["pipe", "pipe", "ignore"], windowsHide: true });
        deckHost.on("error", (error) => {
          console.error(`DeckHost couldn't be started: ${error.message}`);
          process.exit(1);
        });
        deckHost.on("close", (code) => process.exit(code ?? 1));
        deckHost.stdin.on("error", () => {});
        process.stdin.pipe(deckHost.stdin);
        deckHost.stdout.pipe(process.stdout);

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
