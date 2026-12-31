using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.UiTests;

/// <summary>The Plugins page: the cards and what they say, the search over Installed and Discover, and the page of one plugin.</summary>
public sealed class PluginsPageTests
{
    private const string LampId = "com.example.lamp";
    private const string LampName = "Desk lamp";
    private const string RadioId = "com.example.radio";
    private const string RadioName = "Web radio";
    private const string NewerVersion = "9.0";

    /// <summary>Installs a Stream Deck plugin that is turned off, so nothing has to run.</summary>
    private static PluginEntry Install(TestEditor editor, string id, string name)
    {
        var package = Path.Combine(editor.Root, id + ".streamDeckPlugin");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using var manifest = new StreamWriter(archive.CreateEntry(id + ".sdPlugin/manifest.json").Open());
            manifest.Write($$"""
                { "UUID": "{{id}}", "Name": "{{name}}", "Description": "Controls the {{name}}", "Author": "Example", "Version": "1.0", "CodePath": "plugin.js", "SDKVersion": 2,
                  "OS": [{ "Platform": "windows", "MinimumVersion": "10" }, { "Platform": "mac", "MinimumVersion": "12" }], "Icon": "icon",
                  "Actions": [{ "UUID": "{{id}}.on", "Name": "On", "Icon": "on", "States": [{ "Image": "on" }] }] }
                """);
        }

