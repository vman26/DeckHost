using DeckHost.App.Profiles;
using DeckHost.App.ViewModels;
using DeckHost.Core.Plugins;

namespace DeckHost.Tests;

public sealed class MissingPluginsTests : IDisposable
{
    private const string Discord = "com.elgato.discord";
    private const string DiscordMute = "com.elgato.discord.voice.mute";
    private const string DiscordDeafen = "com.elgato.discord.voice.deafen";
    private const string Weather = "com.example.weather";
    private const string WeatherNow = "com.example.weather.now";
    private const string DiscordName = "Discord";

    private static StoreEntry Entry(string id, string name, string? download = "https://example.com/plugin.zip") =>
        new(id, name, null, null, PluginStore.ElgatoArchiveSource, "1.0", null, null, download);

    [Test]
    public void FindMissingPlugins_ActionsOfAPluginThatIsntInstalled_ListsItOnceWithItsActions()
    {
        // Arrange
        StreamDeckActionUse[] actions = [new(DiscordMute), new(DiscordDeafen), new(DiscordMute)];

        // Act
        var missing = StreamDeckProfileImporter.FindMissingPlugins(actions, []);

        // Assert
        var plugin = Expect.Single(missing);
        Assert.That(plugin.Id, Is.EqualTo(Discord + ".voice"));
        Assert.That(plugin.ActionUuids, Is.EqualTo(new[] { DiscordMute, DiscordDeafen }));
    }

    [Test]
    public void FindMissingPlugins_ThePluginTheProfileNames_IsUsedWithItsName()
    {
        // Arrange
        StreamDeckActionUse[] actions = [new(DiscordMute, Discord, DiscordName)];

        // Act
        var missing = StreamDeckProfileImporter.FindMissingPlugins(actions, []);

        // Assert
        var plugin = Expect.Single(missing);
        Assert.That((plugin.Id, plugin.Name), Is.EqualTo((Discord, DiscordName)));
    }

    [Test]
    public void FindMissingPlugins_AnInstalledPluginWhoseIdPrefixesTheAction_IsLeftOut()
    {
        // Arrange
        StreamDeckActionUse[] actions = [new(DiscordMute), new(WeatherNow)];

        // Act
        var missing = StreamDeckProfileImporter.FindMissingPlugins(actions, [Discord.ToUpperInvariant()]);

        // Assert
        Assert.That(missing.Select(plugin => plugin.Id), Is.EqualTo(new[] { Weather }));
    }

    [Test]
    public void FindMissingPlugins_TheStreamDeckAppsOwnActions_AreLeftOut()
    {
        // Arrange
        StreamDeckActionUse[] actions = [new("com.elgato.streamdeck.soundboard.playaudio"), new("com.elgato.streamdeck.system.close")];

        // Act
        var missing = StreamDeckProfileImporter.FindMissingPlugins(actions, []);

        // Assert
        Assert.That(missing, Is.Empty);
    }

    [Test]
    public void FindMissingPlugins_SeveralPlugins_MostUsedFirst()
    {
        // Arrange
        StreamDeckActionUse[] actions = [new(WeatherNow), new(DiscordMute, Discord), new(DiscordDeafen, Discord)];

        // Act
        var missing = StreamDeckProfileImporter.FindMissingPlugins(actions, []);

        // Assert
        Assert.That(missing.Select(plugin => plugin.Id), Is.EqualTo(new[] { Discord, Weather }));
    }

    [Test]
    public void FindInStore_AnEntryWhoseIdPrefixesAnAction_IsFound()
    {
        // Arrange
        var plugin = new MissingPlugin(Discord + ".voice", null, [DiscordMute]);
        StoreEntry[] entries = [Entry("com.elgato", "Too short"), Entry(Discord, DiscordName), Entry(Weather, "Weather")];

        // Act
        var entry = MissingPluginsViewModel.FindInStore(plugin, entries);

        // Assert
        Assert.That(entry?.Id, Is.EqualTo(Discord));
    }

    [Test]
    public void FindInStore_TwoEntriesWithTheId_PrefersTheOneThatDownloads()
    {
        // Arrange
        var plugin = new MissingPlugin(Discord, null, [DiscordMute]);
        StoreEntry[] entries = [Entry(Discord, "No download", download: null), Entry(Discord, DiscordName)];

        // Act
        var entry = MissingPluginsViewModel.FindInStore(plugin, entries);

        // Assert
        Assert.That(entry?.Name, Is.EqualTo(DiscordName));
    }

