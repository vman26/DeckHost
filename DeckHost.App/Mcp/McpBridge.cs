using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace DeckHost.App.Mcp;

/// <summary>
/// Stands between an AI app and <see cref="McpHost"/> for a DeckHost built from source on Windows. AI apps keep the
/// program they start open as long as they run, and Windows locks a running program's files, so DeckHost couldn't be
/// built until the AI app was closed. They get a copy of this program in the data folder instead: its files, without the
/// libraries, and a note of where DeckHost is. The copy starts DeckHost when the AI app asks something and closes it when
/// nothing was asked for a while.
/// It runs without the libraries next to DeckHost, so only .NET itself may be used here and in <see cref="Program.Main"/>.
/// </summary>
internal sealed class McpBridge(string noteFile, string[] arguments, TimeSpan quiet, TextReader fromApp, TextWriter toApp)
{
    internal const string FolderName = "mcp";
    internal const string NoteName = "deckhost-program.txt";

    /// <summary>The id of a greeting that a DeckHost started again gets; its answer isn't for the AI app.</summary>
    private const string GreetingAgain = "deckhost-greeting";

    private const string Initialized = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";
    private const int Problem = -32000;

    /// <summary>Longer than an AI app usually thinks between two calls, shorter than going from there to a build.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan EndsWithin = TimeSpan.FromSeconds(3);

    private readonly Lock _state = new();
    private readonly Lock _writing = new();
    private readonly Dictionary<string, JsonNode> _unanswered = new(StringComparer.Ordinal);
    private JsonObject? _greeting;
    private bool _greeted;
    private Started? _deckHost;
    private Timer? _timer;

    /// <summary>A running DeckHost, and what waits until it answered the greeting again (null when it did).</summary>
    private sealed record Started(Process Process)
    {
        public List<string>? Waiting { get; set; }

        public void Send(string line)
        {
            try
            {
                Process.StandardInput.WriteLine(line);
            }
            catch (IOException)
            {
                // It just ended, which is answered there.
            }
        }
    }

    /// <summary>The DeckHost that was started last.</summary>
    internal Process? LastStarted { get; private set; }

    private static string OwnNote => Path.Combine(AppContext.BaseDirectory, NoteName);

    /// <summary>Whether this program is the copy.</summary>
    public static bool IsThis => File.Exists(OwnNote);

