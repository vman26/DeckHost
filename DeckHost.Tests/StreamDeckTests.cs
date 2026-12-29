using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Models;
using DeckHost.Core.Plugins;
using DeckHost.Core.Rendering;
using DeckHost.Core.State;
using DeckHost.Core.StreamDeck;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace DeckHost.Tests;

public sealed class StreamDeckTests : IDisposable
{
    private const string PluginUuid = "com.deckhost.test";
    private const string ActionUuid = "com.deckhost.test.action";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"deckhost-sd-{Guid.NewGuid():N}");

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

    private const string OpenActionCatalog = """
        { "com.elgato.counter": { "name": "Counter", "author": "Elgato", "repository": "https://github.com/elgatosf/streamdeck-counter",
          "download_url": "https://example.com/counter.streamDeckPlugin", "description": "Sample" } }
        """;

    private const string ElgatoArchive = """
        [ { "id": "com.elgato.counter", "name": "Counter", "author": "Elgato", "link": "https://developer.elgato.com", "version": "1.4" },
          { "name": "no id" } ]
        """;

    private const string HelloTitle = "Hello";
    private const string PluginScriptName = "plugin.js";
    private const string HtmlPage = "index.html";
    private const string KeyId = "key.0";

    [Test]
    public void LoadGlobalSettings_WhileThePluginSavesThem_NeverComesBackEmpty()
    {
        // Arrange
        const string Key = "clientId";
        const string Value = "1234";
        const int Rounds = 400;
        using var runtime = new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), static (_, _) => { });
        runtime.SaveGlobalSettings(PluginUuid, new JsonObject { [Key] = Value });
        var lost = 0;

        // Act: the plugin's connection saves while the settings page's connection reads, as in DeckHost.
        var writer = Task.Run(() =>
        {
            for (var round = 0; round < Rounds; round++)
            {
                runtime.SaveGlobalSettings(PluginUuid, new JsonObject { [Key] = Value, ["round"] = round });
            }
        });
        var reader = Task.Run(() =>
        {
            for (var round = 0; round < Rounds; round++)
            {
                if (runtime.LoadGlobalSettings(PluginUuid)[Key]?.GetValue<string>() != Value)
                {
                    Interlocked.Increment(ref lost);
                }
            }
        });
        Task.WaitAll(writer, reader);

        // Assert
        Assert.That(lost, Is.Zero);
    }

    [Test]
    public void LoadGlobalSettings_NothingSavedYet_IsEmpty()
    {
        // Arrange
        using var runtime = new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), static (_, _) => { });

        // Act
        var settings = runtime.LoadGlobalSettings(PluginUuid);

        // Assert
        Assert.That(settings.AsObject(), Is.Empty);
    }

    [Test]
    public void WriteJson_ASettingsFile_IsWrittenWholeWithoutATemporaryFile()
    {
        // Arrange
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, PluginUuid + ".global.json");
        const string Key = "clientSecret";
        const string Value = "secret";

        // Act
        StreamDeckRuntime.WriteJson(path, new JsonObject { [Key] = Value });

        // Assert
        Assert.That(JsonNode.Parse(File.ReadAllText(path))?[Key]?.GetValue<string>(), Is.EqualTo(Value));
        Assert.That(File.Exists(path + ".tmp"), Is.False);
    }

    [Test]
    public void KeepPreviousLog_ALogFromTheLastRun_IsKeptAsThePreviousLog()
    {
        // Arrange
        Directory.CreateDirectory(_root);
        var logPath = Path.Combine(_root, PluginUuid + ".log");
        const string LastRun = "panicked at src/client.rs";
        File.WriteAllText(logPath, LastRun);

        // Act
        StreamDeckRuntime.KeepPreviousLog(logPath);

        // Assert
        Assert.That(File.Exists(logPath), Is.False);
        Assert.That(File.ReadAllText(StreamDeckRuntime.PreviousLogPath(logPath)), Is.EqualTo(LastRun));
    }

    [Test]
    public void KeepPreviousLog_NoLogYet_DoesNothing()
    {
        // Arrange
        Directory.CreateDirectory(_root);
        var logPath = Path.Combine(_root, PluginUuid + ".log");

        // Act
        StreamDeckRuntime.KeepPreviousLog(logPath);

        // Assert
        Assert.That(File.Exists(StreamDeckRuntime.PreviousLogPath(logPath)), Is.False);
    }

    [Test]
    public void PreviousLogPath_APluginLog_IsNextToIt()
    {
        // Arrange
        var logPath = Path.Combine(_root, "me.amankhanna.oadiscord.log");

        // Act
        var previous = StreamDeckRuntime.PreviousLogPath(logPath);

        // Assert
        Assert.That(previous, Is.EqualTo(Path.Combine(_root, "me.amankhanna.oadiscord.previous.log")));
    }

    [Test]
    public void ParseOpenActionCatalog_AnEntry_ReadsItsFieldsAndDownload()
    {
        // Act
        var open = Expect.Single(PluginStore.ParseOpenActionCatalog(OpenActionCatalog));

        // Assert
        Assert.That((open.Id, open.Name, open.Source, open.DownloadUrl), Is.EqualTo(("com.elgato.counter", "Counter", PluginStore.OpenActionSource, "https://example.com/counter.streamDeckPlugin")));
    }

    [Test]
    public void ParseElgatoArchiveCatalog_AnEntryWithAnId_GetsTheArchivesDownloadAndVersion()
    {
        // Act
        var archived = Expect.Single(PluginStore.ParseElgatoArchiveCatalog(ElgatoArchive));

        // Assert
        Assert.That(archived.DownloadUrl, Is.EqualTo("https://plugins.amankhanna.me/rezipped/com.elgato.counter.zip"));
        Assert.That(archived.Version, Is.EqualTo("1.4"));
    }

    private static System.Text.Json.Nodes.JsonObject Json(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();

    [Test]
    public void Merge_PlainDialFeedbackValues_AreKept()
    {
        // Act
        var feedback = DialFeedback.Merge(null, Json("""{ "title": "Volume", "value": "42%", "indicator": 42 }"""));

        // Assert
        Assert.That(feedback, Is.EqualTo(new DialFeedback("Volume", "42%", 0.42)));
    }

    [Test]
    public void Merge_APartialUpdateWithObjectItems_KeepsTheRestAndClampsTheIndicator()
    {
        // Arrange
        var feedback = DialFeedback.Merge(null, Json("""{ "title": "Volume", "value": "42%", "indicator": 42 }"""));

        // Act (items may also be objects with a value and layout details)
        feedback = DialFeedback.Merge(feedback, Json("""{ "value": { "value": 55, "color": "#fff" }, "indicator": { "value": "130" }, "icon": "ignored" }"""));

        // Assert
        Assert.That(feedback, Is.EqualTo(new DialFeedback("Volume", "55", 1d)));
    }

    [Test]
    public void Merge_AnItemSetToNothing_IsCleared()
    {
        // Arrange
        var feedback = DialFeedback.Merge(null, Json("""{ "title": "Volume", "value": "55", "indicator": 1 }"""));

        // Act
        feedback = DialFeedback.Merge(feedback, Json("""{ "indicator": null }"""));

        // Assert
        Assert.That(feedback, Is.EqualTo(new DialFeedback("Volume", "55", null)));
    }

    [Test]
    public void Merge_NoUpdate_KeepsTheFeedback()
    {
        // Arrange
        var feedback = new DialFeedback("Volume", "55", null);

        // Act
        var merged = DialFeedback.Merge(feedback, null);

        // Assert
        Assert.That(merged, Is.EqualTo(feedback));
    }

    [Test]
    public void Load_ACodePathPlugin_ReadsItsManifestAndIsNotHtml()
    {
        // Arrange
        var directory = WritePlugin(PluginScriptName);

        // Act
        var manifest = StreamDeckManifest.Load(directory);

        // Assert
        Assert.That(manifest.Uuid, Is.EqualTo(PluginUuid));
        Assert.That(manifest.CodePath, Is.EqualTo(PluginScriptName));
        Assert.That(manifest.UnsupportedReason, Is.Null);
        Assert.That(Expect.Single(manifest.Actions).SupportsKeypad, Is.True);
        Assert.That(manifest.IsHtml, Is.False);
    }

    [Test]
    public void Load_AnHtmlPlugin_IsRecognizedAsHtmlAndSupported()
    {
        // Arrange
        var directory = WritePlugin(HtmlPage, uuid: "com.deckhost.html");

        // Act
        var html = StreamDeckManifest.Load(directory);

        // Assert
        Assert.That(html.UnsupportedReason, Is.Null);
        Assert.That(html.IsHtml, Is.True);
    }

    /// <summary>A plugin folder as the Elgato Marketplace protects it: the manifest starts with ELGATO, the rest is encrypted.</summary>
    private string WriteProtectedPlugin()
    {
        var directory = WritePlugin(HtmlPage);
        File.WriteAllBytes(Path.Combine(directory, "manifest.json"), [.. "ELGATO"u8, 0x01, 0x9F, 0x00, 0xC3, 0x7B, 0xE2]);
        return directory;
    }

    [Test]
    public void Load_AProtectedPlugin_ThrowsWithItsId()
    {
        // Arrange
        var directory = WriteProtectedPlugin();

        // Act
        void Load() => StreamDeckManifest.Load(directory);

        // Assert
        Assert.That(Load, Throws.TypeOf<ProtectedPluginException>().With.Property(nameof(ProtectedPluginException.PluginId)).EqualTo(PluginUuid));
    }

    [TestCase("")]
    [TestCase("ELG")]
    [TestCase("not json")]
    public void Load_ABrokenManifest_IsNotCalledProtected(string content)
    {
        // Arrange
        var directory = WritePlugin(HtmlPage);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), content);

        // Act
        void Load() => StreamDeckManifest.Load(directory);

        // Assert
        Assert.That(Load, Throws.InstanceOf<System.Text.Json.JsonException>());
    }

    [Test]
    public void Install_AProtectedPlugin_SaysItIsLockedAndWhereToLook()
    {
        // Arrange
        using var runtime = NewRuntime();
        using var catalog = NewCatalog(runtime);
        var package = PackPlugin(WriteProtectedPlugin());

        // Act
        void Install() => catalog.Install(package);

        // Assert
        Assert.That(Install, Throws.TypeOf<PluginException>().With.Message.StartsWith($"{PluginUuid} is locked").And.Message.Contains("author's own download"));
    }

    [Test]
    public void Install_AProtectedUpdate_KeepsTheInstalledVersion()
    {
        // Arrange
        using var runtime = NewRuntime();
        using var catalog = NewCatalog(runtime);
        InstallWrapped(catalog);
        var package = PackPlugin(WriteProtectedPlugin());

        // Act
        void Install() => catalog.Install(package);

        // Assert
        Assert.That(Install, Throws.TypeOf<PluginException>());
        Assert.That(StreamDeckManifest.Load(Path.Combine(catalog.StreamDeckDirectory, PluginUuid + ".sdPlugin")).Name, Is.EqualTo("Test"));
    }

    [Test]
    public void Load_AProtectedPluginInThePluginsFolder_IsListedAsLocked()
    {
        // Arrange
        using var runtime = NewRuntime();
        var folder = Path.Combine(_root, "plugins", "streamdeck");
        Directory.CreateDirectory(folder);
        Directory.Move(WriteProtectedPlugin(), Path.Combine(folder, PluginUuid + ".sdPlugin"));

        // Act
        using var catalog = NewCatalog(runtime);

        // Assert
        Assert.That(catalog.Entries.Select(static entry => entry.Error), Has.Some.StartsWith($"{PluginUuid} is locked"));
    }

    [Test]
    public void Check_AProtectedPackage_SaysItIsLocked()
    {
        // Arrange
        var package = PackPlugin(WriteProtectedPlugin());

        // Act
        var problems = PluginDiagnostics.Check(package);

        // Assert
        Assert.That(Expect.Single(problems).Message, Does.StartWith($"{PluginUuid} is locked"));
    }

    private PluginEntry InstallWrapped(PluginCatalog catalog)
    {
        // A .zip that contains the real .streamDeckPlugin, as some downloads do.
        var inner = PackPlugin(WritePlugin(HtmlPage));
        var outer = Path.Combine(_root, "outer.zip");
        using (var archive = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(inner, "com.deckhost.test.streamDeckPlugin");
        }

        return catalog.Install(outer);
    }

    private PluginCatalog NewCatalog(StreamDeckRuntime runtime)
    {
        var catalog = new PluginCatalog(Path.Combine(_root, "plugins"), [new FakeDevicePlugin()], [], [], runtime);
        catalog.Load();
        return catalog;
    }

    private StreamDeckRuntime NewRuntime(Action<string, string>? log = null, params TimeSpan[] restartDelays)
    {
        var runtime = new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), log ?? ((_, _) => { }));
        if (restartDelays.Length > 0)
        {
            runtime.RestartDelays = restartDelays;
        }

        return runtime;
    }

    [Test]
    public void Install_AStreamDeckPluginWrappedInAnotherArchive_InstallsTheInnerOne()
    {
        // Arrange
        using var runtime = NewRuntime();
        using var catalog = NewCatalog(runtime);

        // Act
        var entry = InstallWrapped(catalog);

        // Assert
        Assert.That(entry.Id, Is.EqualTo(PluginUuid));
        Assert.That(entry.Source, Is.EqualTo(PluginCatalog.StreamDeckSource));
        Assert.That(entry.Error, Is.Not.Null, "an HTML plugin: installed, but can't run");
        Assert.That(Directory.Exists(Path.Combine(catalog.StreamDeckDirectory, PluginUuid + ".sdPlugin")), Is.True);
    }

    [Test]
    public void Uninstall_AnInstalledStreamDeckPlugin_RemovesItsFolder()
    {
        // Arrange
        using var runtime = NewRuntime();
        using var catalog = NewCatalog(runtime);
        InstallWrapped(catalog);

        // Act
        catalog.Uninstall(PluginUuid);

        // Assert
        Assert.That(Directory.Exists(Path.Combine(catalog.StreamDeckDirectory, PluginUuid + ".sdPlugin")), Is.False);
    }

    private sealed record RunningPlugin(StreamDeckRuntime Runtime, PluginCatalog Catalog, DeviceHostService Host, VariableStore Store, IDeckAction Action) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            Store.Dispose();
            Catalog.Dispose();
            Runtime.Dispose();
        }
    }

    /// <summary>Installs a Node plugin made from <paramref name="script"/>, puts its action on key.0 and starts the host.</summary>
    private Task<RunningPlugin> StartNodePluginAsync(string script, StreamDeckRuntime runtime, PluginCatalog catalog, params string[] controlIds) =>
        StartNodePluginAsync(script, runtime, catalog, [], controlIds);

    /// <summary>As above, with <paramref name="otherLayouts"/> (control ids per layout, "p2", "p3"…) to switch to.</summary>
    private async Task<RunningPlugin> StartNodePluginAsync(string script, StreamDeckRuntime runtime, PluginCatalog catalog, string[][] otherLayouts, params string[] controlIds)
    {
        var plugin = new FakeDevicePlugin();
        runtime.DevicesProvider = () => plugin.Devices;
        Assert.That(catalog.Install(PackPlugin(WritePlugin(PluginScriptName, script: script))).Error, Is.Null);
        var store = new VariableStore();
        var host = new DeviceHostService([plugin], catalog.EnabledApplicationPlugins, store);
        var reference = new ActionReference(PluginUuid, "Test", ActionUuid, "Test action", InputCapabilities.None, OutputCapabilities.None);
        List<ControlBinding> Bindings(IEnumerable<string> ids) =>
            ids.Select(controlId => new ControlBinding(controlId, ProfileActionKind.Single, reference, new ControlAppearance(), [])).ToList();
        host.SetProfiles(
        [
            new DeviceProfile("p1", "P", FakeDevicePlugin.DeviceId, Bindings(controlIds.Length == 0 ? [KeyId] : controlIds)),
            .. otherLayouts.Select((ids, index) => new DeviceProfile($"p{index + 2}", $"P{index + 2}", FakeDevicePlugin.DeviceId, Bindings(ids))),
        ]);
        await host.StartAsync(CancellationToken.None);
        var action = catalog.EnabledApplicationPlugins.Single(candidate => candidate.Id == PluginUuid).Actions.Single();
        return new RunningPlugin(runtime, catalog, host, store, action);
    }

    private static void PressKey(DeviceHostService host) =>
        host.SimulateInput(new DeviceInputEvent(FakeDevicePlugin.DeviceId, KeyId, InputCapabilities.Press, 1));

    [Test]
    public async Task WillAppear_ANodePlugin_SetsItsTitle()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((level, message) => { lock (logs) { logs.Add($"{level}: {message}"); } });
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(TestPluginScript, runtime, catalog);

        // Assert
        Assert.That(await WaitForTitleAsync(running.Action, HelloTitle), Is.True, "willAppear → setTitle: " + string.Join(" | ", logs));
    }

    private const string SlowAppearScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        let busy = false;
        let settled = 0;
        const log = message => socket.send(JSON.stringify({ event: 'logMessage', payload: { message } }));
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event !== 'willAppear') return;
          if (busy) log('overlap');
          busy = true;
          setTimeout(() => { busy = false; settled++; log(`settled ${settled}`); }, 50);
        };
        """;

    [Test]
    public async Task WillAppear_SeveralKeysAtOnce_ReachThePluginOneAfterAnother()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(SlowAppearScript, runtime, catalog, "key.0", "key.1", "key.2");
        for (var attempt = 0; attempt < 100 && !logs.ToList().Any(line => line.EndsWith("settled 3", StringComparison.Ordinal)); attempt++)
        {
            await Task.Delay(100);
        }

        // Assert
        var seen = logs.ToList();
        Assert.That(seen.Any(line => line.EndsWith("settled 3", StringComparison.Ordinal)), Is.True, string.Join(" | ", seen));
        Assert.That(seen.Any(line => line.EndsWith("overlap", StringComparison.Ordinal)), Is.False, string.Join(" | ", seen));
    }

    private const string CountingAppearScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        let appeared = 0;
        const log = message => socket.send(JSON.stringify({ event: 'logMessage', payload: { message } }));
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') { appeared++; setTimeout(() => log(`settled ${appeared}`), 50); }
          if (data.event === 'keyDown') log(`keyDown after ${appeared}`);
        };
        """;

    [Test]
    public async Task KeyDown_WhileKeysAreStillAppearing_ReachesThePluginAfterThem()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        const int keyCount = 3;
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(CountingAppearScript, runtime, catalog, "key.0", "key.1", "key.2");
        for (var attempt = 0; attempt < 100 && !Snapshot(logs).Any(line => line.EndsWith("settled 1", StringComparison.Ordinal)); attempt++)
        {
            await Task.Delay(20);
        }

        // Act
        PressKey(running.Host);
        for (var attempt = 0; attempt < 100 && !Snapshot(logs).Any(line => line.Contains("keyDown after", StringComparison.Ordinal)); attempt++)
        {
            await Task.Delay(50);
        }

        // Assert
        var seen = Snapshot(logs);
        Assert.That(seen.Any(line => line.EndsWith($"keyDown after {keyCount}", StringComparison.Ordinal)), Is.True, string.Join(" | ", seen));
    }

    private static List<string> Snapshot(List<string> logs)
    {
        lock (logs)
        {
            return [.. logs];
        }
    }

    private const string AppearLogScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        const log = message => socket.send(JSON.stringify({ event: 'logMessage', payload: { message } }));
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear' || data.event === 'willDisappear') setTimeout(() => log(`got ${data.event}`), 50);
        };
        """;

    [Test]
    public async Task WillAppear_LeavingAndComingBackWhileKeysStillWait_SendsEachKeyOnce()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        string[] keys = ["key.0", "key.1", "key.2"];
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogScript, runtime, catalog, [[]], keys);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear", StringComparison.Ordinal));

        // Act
        running.Host.SetActiveProfile("p2");
        await running.Host.WhenIdleAsync();
        running.Host.SetActiveProfile("p1");
        await WaitForLogAsync(logs, lines => lines.Count(line => line.EndsWith("got willAppear", StringComparison.Ordinal)) >= keys.Length);
        await Task.Delay(TimeSpan.FromSeconds(1)); // anything still queued would arrive by now

        // Assert
        var seen = Snapshot(logs);
        Assert.That(seen.Count(line => line.EndsWith("got willAppear", StringComparison.Ordinal)), Is.EqualTo(keys.Length), string.Join(" | ", seen));
        Assert.That(seen.Count(line => line.EndsWith("got willDisappear", StringComparison.Ordinal)), Is.Zero, string.Join(" | ", seen));
    }

    private const string AppearLogTitleScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        const send = message => socket.send(JSON.stringify(message));
        socket.onopen = () => send({ event: value('-registerEvent'), uuid: value('-pluginUUID') });
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') send({ event: 'setTitle', context: data.context, payload: { title: 'Ready' } });
          if (data.event.startsWith('will') || data.event === 'keyDown') send({ event: 'logMessage', payload: { message: `got ${data.event} ${data.context.split('|')[1]}` } });
        };
        """;

    private static int CountLog(List<string> logs, string ending) =>
        Snapshot(logs).Count(line => line.EndsWith(ending, StringComparison.Ordinal));

    [Test]
    public async Task SetActiveProfile_ComingBackToALoadedLayout_LoadsNothingAgain()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogTitleScript, runtime, catalog, [[]], KeyId);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p1", StringComparison.Ordinal));

        // Act
        running.Host.SetActiveProfile("p2");
        await running.Host.WhenIdleAsync();
        running.Host.SetActiveProfile("p1");
        await running.Host.WhenIdleAsync();
        PressKey(running.Host);
        await WaitForLogAsync(logs, line => line.EndsWith("got keyDown p1", StringComparison.Ordinal));

        // Assert
        Assert.That(CountLog(logs, "got keyDown p1"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
        Assert.That(CountLog(logs, "got willAppear p1"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
        Assert.That(CountLog(logs, "got willDisappear p1"), Is.Zero, string.Join(" | ", Snapshot(logs)));
    }

    private const string StepSettingsScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        const send = message => socket.send(JSON.stringify(message));
        socket.onopen = () => send({ event: value('-registerEvent'), uuid: value('-pluginUUID') });
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') send({ event: 'setTitle', context: data.context, payload: { title: 'Ready' } });
          if (data.event === 'keyDown') send({ event: 'logMessage', payload: { message: `pressed in ${data.payload.settings.room}` } });
        };
        """;

    [Test]
    public async Task Press_AMultiActionWithTheSameActionTwice_SendsEachStepsOwnSettings()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        const string Profile = "steps";
        string[] rooms = ["Office", "Kitchen"];
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(StepSettingsScript, runtime, catalog);
        var steps = rooms.Select((room, index) =>
        {
            runtime.SetControlSettings(new ControlSlot(FakeDevicePlugin.DeviceId, Profile, KeyId), ActionUuid, new System.Text.Json.Nodes.JsonObject { ["room"] = room }, room);
            return new MultiActionStep(index, new ActionReference(PluginUuid, "Test", ActionUuid, "Test action", InputCapabilities.None, OutputCapabilities.None,
                ActionSettings.Empty.With(StepInstance.Key, room)));
        }).ToList();
        running.Host.SetProfiles([new DeviceProfile(Profile, "Steps", FakeDevicePlugin.DeviceId,
            [new ControlBinding(KeyId, ProfileActionKind.MultiAction, new ActionReference("none", "None", "none", "None", InputCapabilities.None, OutputCapabilities.None), new ControlAppearance(), steps)])]);
        running.Host.SetActiveProfile(Profile);
        await running.Host.WhenIdleAsync();

        // Act
        PressKey(running.Host);
        await WaitForLogAsync(logs, line => line.EndsWith("pressed in " + rooms[^1], StringComparison.Ordinal));

        // Assert
        Assert.That(rooms.Select(room => CountLog(logs, "pressed in " + room)), Is.EqualTo(new[] { 1, 1 }), string.Join(" | ", Snapshot(logs)));
    }

    [Test]
    public async Task SetActiveProfile_AwayLongerThanTheKeepAlive_TellsThePluginTheKeyIsGone()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        runtime.HiddenKeepAlive = TimeSpan.FromMilliseconds(50);
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogTitleScript, runtime, catalog, [[]], KeyId);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p1", StringComparison.Ordinal));

        // Act
        running.Host.SetActiveProfile("p2");
        await WaitForLogAsync(logs, line => line.EndsWith("got willDisappear p1", StringComparison.Ordinal));

        // Assert
        Assert.That(CountLog(logs, "got willDisappear p1"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
    }

    [Test]
    public async Task SetActiveProfile_AnotherLayoutWithKeysOfThePlugin_ReplacesTheHiddenKeys()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogTitleScript, runtime, catalog, [[KeyId]], KeyId);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p1", StringComparison.Ordinal));

        // Act
        running.Host.SetActiveProfile("p2");
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p2", StringComparison.Ordinal));

        // Assert
        var events = Snapshot(logs).Where(line => line.Contains("got will", StringComparison.Ordinal)).Select(line => line[line.IndexOf("got", StringComparison.Ordinal)..]);
        Assert.That(events, Is.EqualTo(new[] { "got willAppear p1", "got willDisappear p1", "got willAppear p2" }));
    }

    [Test]
    public async Task Render_AKeyThatLoadedBeforeAndAppearsAgain_DoesNotShowItLoading()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        using var runtime = NewRuntime();
        runtime.LoadingGrace = TimeSpan.FromMinutes(1);
        runtime.LoadingDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(LateTitleScript, runtime, catalog, [[KeyId]], KeyId);
        await WaitForTitleAsync(running.Action, "Ready");
        running.Host.SetActiveProfile("p2"); // Also has a key of the plugin, so the first layout's key really goes.
        await running.Host.WhenIdleAsync();

        // Act
        running.Host.SetActiveProfile("p1");
        await running.Host.WhenIdleAsync();

        // Assert
        Assert.That(ShowsLoading(running.Action), Is.False);
    }

    private const string SlowStartScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        const send = message => socket.send(JSON.stringify(message));
        const log = message => send({ event: 'logMessage', payload: { message } });
        let ready = false;
        let busy = 0;
        let settled = 0;
        let waiting = [];
        const appear = data => {
          if (busy++ > 0) log('overlap');
          log(`initializing ${data.context.split('|')[1]}`);
          setTimeout(() => { send({ event: 'setTitle', context: data.context, payload: { title: 'Ready' } }); busy--; settled++; log(`settled ${settled}`); }, 200);
        };
        socket.onopen = () => send({ event: value('-registerEvent'), uuid: value('-pluginUUID') });
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event !== 'willAppear') return;
          if (ready) return appear(data);
          waiting.push(data);
          if (waiting.length === 1) setTimeout(() => { ready = true; waiting.forEach(appear); }, 1500);
        };
        """;

    [Test]
    public async Task WillAppear_APluginSlowToHandleItsFirstKey_GetsTheOtherKeysAfterIt()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        string[] keys = ["key.0", "key.1", "key.2"];
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(SlowStartScript, runtime, catalog, keys);
        await WaitForLogAsync(logs, line => line.EndsWith($"settled {keys.Length}", StringComparison.Ordinal));

        // Assert
        Assert.That(CountLog(logs, $"settled {keys.Length}"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
        Assert.That(CountLog(logs, "overlap"), Is.Zero, string.Join(" | ", Snapshot(logs)));
    }

    [Test]
    public async Task Preload_KeysOnlyInAnotherLayout_LoadBeforeItIsOpened()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        runtime.PreloadDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogTitleScript, runtime, catalog, [[], [KeyId]], "key.0");
        running.Host.SetActiveProfile("p2"); // Without keys of the plugin.

        // Act
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p3", StringComparison.Ordinal));
        running.Host.SetActiveProfile("p3");
        await running.Host.WhenIdleAsync();
        PressKey(running.Host);
        await WaitForLogAsync(logs, line => line.EndsWith("got keyDown p3", StringComparison.Ordinal));

        // Assert
        Assert.That(CountLog(logs, "got willAppear p3"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
        Assert.That(CountLog(logs, "got keyDown p3"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
    }

    [Test]
    public async Task Preload_WhileAKeyOfThePluginIsVisible_LeavesTheOtherLayoutsAlone()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        runtime.PreloadDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(AppearLogTitleScript, runtime, catalog, [[KeyId]], KeyId);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p1", StringComparison.Ordinal));
        await Task.Delay(TimeSpan.FromSeconds(1)); // a preload would have arrived by now

        // Assert
        Assert.That(CountLog(logs, "got willAppear p2"), Is.Zero, string.Join(" | ", Snapshot(logs)));
    }

    [Test]
    public async Task SetProfiles_AHiddenKeyIsRemoved_TellsThePluginItIsGone()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogTitleScript, runtime, catalog, [[]], KeyId);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p1", StringComparison.Ordinal));
        running.Host.SetActiveProfile("p2");
        await running.Host.WhenIdleAsync();

        // Act
        running.Host.SetProfiles([new DeviceProfile("p2", "P2", FakeDevicePlugin.DeviceId, [])]);
        await WaitForLogAsync(logs, line => line.EndsWith("got willDisappear p1", StringComparison.Ordinal));

        // Assert
        Assert.That(CountLog(logs, "got willDisappear p1"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
    }

    private const string BusyAppearScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        let busy = false;
        let settled = 0;
        const log = message => socket.send(JSON.stringify({ event: 'logMessage', payload: { message } }));
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event !== 'willAppear') return;
          if (busy) log('overlap');
          busy = true;
          setTimeout(() => { busy = false; settled++; socket.send(JSON.stringify({ event: 'setTitle', context: data.context, payload: { title: 'Ready' } })); log(`settled ${settled}`); }, 300);
        };
        """;

    [Test]
    public async Task WillAppear_APluginThatAnswersSlowly_GetsTheNextKeyOnlyAfterItsAnswer()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        string[] folderKeys = ["key.1", "key.2", "key.3"];
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(BusyAppearScript, runtime, catalog, [folderKeys], KeyId);
        await WaitForLogAsync(logs, line => line.EndsWith("settled 1", StringComparison.Ordinal));

        // Act
        running.Host.SetActiveProfile("p2");
        await WaitForLogAsync(logs, line => line.EndsWith($"settled {folderKeys.Length + 1}", StringComparison.Ordinal));

        // Assert
        var seen = Snapshot(logs);
        Assert.That(seen.Any(line => line.EndsWith($"settled {folderKeys.Length + 1}", StringComparison.Ordinal)), Is.True, string.Join(" | ", seen));
        Assert.That(seen.Any(line => line.EndsWith("overlap", StringComparison.Ordinal)), Is.False, string.Join(" | ", seen));
    }

    private const string LateTitleScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') setTimeout(() => socket.send(JSON.stringify({ event: 'setTitle', context: data.context, payload: { title: 'Ready' } })), 1500);
        };
        """;

    private static bool ShowsLoading(IDeckAction action)
    {
        var context = new CapturingRenderContext();
        action.Render(context);
        return context.Fills.Contains(KeyStatus.LoadingDot);
    }

    [Test]
    public async Task Render_BeforeThePluginAnswersForAKey_ShowsTheKeyLoading()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        using var runtime = NewRuntime();
        runtime.LoadingGrace = TimeSpan.FromMinutes(1);
        runtime.LoadingDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(LateTitleScript, runtime, catalog);
        await running.Host.WhenIdleAsync();

        // Assert
        Assert.That(ShowsLoading(running.Action), Is.True);
    }

    [Test]
    public async Task Render_AfterThePluginAnsweredForTheKey_NoLongerShowsItLoading()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        using var runtime = NewRuntime();
        runtime.LoadingGrace = TimeSpan.FromMinutes(1);
        runtime.LoadingDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(LateTitleScript, runtime, catalog);

        // Act
        var answered = await WaitForTitleAsync(running.Action, "Ready");

        // Assert
        Assert.That(answered, Is.True, "setTitle");
        Assert.That(ShowsLoading(running.Action), Is.False);
    }

    [Test]
    public async Task Render_APluginThatSendsNothingForTheKey_StopsShowingItLoadingAfterTheGrace()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        runtime.LoadingGrace = TimeSpan.FromMilliseconds(100);
        runtime.LoadingDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(AppearLogScript, runtime, catalog);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear", StringComparison.Ordinal));

        // Act
        var stillLoading = true;
        for (var attempt = 0; attempt < 100 && stillLoading; attempt++)
        {
            await Task.Delay(50);
            stillLoading = ShowsLoading(running.Action);
        }

        // Assert
        Assert.That(stillLoading, Is.False);
    }

    [Test]
    public async Task Render_APressWaitingForKeysStillAppearing_ShowsThePressWaiting()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        runtime.AppearMaxWait = TimeSpan.FromSeconds(5);
        runtime.AppearQuietTime = TimeSpan.FromSeconds(2);
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(CountingAppearScript, runtime, catalog, "key.0", "key.1", "key.2");
        await WaitForLogAsync(logs, line => line.EndsWith("settled 1", StringComparison.Ordinal));

        // Act
        PressKey(running.Host);
        await running.Host.WhenIdleAsync();

        // Assert
        var context = new CapturingRenderContext();
        running.Action.Render(context);
        Assert.That(context.Fills, Does.Contain(KeyStatus.PressWaitingDot));
    }

    private static Task WaitForLogAsync(List<string> logs, Func<string, bool> line) =>
        WaitForLogAsync(logs, lines => lines.Any(line));

    private static async Task WaitForLogAsync(List<string> logs, Func<List<string>, bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(Snapshot(logs)); attempt++)
        {
            await Task.Delay(25);
        }
    }

    [Test]
    public async Task KeyDown_ANodePlugin_AnswersWithAnUpdatedTitle()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        using var runtime = NewRuntime();
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(TestPluginScript, runtime, catalog);
        await WaitForTitleAsync(running.Action, HelloTitle);

        // Act
        PressKey(running.Host);

        // Assert
        Assert.That(await WaitForTitleAsync(running.Action, "Pressed 1"), Is.True, "keyDown → setTitle");
    }

    [Test]
    public async Task SetSettings_ANodePlugin_GetsTheStoredSettingsBackWithTheNextEvent()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        using var runtime = NewRuntime();
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(TestPluginScript, runtime, catalog);
        await WaitForTitleAsync(running.Action, HelloTitle);
        PressKey(running.Host);
        await WaitForTitleAsync(running.Action, "Pressed 1");

        // Act
        PressKey(running.Host);

        // Assert
        Assert.That(await WaitForTitleAsync(running.Action, "Pressed 2"), Is.True, "settings round trip");
    }

    private const string PidTitleScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') socket.send(JSON.stringify({ event: 'setTitle', context: data.context, payload: { title: `Hello ${process.pid}` } }));
        };
        """;

    private static async Task<string?> WaitForTitleStartingAsync(IDeckAction action, string prefix, string? not = null)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var context = new CapturingRenderContext();
            action.Render(context);
            if (context.Texts.FirstOrDefault(text => text.StartsWith(prefix, StringComparison.Ordinal) && text != not) is { } title)
            {
                return title;
            }

            await Task.Delay(50);
        }

        return null;
    }

    private static readonly TimeSpan ShortRestartDelay = TimeSpan.FromMilliseconds(100);

    [Test]
    public async Task OnProcessExited_APluginWhoseProcessDies_IsRestartedAndItsKeysComeBack()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine");
        using var runtime = NewRuntime(null, ShortRestartDelay, ShortRestartDelay);
        using var catalog = NewCatalog(runtime);
        var changes = 0;
        catalog.Changed += (_, _) => Interlocked.Increment(ref changes);
        await using var running = await StartNodePluginAsync(PidTitleScript, runtime, catalog);
        var first = await WaitForTitleStartingAsync(running.Action, "Hello ");
        Assert.That(catalog.Entries.Single(entry => entry.Id == PluginUuid).ProcessStatus, Does.StartWith("Runs in its own process (pid"));

        // Act (the plugin's process dies: it's started again and told what's on the device)
        Process.GetProcessById(int.Parse(first!["Hello ".Length..], System.Globalization.CultureInfo.InvariantCulture)).Kill();
        var second = await WaitForTitleStartingAsync(running.Action, "Hello ", not: first);

        // Assert
        Assert.That(first, Is.Not.Null);
        Assert.That(second, Is.Not.Null);
        Assert.That(catalog.Entries.Single(entry => entry.Id == PluginUuid).ProcessStatus, Does.Contain("restarted 1×"));
        Assert.That(changes >= 2, Is.True);
    }

    /// <summary>MiraBox's older StreamDock Node.js template: port, uuid, register event and language by position.</summary>
    private const string PositionalScript = """
        const [port, uuid, registerEvent] = process.argv.slice(2);
        if (!/^\d+$/.test(port)) process.exit(1);
        const socket = new WebSocket(`ws://127.0.0.1:${port}`);
        socket.onopen = () => socket.send(JSON.stringify({ event: registerEvent, uuid }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') socket.send(JSON.stringify({ event: 'setTitle', context: data.context, payload: { title: 'Positional' } }));
        };
        """;

    [Test]
    public async Task Start_APluginThatReadsItsArgumentsByPosition_ConnectsOnTheSecondTry()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(PositionalScript, runtime, catalog);

        // Assert
        Assert.That(await WaitForTitleAsync(running.Action, "Positional"), Is.True, string.Join(" | ", logs));
        lock (logs)
        {
            Assert.That(logs.Any(message => message.Contains("older StreamDock", StringComparison.Ordinal)), Is.True);
        }
    }

    private static StreamDeckActionManifest ActionFor(params string[] controllers) =>
        new("a", "A", null, null, controllers, [], null, true, true);

    [Test]
    public void SupportsEncoder_AKnobAction_IsADial()
    {
        // Arrange
        var knob = ActionFor("Knob", "Information");

        // Act
        var supportsEncoder = knob.SupportsEncoder;

        // Assert
        Assert.That(supportsEncoder, Is.True);
    }

    [Test]
    public void EncoderController_AKnobAction_IsKnob()
    {
        // Arrange
        var knob = ActionFor("Knob", "Information");

        // Act
        var controller = knob.EncoderController;

        // Assert
        Assert.That(controller, Is.EqualTo("Knob"));
    }

    [Test]
    public void EncoderController_AnActionWithBothKeypadAndEncoder_IsEncoder()
    {
        // Arrange
        var both = ActionFor("Keypad", "Encoder");

        // Act
        var controller = both.EncoderController;

        // Assert
        Assert.That(controller, Is.EqualTo("Encoder"));
    }

    [TestCase("key.3")]
    [TestCase("touch.1")]
    public void ControllerFor_ADialOnlyActionOffAKnob_StaysADial(string controlId)
    {
        // Arrange
        var dial = ActionFor("Encoder");

        // Act
        var controller = dial.ControllerFor(controlId);

        // Assert
        Assert.That(controller, Is.EqualTo("Encoder"));
    }

    [Test]
    public void ControllerFor_AKeyOnlyActionOnAKnob_IsAKey()
    {
        // Arrange
        var key = ActionFor("Keypad");

        // Act
        var controller = key.ControllerFor("encoder.0");

        // Assert
        Assert.That(controller, Is.EqualTo("Keypad"));
    }

    [Test]
    public void ControllerFor_AnActionWithBothOnAKnob_IsADial()
    {
        // Arrange
        var both = ActionFor("Keypad", "Encoder");

        // Act
        var controller = both.ControllerFor("encoder.2");

        // Assert
        Assert.That(controller, Is.EqualTo("Encoder"));
    }

    [Test]
    public void ControllerFor_AnInformationDisplayActionOnATouchZone_KeepsItsOwnController()
    {
        // Arrange
        const string information = "Information";
        var display = ActionFor(information);

        // Act
        var controller = display.ControllerFor("touch.0");

        // Assert
        Assert.That(controller, Is.EqualTo(information));
    }

    [TestCase("Encoder")]
    [TestCase("Information")]
    [TestCase("Keypad")]
    public void RequiredInputsAndOutputs_AnyController_FitEveryControl(string controller)
    {
        // Arrange
        var manifest = ActionFor(controller);
        var action = new StreamDeckAction(null!, null!, manifest);

        // Act
        var needs = (action.RequiredInputs, action.RequiredOutputs);

        // Assert
        Assert.That(needs, Is.EqualTo((InputCapabilities.None, OutputCapabilities.None)));
    }

    private static readonly PhysicalControl KeyControl = new("key.0", "Key 1", ControlType.Key, new Rect(0, 0, 10, 10),
        InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage);

    private static readonly PhysicalControl KnobControl = new("encoder.0", "Knob 1", ControlType.Encoder, new Rect(0, 0, 10, 10),
        InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.Rotate, OutputCapabilities.None) { DisplayControlId = "touch.0" };

    [Test]
    public void AdviceFor_ADialActionOnAKey_SaysItCantBeTurned()
    {
        // Arrange
        var dial = ActionFor("Encoder");

        // Act
        var advice = dial.AdviceFor(KeyControl);

        // Assert
        Assert.That(advice, Does.Contain("can't be turned"));
    }

    [Test]
    public void AdviceFor_AKeyActionOnAKnob_SaysTurningDoesNothing()
    {
        // Arrange
        var key = ActionFor("Keypad");

        // Act
        var advice = key.AdviceFor(KnobControl);

        // Assert
        Assert.That(advice, Does.Contain("turning it does nothing"));
    }

    [Test]
    public void AdviceFor_AnInformationActionOnAKnob_SaysItMayNotReact()
    {
        // Arrange
        var display = ActionFor("Information");

        // Act
        var advice = display.AdviceFor(KnobControl);

        // Assert
        Assert.That(advice, Does.Contain("information display"));
    }

    [TestCase("Keypad", "key.0")]
    [TestCase("Encoder", "encoder.0")]
    public void AdviceFor_AnActionOnTheControlItWasMadeFor_IsNull(string controller, string controlId)
    {
        // Arrange
        var action = ActionFor(controller);
        var control = controlId == KeyControl.Id ? KeyControl : KnobControl;

        // Act
        var advice = action.AdviceFor(control);

        // Assert
        Assert.That(advice, Is.Null);
    }

    [TestCase("Keypad", "key.0", true)]
    [TestCase("Keypad", "button.0", true)]
    [TestCase("Keypad", "touch.0", true)]
    [TestCase("Keypad", "encoder.0", false)]
    [TestCase("Encoder", "encoder.0", true)]
    [TestCase("Knob", "encoder.0", true)]
    [TestCase("Encoder", "key.0", false)]
    [TestCase("Encoder", "touch.0", false)]
    [TestCase("Information", "touch.0", true)]
    [TestCase("Information", "screen.0", true)]
    [TestCase("Information", "key.0", false)]
    [TestCase("Information", "encoder.0", false)]
    public void IsMadeFor_AController_IsTrueOnlyOnItsOwnKindOfControl(string controller, string controlId, bool expected)
    {
        // Arrange
        var action = ActionFor(controller);
        var control = KeyControl with { Id = controlId };

        // Act
        var madeFor = action.IsMadeFor(control);

        // Assert
        Assert.That(madeFor, Is.EqualTo(expected));
    }

    [Test]
    public void IsMadeFor_AKeyActionOnAControlThatCantBePressed_IsFalse()
    {
        // Arrange
        var key = ActionFor("Keypad");
        var swipe = KeyControl with { Id = "touch.swipe", Inputs = InputCapabilities.Swipe };

        // Act
        var madeFor = key.IsMadeFor(swipe);

        // Assert
        Assert.That(madeFor, Is.False);
    }

    [Test]
    public void AdviceFor_AControlWithoutAnyDisplay_SaysThePictureIsntShown()
    {
        // Arrange
        var key = ActionFor("Keypad");
        var button = KeyControl with { Id = "button.0", Outputs = OutputCapabilities.None };

        // Act
        var advice = key.AdviceFor(button);

        // Assert
        Assert.That(advice, Does.Contain("no display"));
    }

    [TestCase(248, 58, true)]
    [TestCase(200, 100, false)]
    [TestCase(144, 144, false)]
    public void IsWidePicture_APicture_IsWideOnlyForAnInformationBarShape(int width, int height, bool expected)
    {
        // Arrange
        using var runtime = NewRuntime();
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var picture = encoded.ToArray();

        // Act
        var wide = runtime.IsWidePicture(picture);

        // Assert
        Assert.That(wide, Is.EqualTo(expected));
    }

    private static readonly TimeSpan CrashRestartDelay = TimeSpan.FromMilliseconds(50);

    private async Task<(StreamDeckRuntime Runtime, PluginCatalog Catalog)> StartAPluginThatExitsAtOnce()
    {
        var runtime = NewRuntime(null, CrashRestartDelay, CrashRestartDelay);
        var catalog = NewCatalog(runtime);
        catalog.Install(PackPlugin(WritePlugin(PluginScriptName, script: "process.exit(1);")));
        for (var attempt = 0; attempt < 200 && runtime.ProblemOf(PluginUuid) is null; attempt++)
        {
            await Task.Delay(50);
        }

        return (runtime, catalog);
    }

    [Test]
    public async Task ProblemOf_APluginThatKeepsCrashing_SaysItStoppedThreeTimes()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine");
        var (runtime, catalog) = await StartAPluginThatExitsAtOnce();
        using var _ = runtime;
        using var __ = catalog;

        // Act
        var problem = runtime.ProblemOf(PluginUuid);

        // Assert
        Assert.That(problem, Does.Contain("stopped 3 times"));
        Assert.That(catalog.Entries.Single(entry => entry.Id == PluginUuid).ProcessStatus, Is.EqualTo(problem));
    }

    [Test]
    public async Task SetEnabled_DisablingAndEnablingACrashedPlugin_StartsItFresh()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine");
        var (runtime, catalog) = await StartAPluginThatExitsAtOnce();
        using var _ = runtime;
        using var __ = catalog;

        // Act
        catalog.SetEnabled(PluginUuid, false);
        catalog.SetEnabled(PluginUuid, true);

        // Assert
        Assert.That(runtime.ProblemOf(PluginUuid), Is.Null);
    }

    // Crashes at once until a file "fixed" is next to it.
    private const string CrashOnceScript = """
        const fs = require('fs');
        if (!fs.existsSync(__dirname + '/fixed')) process.exit(1);
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          if (data.event === 'willAppear') socket.send(JSON.stringify({ event: 'setTitle', context: data.context, payload: { title: 'Hello' } }));
        };
        """;

    /// <summary>A run of DeckHost of its own on this test's data folder (the same as the run before it).</summary>
    private Task<RunningPlugin> StartNodePluginAsync(string script)
    {
        var runtime = NewRuntime();
        return StartNodePluginAsync(script, runtime, NewCatalog(runtime));
    }

    private static CapturingRenderContext Draw(IDeckAction action, string profileId = "p1")
    {
        var context = new CapturingRenderContext { ProfileId = profileId };
        action.Render(context);
        return context;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }
    }

    [Test]
    public async Task Render_APluginThatStayedStopped_MarksTheKey()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine");
        using var runtime = NewRuntime(null, CrashRestartDelay);
        using var catalog = NewCatalog(runtime);

        // Act
        await using var running = await StartNodePluginAsync(CrashOnceScript, runtime, catalog);
        await WaitUntilAsync(() => catalog.StoppedPlugins.Count > 0);

        // Assert
        Assert.That(catalog.Entries.Single(entry => entry.Id == PluginUuid).HasStopped, Is.True);
        Assert.That(Draw(running.Action).Fills, Does.Contain(KeyStatus.StoppedMark));
    }

    [Test]
    public async Task RestartStopped_APluginThatWorksAgain_BringsItsKeysBack()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine");
        using var runtime = NewRuntime(null, CrashRestartDelay);
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(CrashOnceScript, runtime, catalog);
        await WaitUntilAsync(() => catalog.StoppedPlugins.Count > 0);
        File.WriteAllText(Path.Combine(catalog.StreamDeckDirectory, PluginUuid + ".sdPlugin", "fixed"), string.Empty);

        // Act
        catalog.RestartStopped(PluginUuid);
        var titled = await WaitForTitleAsync(running.Action, HelloTitle);

        // Assert
        Assert.That(titled, Is.True);
        Assert.That(catalog.StoppedPlugins, Is.Empty);
        Assert.That(Draw(running.Action).Fills, Does.Not.Contain(KeyStatus.StoppedMark));
    }

    [Test]
    public async Task Render_AfterDeckHostStartedAgain_ShowsTheLastPictureLoading()
    {
        // Arrange (the second run's plugin takes 1.5 s for its title)
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        await using (var first = await StartNodePluginAsync(TestPluginScript))
        {
            await WaitForTitleAsync(first.Action, HelloTitle);
        }

        using var runtime = NewRuntime();
        runtime.LoadingDelay = TimeSpan.Zero;
        using var catalog = NewCatalog(runtime);

        // Act
        await using var second = await StartNodePluginAsync(LateTitleScript, runtime, catalog);
        await second.Host.WhenIdleAsync();
        var shown = Draw(second.Action);

        // Assert
        Assert.That(shown.Texts, Does.Contain(HelloTitle));
        Assert.That(shown.Fills, Does.Contain(KeyStatus.LoadingDot));
    }

    [Test]
    public async Task Render_ThePluginSentItsNewPicture_NoLongerShowsTheOldOne()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        await using (var first = await StartNodePluginAsync(TestPluginScript))
        {
            await WaitForTitleAsync(first.Action, HelloTitle);
        }

        await using var second = await StartNodePluginAsync(LateTitleScript);

        // Act
        await WaitForTitleAsync(second.Action, "Ready");
        var shown = Draw(second.Action);

        // Assert
        Assert.That(shown.Texts, Does.Not.Contain(HelloTitle));
        Assert.That(shown.Fills, Does.Not.Contain(KeyStatus.LoadingDot));
    }

    [Test]
    public async Task Render_ThePluginSendsNoNewPicture_DropsTheOldOneAfterTheGrace()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        await using (var first = await StartNodePluginAsync(TestPluginScript))
        {
            await WaitForTitleAsync(first.Action, HelloTitle);
        }

        var runtime = NewRuntime();
        runtime.LastPictureGrace = TimeSpan.FromMilliseconds(100);

        // Act
        await using var second = await StartNodePluginAsync(AppearLogScript, runtime, NewCatalog(runtime));
        await second.Host.WhenIdleAsync(); // before that the key hasn't appeared, so it shows no title yet
        await WaitUntilAsync(() => !Draw(second.Action).Texts.Contains(HelloTitle));

        // Assert
        Assert.That(Draw(second.Action).Texts, Does.Not.Contain(HelloTitle));
        Assert.That(ShowsLoading(second.Action), Is.False);
    }

    [Test]
    public async Task Render_ALastPictureLoadedInTheBackgroundWithoutANewOne_DoesNotStayLoading()
    {
        // Arrange (in the second run the plugin answers for its key in p3, but sends no picture)
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        string[][] otherLayouts = [[], [KeyId]];
        var firstRuntime = NewRuntime();
        await using (var first = await StartNodePluginAsync(AppearLogTitleScript, firstRuntime, NewCatalog(firstRuntime), otherLayouts, KeyId))
        {
            first.Host.SetActiveProfile("p3");
            await WaitUntilAsync(() => Draw(first.Action, "p3").Texts.Contains("Ready"));
        }

        var logs = new List<string>();
        var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        runtime.PreloadDelay = TimeSpan.Zero;
        runtime.LoadingDelay = TimeSpan.Zero;
        runtime.AnsweredPictureGrace = TimeSpan.FromMilliseconds(100);
        await using var second = await StartNodePluginAsync(AppearLogTitleScript.Replace("setTitle", "getSettings", StringComparison.Ordinal), runtime, NewCatalog(runtime), otherLayouts, KeyId);
        second.Host.SetActiveProfile("p2");
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear p3", StringComparison.Ordinal));

        // Act
        second.Host.SetActiveProfile("p3");
        await second.Host.WhenIdleAsync();
        await WaitUntilAsync(() => !Draw(second.Action, "p3").Fills.Contains(KeyStatus.LoadingDot));
        var shown = Draw(second.Action, "p3");

        // Assert
        Assert.That(shown.Fills, Does.Not.Contain(KeyStatus.LoadingDot));
        Assert.That(shown.Texts, Does.Not.Contain("Ready"));
    }

    private const string WakeLogScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        const log = message => socket.send(JSON.stringify({ event: 'logMessage', payload: { message } }));
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => log(`got ${JSON.parse(message.data).event}`);
        """;

    [Test]
    public async Task NotifySystemWake_AConnectedPlugin_GetsSystemDidWakeUp()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var logs = new List<string>();
        using var runtime = NewRuntime((_, message) => { lock (logs) { logs.Add(message); } });
        using var catalog = NewCatalog(runtime);
        await using var running = await StartNodePluginAsync(WakeLogScript, runtime, catalog);
        await WaitForLogAsync(logs, line => line.EndsWith("got willAppear", StringComparison.Ordinal));

        // Act
        runtime.NotifySystemWake();
        await WaitForLogAsync(logs, line => line.EndsWith("got systemDidWakeUp", StringComparison.Ordinal));

        // Assert
        Assert.That(CountLog(logs, "got systemDidWakeUp"), Is.EqualTo(1), string.Join(" | ", Snapshot(logs)));
    }

    private const string TestPluginScript = """
        const args = process.argv.slice(2);
        const value = name => args[args.indexOf(name) + 1];
        const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
        socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
        socket.onmessage = message => {
          const data = JSON.parse(message.data);
          const send = (event, payload) => socket.send(JSON.stringify({ event, context: data.context, payload }));
          if (data.event === 'willAppear') send('setTitle', { title: 'Hello' });
          if (data.event === 'keyDown') {
            const count = (data.payload.settings.count || 0) + 1;
            send('setSettings', { count });
            send('setTitle', { title: `Pressed ${count}` });
          }
        };
        """;

    private string WritePlugin(string codePath, string uuid = PluginUuid, string? script = null)
    {
        var directory = Path.Combine(_root, "src", Guid.NewGuid().ToString("N"), uuid + ".sdPlugin");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), $$"""
            {
              "Name": "Test", "Author": "DeckHost", "Version": "1.0", "CodePath": "{{codePath}}", "SDKVersion": 2,
              "Actions": [ { "Name": "Test action", "UUID": "{{ActionUuid}}", "Tooltip": "A test", "States": [ { "Title": "" } ], "Controllers": [ "Keypad" ] } ],
              "OS": [ { "Platform": "windows" }, { "Platform": "mac" }, { "Platform": "linux" } ]
            }
            """);
        if (script is not null)
        {
            File.WriteAllText(Path.Combine(directory, codePath), script);
        }

        return directory;
    }

    private string PackPlugin(string sdPluginDirectory)
    {
        var path = Path.Combine(_root, $"{Guid.NewGuid():N}.streamDeckPlugin");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(sdPluginDirectory))
        {
            archive.CreateEntryFromFile(file, $"{Path.GetFileName(sdPluginDirectory)}/{Path.GetFileName(file)}");
        }

        return path;
    }

    private static async Task<bool> WaitForTitleAsync(IDeckAction action, string title)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            var context = new CapturingRenderContext();
            action.Render(context);
            if (context.Texts.Contains(title))
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private sealed class CapturingRenderContext : IRenderContext
    {
        public List<string> Texts { get; } = [];

        public string DeviceId => FakeDevicePlugin.DeviceId;

        public string ControlId => "key.0";

        public int Width => 72;

        public int Height => 72;

        public IVariableStore Variables { get; } = new VariableStore();

        public ActionSettings Settings => ActionSettings.Empty;

        public string ProfileId { get; init; } = "p1";

        public bool DrawEncodedImage(byte[] encodedImage) => true;

        public void Clear(uint argbColor)
        {
        }

        public void DrawText(string text, double x, double y, float size, uint argbColor = 0xFFFFFFFF) => Texts.Add(text);

        public void DrawCenteredText(string text, double centerX, double centerY, float size, uint argbColor = 0xFFFFFFFF) => Texts.Add(text);

        public void DrawLabel(string text, TextVerticalAlignment defaultVertical = TextVerticalAlignment.Middle, float? defaultSize = null, uint defaultColor = 0xFFFFFFFF) => Texts.Add(text);

        public List<uint> Fills { get; } = [];

        public void FillRoundedRect(double x, double y, double width, double height, double radius, uint argbColor) => Fills.Add(argbColor);

        public void DrawImage(byte[] rgbaPixels, int width, int height)
        {
        }

        public bool DrawImageFile(string path) => true;
    }
}