    [Test]
    public void FindInStore_NoMatchingEntry_IsNull()
    {
        // Arrange
        var plugin = new MissingPlugin(Weather, null, [WeatherNow]);

        // Act
        var entry = MissingPluginsViewModel.FindInStore(plugin, [Entry(Discord, DiscordName)]);

        // Assert
        Assert.That(entry, Is.Null);
    }

    [Test]
    public async Task ShowAsync_TheStoreListsOnePlugin_OffersItAndSaysTheOtherIsntThere()
    {
        // Arrange
        var store = NewList([Entry(Discord, DiscordName)]);
        MissingPlugin[] plugins = [new(Discord, null, [DiscordMute]), new(Weather, null, [WeatherNow])];

        // Act
        await store.ShowAsync(plugins);

        // Assert
        Assert.That(store.Items.Select(item => (item.Name, item.State)), Is.EqualTo(new[] { (DiscordName, MissingPluginState.Installable), (Weather, MissingPluginState.NotInStore) }));
        Assert.That(store.Title, Is.EqualTo("This profile uses 2 plugins you don't have"));
    }

    [Test]
    public async Task ShowAsync_TheStoreIsOffline_ListsThePluginsAndSaysSo()
    {
        // Arrange
        var store = new MissingPluginsViewModel(null, _ => Task.FromResult<(IReadOnlyList<StoreEntry>, IReadOnlyList<string>)>(([], ["no network"])));

        // Act
        await store.ShowAsync([new MissingPlugin(Discord, DiscordName, [DiscordMute])]);

        // Assert
        var item = Expect.Single(store.Items);
        Assert.That((item.Name, item.State), Is.EqualTo((DiscordName, MissingPluginState.Unchecked)));
        Assert.That(store.StoreStatus, Does.Contain("couldn't be reached"));
    }

    [Test]
    public async Task ShowAsync_TheStoreThrows_KeepsThePluginsListed()
    {
        // Arrange
        var store = new MissingPluginsViewModel(null, _ => throw new HttpRequestException("offline"));

        // Act
        await store.ShowAsync([new MissingPlugin(Discord, null, [DiscordMute])]);

        // Assert
        Assert.That((store.HasItems, store.HasStoreStatus, store.IsLoadingStore), Is.EqualTo((true, true, false)));
    }

    // ---------------------------------------------------------------- what can be installed, and Install all

    private const string Lights = "com.example.lights";
    private const string OtherSystem = "another system";
    private readonly string _root = Directory.CreateTempSubdirectory("deckhost-missing-plugins").FullName;
    private readonly List<PluginCatalog> _catalogs = [];
    private readonly List<DeckHost.Core.StreamDeck.StreamDeckRuntime> _runtimes = [];