        editor.Catalog.Install(package);
        editor.Catalog.SetEnabled(id, false);
        return editor.Catalog.Entries.First(entry => entry.Id == id);
    }

    private static StoreEntry InStore(string id, string name, string version = "1.0") =>
        new(id, name, "Example", $"Controls the {name}", PluginStore.OpenActionSource, version, null, null, "https://example.com/plugin.zip");

    private static PluginManagerViewModel PageOf(TestEditor editor, PluginUpdatesViewModel? updates = null, params StoreEntry[] store)
    {
        var page = new PluginManagerViewModel(editor.Catalog, editor.Host, null, updates, editor.Main, new PluginStoreViewModel(editor.Catalog, new LearnedPlatforms(Path.Combine(editor.Root, "learned.json")))
        {
            SearchDelay = TimeSpan.Zero,
            LoadCatalogs = () => Task.FromResult<(IReadOnlyList<StoreEntry>, IReadOnlyList<string>)>((store, [])),
        });
        return page;
    }

    private static PluginUpdatesViewModel Updates(params PluginUpdate[] found) =>
        new(() => Task.FromResult<IReadOnlyList<PluginUpdate>>(found), (update, _) => Task.FromResult(update.Installed), static () => new AppSettingsData(), static _ => { });

    [AvaloniaTest]
    public async Task ShownPlugins_OneInstalled_KeepsWhatComesWithDeckHostApart()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        Install(editor, LampId, LampName);

        // Act
        var page = PageOf(editor);

        // Assert
        Assert.That((page.ShownPlugins.Single().Name, page.SupportPlugins.Any(static plugin => plugin.Name == LampName), page.SupportPlugins.Count > 0), Is.EqualTo((LampName, false, true)));
    }

    [TestCase(true, false, "Getting Node.js…", false)]
    [TestCase(false, true, "Node.js is missing", true)]
    [AvaloniaTest]
    public async Task CardStatus_APluginThatNeedsNode_SaysWhatHappens(bool isGettingNode, bool lacksNode, string expected, bool offersRestart)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var entry = Install(editor, LampId, LampName) with { IsEnabled = true, Error = null, IsGettingNode = isGettingNode, LacksNode = lacksNode, HasStopped = lacksNode };

        // Act
        var card = new PluginEntryViewModel(PageOf(editor), entry);

        // Assert
        Assert.That((card.CardStatus, card.OffersRestart, card.NeedsAttention), Is.EqualTo((expected, offersRestart, offersRestart)));
    }

    [TestCase(20, true)]
    [TestCase(null, false)]
    [AvaloniaTest]
    public async Task OffersNode_APluginThatStopped_OnlyWhenAnOlderVersionMayHelp(int? offered, bool expected)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var entry = Install(editor, LampId, LampName) with { IsEnabled = true, Error = null, HasStopped = true, OfferedNode = offered };

        // Act
        var card = new PluginEntryViewModel(PageOf(editor), entry);

        // Assert
        Assert.That((card.OffersNode, card.OfferedNodeLabel.Contains("Node.js 20", StringComparison.Ordinal)), Is.EqualTo((expected, expected)));
    }

    [AvaloniaTest]
    public async Task SearchText_ASharedWord_ShowsOnlyWhatMatches()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        Install(editor, LampId, LampName);
        Install(editor, RadioId, RadioName);
        var page = PageOf(editor);

        // Act
        page.SearchText = "radio";

        // Assert
        Assert.That(page.ShownPlugins.Select(static plugin => plugin.Name), Is.EqualTo(new[] { RadioName }));
    }

    [AvaloniaTest]
    public async Task SearchText_AWordOfABuiltInPlugin_OpensItsSection()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var page = PageOf(editor);

        // Act
        page.SearchText = "media controls";

        // Assert
        Assert.That((page.SupportExpanded, page.HasNoMatches), Is.EqualTo((true, false)));
    }

    [AvaloniaTest]
    public async Task Discover_AfterASearchWithoutMatches_SearchesTheStoreForTheSameWords()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var page = PageOf(editor, null, InStore(LampId, LampName), InStore(RadioId, RadioName));
        await page.Store.EnsureLoadedAsync();
        page.SearchText = "radio";
        var nothingInstalled = page.HasNoMatches;

        // Act
        page.DiscoverCommand.Execute(null);

        // Assert
        Assert.That((nothingInstalled, page.IsInstalled, string.Join(",", page.Store.Items.Select(static item => item.Name))), Is.EqualTo((true, false, RadioName)));
    }

    [AvaloniaTest]
    public async Task Categories_TheCatalogsArrive_KeepTheChoiceInTheBox()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var page = PageOf(editor, null, InStore(LampId, LampName));
        var box = new ComboBox { ItemsSource = page.Store.Categories, DataContext = page.Store };
        box.Bind(ComboBox.SelectedItemProperty, new Avalonia.Data.Binding(nameof(PluginStoreViewModel.SelectedCategory)) { Mode = Avalonia.Data.BindingMode.TwoWay });
        var window = new Window { Content = box };
        window.Show();

        // Act
        await page.Store.EnsureLoadedAsync();
        Dispatcher.UIThread.RunJobs();

        // Assert
        var chosen = box.SelectedItem;
        window.Close();
        Assert.That((chosen, page.Store.Categories.Count > 1), Is.EqualTo(((object)PluginStoreViewModel.AllCategories, true)));
    }

    [AvaloniaTest]
    public async Task CardStatus_AnActionOnTwoKeys_CountsThem()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var page = PageOf(editor);
        page.Attach();
        var media = page.SupportPlugins.First(static plugin => plugin.Id == App.SystemPlugins.SystemPluginSet.MediaPluginId);
        var before = media.CardStatus;
        var action = editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "media.playpause").ToActionReference();

        // Act
        foreach (var key in new[] { "key.0", "key.1" })
        {
            editor.Main.ApplyBinding(key, new ControlBinding(key, ProfileActionKind.Single, action, new ControlAppearance(), []));
        }

        await editor.Host.WhenIdleAsync();
        Dispatcher.UIThread.RunJobs();

        // Assert
        page.Detach();
        Assert.That((before, media.CardStatus), Is.EqualTo(("Not used yet", "Used 2 times")));
    }

    [AvaloniaTest]
    public async Task Update_FoundInTheStore_IsOnTheCardAndInTheBadge()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        var installed = Install(editor, LampId, LampName);
        var updates = Updates(new PluginUpdate(installed, InStore(LampId, LampName, NewerVersion)));

        // Act
        await updates.CheckAsync(manual: false);
        var card = PageOf(editor, updates).ShownPlugins.Single();

        // Assert
        Assert.That((card.OffersUpdate, card.UpdateLabel, updates.Badge, updates.ReadyText), Is.EqualTo((true, "Update to v" + NewerVersion, "1 update", "1 update is ready: " + LampName)));
    }

    [AvaloniaTest]
    public async Task PluginPage_ThePluginIsUninstalled_ClosesItself()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        Install(editor, LampId, LampName);
        var manager = PageOf(editor);
        var window = new MainWindow { DataContext = editor.Main };
        window.Show();
        window.OpenPage("Plugins", new PluginManagerView { DataContext = manager });
        var page = manager.CreatePage(LampId)!;
        window.OpenPage(LampName, new PluginPageView { DataContext = page });
        Dispatcher.UIThread.RunJobs();

        // Act
        editor.Catalog.Uninstall(LampId);
        Dispatcher.UIThread.RunJobs();

        // Assert
        var shown = window.FindControl<ContentControl>("PageContent")!.Content;
        window.Close();
        Assert.That((shown is PluginManagerView, manager.HasNoInstalledPlugins), Is.EqualTo((true, true)));
    }

    [AvaloniaTest]
    public async Task AskUninstall_Always_WaitsForTheAnswer()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withStreamDeck: true);
        Install(editor, LampId, LampName);
        var page = PageOf(editor).CreatePage(LampId)!;

        // Act
        page.AskUninstall();

        // Assert
        Assert.That((page.ConfirmingUninstall, editor.Catalog.IsInstalled(LampId)), Is.EqualTo((true, true)));
    }

    [TestCase(300, 1)]
    [TestCase(620, 2)]
    [TestCase(990, 3)]
    public void ColumnsFor_AWidth_FitsAsManyCardsAsThereIsRoomFor(double width, int expected)
    {
        // Act
        var columns = CardGrid.ColumnsFor(width, minCardWidth: 300, spacing: 12);

        // Assert
        Assert.That(columns, Is.EqualTo(expected));
    }
}
