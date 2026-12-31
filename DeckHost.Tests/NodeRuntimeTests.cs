using DeckHost.Core.StreamDeck;
using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DeckHost.Tests;

public sealed class NodeRuntimeTests : IDisposable
{
    private const string Platform = "linux-x64";
    private const string WindowsPlatform = "win-x64";
    private const string PluginUuid = "com.deckhost.node";
    private const string IndexUrl = "https://nodejs.org/dist/index.json";
    private static readonly Version Newest = new(24, 24, 0);
    private static readonly Version Older = new(24, 1, 0);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"deckhost-node-{Guid.NewGuid():N}");
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly ConcurrentDictionary<string, byte[]> _site = new();

    private string NodeDirectory => Path.Combine(_root, "node");

    private static string ProgramName => OperatingSystem.IsWindows() ? "node.exe" : "node";

    public NodeRuntimeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>nodejs.org with what was put in <see cref="_site"/>; everything else is an error.</summary>
    private sealed class Site(NodeRuntimeTests test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            test._requests.Enqueue(url);
            return Task.FromResult(test._site.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    /// <summary>A runtime for which a program's version is the text in its file.</summary>
    private NodeRuntime NewRuntime(string? installedVersion = null, string platform = Platform, bool programsRun = true)
    {
        string[] installed = [];
        if (installedVersion is not null)
        {
            var program = Path.Combine(_root, "installed", ProgramName);
            Directory.CreateDirectory(Path.GetDirectoryName(program)!);
            File.WriteAllText(program, installedVersion);
            installed = [program];
        }

        return new NodeRuntime(new HttpClient(new Site(this)), NodeDirectory)
        {
            RetryDelays = [TimeSpan.Zero],
            InstalledPrograms = () => installed,
            ReadVersion = program => programsRun ? NodeRuntime.ParseVersion(File.ReadAllText(program)) : null,
            Platform = platform,
        };
    }

    private void Publish(Version version, string platform = Platform, string? checksum = null)
    {
        var name = $"node-v{version}-{platform}";
        var windows = platform.StartsWith("win", StringComparison.Ordinal);
        var files = new Dictionary<string, string>
        {
            [$"{name}/{(windows ? "node.exe" : "bin/node")}"] = $"v{version}",
            [$"{name}/LICENSE"] = "MIT",
            [$"{name}/lib/node_modules/npm/bin/node"] = "not this one",
        };
        var package = windows ? Zip(files) : TarGz(files);
        var packageName = name + (windows ? ".zip" : ".tar.gz");
        var release = $"https://nodejs.org/dist/v{version}/";
        _site[IndexUrl] = Encoding.UTF8.GetBytes($$"""
            [ { "version": "v27.0.0-alpha.0.6.0" }, { "version": "v26.15.1" }, { "version": "v24.0.0" }, { "version": "v{{version}}" }, { "version": "v20.20.2" } ]
            """);
        _site[release + "SHASUMS256.txt"] = Encoding.UTF8.GetBytes($"0000  other.zip\n{checksum ?? Convert.ToHexStringLower(SHA256.HashData(package))}  {packageName}\n");
        _site[release + packageName] = package;
    }

    private static byte[] Zip(Dictionary<string, string> files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }

    private static byte[] TarGz(Dictionary<string, string> files)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
        {
            foreach (var (name, text) in files)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)),
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                });
            }
        }

        return stream.ToArray();
    }

    private string PutDownloaded(Version version)
    {
        var program = Path.Combine(NodeDirectory, $"v{version}", ProgramName);
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(program, $"v{version}");
        return program;
    }

    private void RememberCheckedAt(DateTime when)
    {
        var file = Path.Combine(NodeDirectory, $"last-check-{Older.Major}");
        File.WriteAllText(file, string.Empty);
        File.SetLastWriteTimeUtc(file, when);
    }

    [TestCase("v20.0.0", null)]
    [TestCase("v22.24.0", 20)]
    [TestCase("v24.1.0", 24)]
    public void Find_TheUsersOwnIsNewEnough_UsesIt(string installed, int? wanted)
    {
        // Arrange
        var runtime = NewRuntime(installed);

        // Act
        var program = runtime.Find(new NodeWish(wanted))?.Path;

        // Assert
        Assert.That(program, Is.EqualTo(Path.Combine(_root, "installed", ProgramName)));
    }

    [TestCase("v18.20.0", null)]
    [TestCase("v22.24.0", 24)]
    [TestCase("not node", null)]
    public void Find_TheUsersOwnIsTooOldOrBroken_NeedsADownload(string installed, int? wanted)
    {
        // Arrange
        var runtime = NewRuntime(installed);

        // Act
        var program = runtime.Find(new NodeWish(wanted))?.Path;

        // Assert
        Assert.That(program, Is.Null);
    }

    [TestCase("v20.1.0", true)]
    [TestCase("v24.1.0", false)]
    public void Find_ExactlyOneVersion_TakesNoNewerOne(string installed, bool fits)
    {
        // Arrange
        var runtime = NewRuntime(installed);

        // Act
        var program = runtime.Find(new NodeWish(20, Exact: true));

        // Assert
        Assert.That(program is not null, Is.EqualTo(fits));
    }

    [Test]
    public async Task DownloadAsync_NothingInstalled_FindGivesTheNewestSupportedVersion()
    {
        // Arrange
        Assume.That(OperatingSystem.IsWindows(), Is.False, "the package for this test has the program of the other systems");
        Publish(Newest);
        var runtime = NewRuntime();

        // Act
        await runtime.DownloadAsync(default, static _ => { });

        // Assert
        var program = runtime.Find(default)?.Path;
        Assert.That(program, Is.EqualTo(Path.Combine(NodeDirectory, $"v{Newest}", ProgramName)));
        Assert.That(File.ReadAllText(program!), Is.EqualTo($"v{Newest}"));
        Assert.That(Directory.GetFiles(Path.GetDirectoryName(program)!).Select(Path.GetFileName), Is.EquivalentTo(new[] { ProgramName, "LICENSE" }));
    }

    [Test]
    public async Task DownloadAsync_OnWindows_TakesTheProgramFromTheZip()
    {
        // Arrange
        Assume.That(OperatingSystem.IsWindows(), "the package for this test has the program for Windows");
        Publish(Newest, WindowsPlatform);
        var runtime = NewRuntime(platform: WindowsPlatform);

        // Act
        await runtime.DownloadAsync(default, static _ => { });

        // Assert
        Assert.That(runtime.Find(default)?.Path, Is.EqualTo(Path.Combine(NodeDirectory, $"v{Newest}", ProgramName)));
    }

    private string ThisPlatform => OperatingSystem.IsWindows() ? WindowsPlatform : Platform;

    [Test]
    public void DownloadAsync_AnotherChecksum_KeepsNothing()
    {
        // Arrange
        Publish(Newest, ThisPlatform, checksum: new string('0', 64));
        var runtime = NewRuntime(platform: ThisPlatform);

        // Act
        async Task Act() => await runtime.DownloadAsync(default, static _ => { });

        // Assert
        Assert.That(Act, Throws.TypeOf<NodeSetupException>().With.Message.Contains("checksum"));
        Assert.That(runtime.Find(default)?.Path, Is.Null);
        Assert.That(Directory.GetDirectories(NodeDirectory), Is.Empty);
    }

    [Test]
    public void DownloadAsync_AProgramThatDoesNotRunHere_SaysSoAndKeepsNothing()
    {
        // Arrange
        Publish(Newest, ThisPlatform);
        var runtime = NewRuntime(platform: ThisPlatform, programsRun: false);

        // Act
        async Task Act() => await runtime.DownloadAsync(default, static _ => { });

        // Assert
        Assert.That(Act, Throws.TypeOf<NodeSetupException>().With.Message.Contains("doesn't run on this computer"));
        Assert.That(Directory.GetDirectories(NodeDirectory), Is.Empty);
    }

    [Test]
    public void DownloadAsync_NoConnection_TriesAgainAndThenGivesUp()
    {
        // Arrange
        var runtime = NewRuntime();

        // Act
        async Task Act() => await runtime.DownloadAsync(default, static _ => { });

        // Assert
        Assert.That(Act, Throws.TypeOf<NodeSetupException>());
        Assert.That(_requests, Is.EqualTo(new[] { IndexUrl, IndexUrl }));
    }

    [Test]
    public async Task DownloadAsync_SeveralPluginsAtOnce_DownloadsOnce()
    {
        // Arrange
        Publish(Newest, ThisPlatform);
        var runtime = NewRuntime(platform: ThisPlatform);
        using var hold = new ManualResetEventSlim();

        // Act (the first progress holds the download until everyone asked)
        var first = runtime.DownloadAsync(new NodeWish(20), _ => hold.Wait(Patience));
        var second = runtime.DownloadAsync(default, static _ => { });
        hold.Set();
        await Task.WhenAll(first, second);

        // Assert
        Assert.That(_requests.Count(static url => url == IndexUrl), Is.EqualTo(1));
    }

    [Test]
    public async Task Find_TheDownloadedOneIsLongUnchecked_GetsTheNewerOneInTheBackground()
    {
        // Arrange
        Publish(Newest, ThisPlatform);
        var older = PutDownloaded(Older);
        RememberCheckedAt(DateTime.UtcNow.AddDays(-60));
        var runtime = NewRuntime(platform: ThisPlatform);

        // Act
        var before = runtime.Find(default)?.Path;
        await runtime.Update;
        var after = runtime.Find(default)?.Path;

        // Assert
        Assert.That(before, Is.EqualTo(older));
        Assert.That(after, Does.Contain($"v{Newest}"));
    }

    [Test]
    public void Find_TheDownloadedOneWasCheckedLately_StaysOffline()
    {
        // Arrange
        PutDownloaded(Older);
        RememberCheckedAt(DateTime.UtcNow.AddDays(-1));
        var runtime = NewRuntime();

        // Act
        runtime.Find(default);

        // Assert
        Assert.That(_requests, Is.Empty);
    }

    [Test]
    public void Find_FirstTimeInARun_RemovesReplacedVersionsAndUnfinishedDownloads()
    {
        // Arrange
        PutDownloaded(Older);
        PutDownloaded(Newest);
        PutDownloaded(new Version(26, 1, 0));
        Directory.CreateDirectory(Path.Combine(NodeDirectory, ".new-1234"));
        RememberCheckedAt(DateTime.UtcNow);
        var runtime = NewRuntime();

        // Act
        runtime.Find(default);

        // Assert
        Assert.That(Directory.GetDirectories(NodeDirectory).Select(Path.GetFileName), Is.EquivalentTo(new[] { $"v{Newest}", "v26.1.0" }));
    }

    [TestCase(null, false, 24)]
    [TestCase(20, false, 24)]
    [TestCase(26, false, 26)]
    [TestCase(20, true, 20)]
    [TestCase(18, true, 18)]
    public void MajorFor_AWish_IsTheSupportedLineOrNewerUnlessExact(int? wanted, bool exact, int expected)
    {
        // Act
        var major = NodeRuntime.MajorFor(new NodeWish(wanted, exact));

        // Assert
        Assert.That(major, Is.EqualTo(expected));
    }

    [TestCase("win", Architecture.X64, "win-x64")]
    [TestCase("darwin", Architecture.Arm64, "darwin-arm64")]
    [TestCase("linux", Architecture.S390x, null)]
    [TestCase(null, Architecture.X64, null)]
    public void PlatformOf_ASystemAndProcessor_IsNodesNameForIt(string? system, Architecture architecture, string? expected)
    {
        // Act
        var platform = NodeRuntime.PlatformOf(system, architecture);

        // Assert
        Assert.That(platform, Is.EqualTo(expected));
    }

    // ---------------------------------------------------------------- with a plugin

    private const string TitleScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        """;

    private StreamDeckManifest WritePlugin(string? nodeVersion = null)
    {
        var directory = Path.Combine(_root, "source", PluginUuid + ".sdPlugin");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), $$"""
            { "Name": "Test", "Version": "1.0", "CodePath": "plugin.js", {{(nodeVersion is null ? "" : $"\"Nodejs\": {{ \"Version\": {nodeVersion} }},")}}
              "Actions": [ { "Name": "Test action", "UUID": "{{PluginUuid}}.action", "States": [ {} ] } ] }
            """);
        File.WriteAllText(Path.Combine(directory, "plugin.js"), TitleScript);
        return StreamDeckManifest.Load(directory);
    }

    [TestCase(null, null)]
    [TestCase("\"24\"", 24)]
    [TestCase("\"20.5.1\"", 20)]
    [TestCase("20", 20)]
    [TestCase("\"latest\"", null)]
    public void NodeMajor_TheNodejsPartOfAManifest_IsItsMajorVersion(string? version, int? expected)
    {
        // Act
        var manifest = WritePlugin(version);

        // Assert
        Assert.That(manifest.NodeMajor, Is.EqualTo(expected));
    }

    [Test]
    public async Task Start_APluginWithoutNode_StartsOnceItIsDownloaded()
    {
        // Arrange (the "download" is the Node.js of this machine: a script that starts it)
        Assume.That(NodeJs.IsAvailable && !OperatingSystem.IsWindows(), "Needs Node.js, and a system where a script can stand in for it");
        Publish(Newest);
        var node = NodeRuntime.FindInstalledPrograms(Environment.GetEnvironmentVariable("PATH"))[0];
        var name = $"node-v{Newest}-{Platform}";
        var package = TarGz(new() { [$"{name}/bin/node"] = $"#!/bin/sh\n[ \"$1\" = --version ] && echo v{Newest} && exit\nexec '{node}' \"$@\"\n" });
        var release = $"https://nodejs.org/dist/v{Newest}/";
        _site[release + "SHASUMS256.txt"] = Encoding.UTF8.GetBytes($"{Convert.ToHexStringLower(SHA256.HashData(package))}  {name}.tar.gz\n");
        _site[release + name + ".tar.gz"] = package;
        var connected = new TaskCompletionSource();
        using var runtime = new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), (_, message) =>
        {
            if (message.EndsWith("connected.", StringComparison.Ordinal))
            {
                connected.TrySetResult();
            }
        })
        {
            Node = new NodeRuntime(new HttpClient(new Site(this)), NodeDirectory) { InstalledPrograms = static () => [], Platform = Platform },
        };

        // Act
        runtime.Start(WritePlugin());
        var gettingNode = runtime.IsGettingNode(PluginUuid) || connected.Task.IsCompleted;
        await connected.Task.WaitAsync(Patience);

        // Assert
        Assert.That(gettingNode, Is.True);
        Assert.That(runtime.IsGettingNode(PluginUuid), Is.False);
        Assert.That(runtime.StatusOf(PluginUuid), Does.StartWith("Runs in its own process"));
    }

    [Test]
    public async Task Start_NodeCannotBeDownloaded_StopsWithTheReasonAndCanTryAgain()
    {
        // Arrange
        using var runtime = new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), static (_, _) => { }) { Node = NewRuntime() };
        using var changed = new SemaphoreSlim(0);
        runtime.StatusChanged += _ => changed.Release();

        // Act
        runtime.Start(WritePlugin());
        var gaveUp = await changed.WaitAsync(Patience);
        var lacksNode = runtime.LacksNode(PluginUuid);
        var problem = runtime.ProblemOf(PluginUuid);
        var triesAgain = runtime.RestartStopped(PluginUuid);

        // Assert
        Assert.That(gaveUp, Is.True);
        Assert.That(lacksNode, Is.True);
        Assert.That(problem, Does.Contain("Node.js"));
        Assert.That(triesAgain, Is.True);
    }

    private const int NewerMajor = 24;

    /// <summary>
    /// A runtime in which each version of Node.js is a script around this machine's own; the plugin stops at once on the
    /// newer one, like one with parts compiled for the older one.
    /// </summary>
    private StreamDeckRuntime RuntimeWithNodes(int[] majors, Action<string>? log = null)
    {
        var node = NodeRuntime.FindInstalledPrograms(Environment.GetEnvironmentVariable("PATH"))[0];
        var programs = majors.Select(major =>
        {
            var program = Path.Combine(_root, $"node{major}", ProgramName);
            Directory.CreateDirectory(Path.GetDirectoryName(program)!);
            File.WriteAllText(program, $"#!/bin/sh\n[ \"$1\" = --version ] && echo v{major}.0.0 && exit\n{(major == NewerMajor ? "exit 1" : $"exec '{node}' \"$@\"")}\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return program;
        }).ToArray();
        return new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), (_, message) => log?.Invoke(message))
        {
            RestartDelays = [TimeSpan.FromMilliseconds(10)],
            Node = new NodeRuntime(new HttpClient(new Site(this)), NodeDirectory) { InstalledPrograms = () => programs, RetryDelays = [] },
        };
    }

    private static async Task<bool> UntilAsync(StreamDeckRuntime runtime, Func<bool> condition)
    {
        using var changed = new SemaphoreSlim(0);
        void OnChanged(string uuid) => changed.Release();
        runtime.StatusChanged += OnChanged;
        try
        {
            while (!condition())
            {
                if (!await changed.WaitAsync(Patience))
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            runtime.StatusChanged -= OnChanged;
        }
    }

    private static void AssumeScriptsCanBeNode() =>
        Assume.That(NodeJs.IsAvailable && !OperatingSystem.IsWindows(), "Needs Node.js, and a system where a script can stand in for it");

    [TestCase(null, 20)]
    [TestCase("\"20\"", 20)]
    [TestCase("\"22\"", 22)]
    [TestCase("\"24\"", null)]
    public async Task OfferedNodeOf_APluginThatStoppedOnNode24_IsTheOlderOneItWasMadeFor(string? madeFor, int? expected)
    {
        // Arrange
        AssumeScriptsCanBeNode();
        using var runtime = RuntimeWithNodes([NewerMajor]);

        // Act
        runtime.Start(WritePlugin(madeFor));
        var stopped = await UntilAsync(runtime, () => runtime.ProblemOf(PluginUuid) is not null);

        // Assert
        Assert.That(stopped, Is.True);
        Assert.That(runtime.OfferedNodeOf(PluginUuid), Is.EqualTo(expected));
    }

    [Test]
    public async Task UseOfferedNode_APluginThatStopped_RunsOnTheOlderOneAlsoNextTime()
    {
        // Arrange
        AssumeScriptsCanBeNode();
        var manifest = WritePlugin("\"20\"");
        using (var runtime = RuntimeWithNodes([NewerMajor, 20]))
        {
            runtime.Start(manifest);
            await UntilAsync(runtime, () => runtime.ProblemOf(PluginUuid) is not null);

            // Act
            var used = runtime.UseOfferedNode(PluginUuid);

            // Assert
            Assert.That(used, Is.True);
            Assert.That(runtime.ProblemOf(PluginUuid), Is.Null);
        }

        var connected = new TaskCompletionSource();
        using var next = RuntimeWithNodes([NewerMajor, 20], message =>
        {
            if (message.EndsWith("connected.", StringComparison.Ordinal))
            {
                connected.TrySetResult();
            }
        });
        next.Start(manifest);
        await connected.Task.WaitAsync(Patience);
        Assert.That(next.OfferedNodeOf(PluginUuid), Is.Null);
    }
}