    public void Dispose()
    {
        _catalogs.ForEach(static catalog => catalog.Dispose());
        _runtimes.ForEach(static runtime => runtime.Dispose());
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Takes web page plugins without opening them.</summary>
    private sealed class NoBrowser : DeckHost.Core.StreamDeck.IHtmlPluginHost, IDisposable
    {
        public IDisposable Start(string pluginUuid, Uri page, string startScript, Action<string, string> log) => this;

        public void Dispose()
        {
        }
    }

    private PluginCatalog NewCatalog(bool safeMode = false)
    {
        var runtime = new DeckHost.Core.StreamDeck.StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), static (_, _) => { }) { HtmlPluginHost = new NoBrowser() };
        _runtimes.Add(runtime);
        var catalog = new PluginCatalog(Path.Combine(_root, "plugins"), [], [], [], runtime) { LoadsExtraPlugins = !safeMode };
        _catalogs.Add(catalog);
        return catalog;
    }

    /// <summary>A list whose store has <paramref name="entries"/>; a download is a small package, or fails for <paramref name="failing"/>.</summary>
    private MissingPluginsViewModel NewList(IReadOnlyList<StoreEntry> entries, string? error = null, string? failing = null, bool safeMode = false, List<string>? downloads = null) => new(
        NewCatalog(safeMode),
        _ => Task.FromResult<(IReadOnlyList<StoreEntry>, IReadOnlyList<string>)>((entries, error is null ? [] : [error])),
        (entry, _) =>
        {
            downloads?.Add(entry.Id);
            return entry.Id == failing ? throw new PluginException("no release") : Task.FromResult(WritePackage(entry.Id));
        });

    /// <summary>A Stream Deck plugin that is a web page: it installs, and nothing is started.</summary>
    private string WritePackage(string id)
    {
        var file = Path.Combine(_root, $"{Guid.NewGuid():N}.streamDeckPlugin");
        using var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry($"{id}.sdPlugin/manifest.json").Open()))
        {
            writer.Write($$"""{ "Name": "{{id}}", "Version": "1.0", "CodePath": "index.html", "Actions": [] }""");
        }

        using var page = new StreamWriter(zip.CreateEntry($"{id}.sdPlugin/index.html").Open());
        page.Write("<html></html>");
        return file;
    }

    private static MissingPlugin Missing(string id) => new(id, null, [id + ".action"]);

    [Test]
    public async Task State_EachKindOfPlugin_SaysWhetherAndWhyNot()
    {
        // Arrange
        StoreEntry[] entries =
        [
            Entry("paid", "Paid", null) with { PurchaseUrl = "https://example.com/buy" },
            Entry("elsewhere", "Elsewhere") with { Platforms = [OtherSystem] },
            Entry("no-file", "No file", null),
            Entry(Discord, DiscordName),
        ];
        var list = NewList(entries);

        // Act
        await list.ShowAsync([Missing("paid"), Missing("elsewhere"), Missing("no-file"), Missing(Weather), Missing(Discord)]);

        // Assert
        Assert.That(list.Items.Select(item => item.State), Is.EqualTo(new[]
        {
            MissingPluginState.Installable, MissingPluginState.Paid, MissingPluginState.OtherSystem, MissingPluginState.NoDownload, MissingPluginState.NotInStore,
        }), "what DeckHost can install comes first");
        Assert.That(list.Items.Select(item => item.HasStatusText), Is.All.True);
        Assert.That(list.Items.Select(item => item.Heading), Is.EqualTo(new[] { "DeckHost can install", "DeckHost can't install", "", "", "" }));
        Assert.That(list.Summary, Does.StartWith("DeckHost can install 1 of these 5: 1 is paid, 1 doesn't run on ").And.EndsWith("1 has no download, 1 isn't in the store."));
    }

    [Test]
    public async Task State_APartOfTheStoreIsUnreachable_DoesntSayThePluginIsntThere()
    {
        // Arrange
        var list = NewList([Entry(Discord, DiscordName)], error: "timeout");

        // Act
        await list.ShowAsync([Missing(Discord), Missing(Weather)]);

        // Assert
        Assert.That(list.Items.Select(item => item.State), Is.EqualTo(new[] { MissingPluginState.Installable, MissingPluginState.Unchecked }));
        Assert.That(list.StoreStatus, Does.Contain("part of the plugin store"));
    }

    [Test]
    public async Task State_InSafeMode_OffersNoInstall()
    {
        // Arrange
        var list = NewList([Entry(Discord, DiscordName), Entry(Weather, "Weather")], safeMode: true);

        // Act
        await list.ShowAsync([Missing(Discord), Missing(Weather)]);

        // Assert
        Assert.That(list.Items.Select(item => (item.State, item.ShowInstall)), Is.All.EqualTo((MissingPluginState.InstallsOff, false)));
        Assert.That(list.ShowInstallAll, Is.False);
    }

    [Test]
    public async Task InstallAll_OneDownloadFails_InstallsTheRestAndNamesIt()
    {
        // Arrange
        var downloads = new List<string>();
        var list = NewList([Entry(Discord, DiscordName), Entry(Weather, "Weather"), Entry(Lights, "Lights")], failing: Discord, downloads: downloads);
        await list.ShowAsync([Missing(Discord), Missing(Weather), Missing(Lights), Missing("unknown")]);

        // Act
        var label = list.InstallAllLabel;
        await list.InstallAllCommand.ExecuteAsync(null);

        // Assert
        Assert.That(label, Is.EqualTo("Install all 3 available"));
        Assert.That(downloads, Is.EqualTo(new[] { Discord, Weather, Lights }), "what isn't in the store isn't tried");
        Assert.That(list.Items.Select(item => item.State), Is.EqualTo(new[]
        {
            MissingPluginState.Installable, MissingPluginState.Installed, MissingPluginState.Installed, MissingPluginState.NotInStore,
        }), string.Join(" | ", list.Items.Select(item => item.Progress)));
        Assert.That(list.InstallSummary, Does.Contain(DiscordName).And.Not.Contain("Weather"));
        Assert.That(list.Items[0].Progress, Does.Contain("no release"));
    }
}