    public static int Run(string[] arguments)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8);
        new McpBridge(OwnNote, arguments, Quiet, input, output).Serve();
        return 0;
    }

    /// <summary>The program for an AI app to start: <paramref name="program"/>, or the copy when that one gets built again.</summary>
    public static string ProgramFor(string dataFolder, string program)
    {
        // A published DeckHost has .NET itself next to it, and its updates end what runs from its folder.
        var builtFromSource = !File.Exists(Path.Combine(AppContext.BaseDirectory, "System.Private.CoreLib.dll"));
        return OperatingSystem.IsWindows() && builtFromSource && File.Exists(Path.ChangeExtension(program, ".runtimeconfig.json"))
            ? Write(Path.Combine(dataFolder, FolderName), program)
            : program;
    }

    /// <summary>For AI apps that were given the copy before: the DeckHost that ran last is the one they get.</summary>
    public static void NoteProgram(string dataFolder, string program)
    {
        var note = Path.Combine(dataFolder, FolderName, NoteName);
        if (File.Exists(note))
        {
            Assistant.ClaudeExtension.WriteProgram(note, program);
        }
    }

    /// <summary>Makes the copy, or renews it. An AI app that is open keeps the one it uses; it does the same.</summary>
    internal static string Write(string folder, string program)
    {
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(program));
        var library = Path.Combine(Path.GetDirectoryName(program)!, "DeckHost.App.dll");
        try
        {
            foreach (var file in new[] { library, Path.ChangeExtension(library, ".runtimeconfig.json"), program })
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(copy))
        {
            // In use.
        }

        Assistant.ClaudeExtension.WriteProgram(Path.Combine(folder, NoteName), program);
        return copy;
    }

    /// <summary>Passes everything on until the AI app closes the connection.</summary>
    internal void Serve()
    {
        while (fromApp.ReadLine() is { } line)
        {
            if (JsonNode.Parse(line.Length == 0 ? "null" : line) is JsonObject message)
            {
                Receive(line, message);
            }
        }

        lock (_state)
        {
            Close();
        }
    }

    private void Receive(string line, JsonObject message)
    {
        var method = (string?)message["method"];
        if (method == "ping")
        {
            // The AI app asks whether the connection still works. That is no reason to start DeckHost.
            Answer(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]?.DeepClone(), ["result"] = new JsonObject() });
            return;
        }

        lock (_state)
        {
            if (method == "initialize")
            {
                _greeting = message;
                _greeted = false;
            }

            if (method is not null && message["id"] is { } id)
            {
                _timer?.Dispose();
                _unanswered[id.ToJsonString()] = id;
                _deckHost ??= Start();
            }

            if (_deckHost?.Waiting is { } waiting)
            {
                waiting.Add(line);
            }
            else
            {
                _deckHost?.Send(line);
            }

            _greeted |= method == "notifications/initialized";
            if (method == "notifications/cancelled" && message["params"]?["requestId"] is { } cancelled)
            {
                // No answer comes for it anymore.
                Answered(cancelled);
            }
        }
    }

    private Started? Start()
    {
        Process process;
        try
        {
            var start = new ProcessStartInfo(File.ReadAllText(noteFile).Trim(), arguments)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            process = Process.Start(start)!;
            process.StandardInput.AutoFlush = true;
            LastStarted = process;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Refuse($"DeckHost couldn't be started. Start it once yourself and try again. ({ex.Message})");
            return null;
        }

        var started = new Started(process) { Waiting = _greeted ? [] : null };
        if (_greeted)
        {
            var again = (JsonObject)_greeting!.DeepClone();
            again["id"] = GreetingAgain;
            started.Send(again.ToJsonString());
        }

        new Thread(() => Listen(started)) { IsBackground = true, Name = "DeckHost's answers" }.Start();
        return started;
    }

    private void Listen(Started started)
    {
        while (started.Process.StandardOutput.ReadLine() is { } line)
        {
            if (JsonNode.Parse(line) is not JsonObject message)
            {
                continue;
            }

            if (message["id"] is JsonValue greeting && greeting.TryGetValue<string>(out var text) && text == GreetingAgain)
            {
                lock (_state)
                {
                    started.Send(Initialized);
                    started.Waiting!.ForEach(started.Send);
                    started.Waiting = null;
                }

                continue;
            }

            Answer(line);
            if (message["method"] is null && message["id"] is { } id)
            {
                lock (_state)
                {
                    Answered(id);
                }
            }
        }

        lock (_state)
        {
            if (_deckHost == started)
            {
                _deckHost = null;
                Refuse("DeckHost closed before it answered. Try again.");
            }
        }

    }

    private void Answered(JsonNode id)
    {
        _unanswered.Remove(id.ToJsonString());
        if (_unanswered.Count == 0 && _deckHost is { } started)
        {
            _timer?.Dispose();
            _timer = new Timer(_ => CloseUnused(started), null, quiet, Timeout.InfiniteTimeSpan);
        }
    }

    private void CloseUnused(Started started)
    {
        lock (_state)
        {
            // Something may have been asked just now.
            if (_deckHost == started && _unanswered.Count == 0)
            {
                Close();
            }
        }
    }

    /// <summary>DeckHost's server ends by itself when nothing can come anymore. One that doesn't is ended, since it holds its files.</summary>
    private void Close()
    {
        _timer?.Dispose();
        if (_deckHost?.Process is { } process)
        {
            _deckHost = null;
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended already.
            }

            if (!process.WaitForExit(EndsWithin))
            {
                process.Kill();
            }
        }
    }

    private void Refuse(string problem)
    {
        foreach (var id in _unanswered.Values)
        {
            Answer(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = Problem, ["message"] = problem } });
        }

        _unanswered.Clear();
    }

    private void Answer(JsonObject message) => Answer(message.ToJsonString());

    private void Answer(string line)
    {
        lock (_writing)
        {
            toApp.Write(line + "\n");
            toApp.Flush();
        }
    }
}
