using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.Profiles;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;
using SkiaSharp;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace DeckHost.UiTests;

/// <summary>A Stream Deck profile is shown before it is imported, and brings its plugins' settings along.</summary>
public sealed class StreamDeckImportPreviewTests
{
    private const string PluginAction = "com.example.lights.toggle";
    private const string ProfileName = "Studio deck";
    private const string PluginKey = "key.1";

    private sealed record KeptSettings(ControlSlot Control, string ActionUuid, string Settings);

    /// <summary>Notes the settings an import hands to the Stream Deck plugins.</summary>
    private sealed class RecordingPluginState : IPluginStateTransfer
    {
        public List<KeptSettings> Kept { get; } = [];

        public void CopyProfileSettings(string sourceProfileId, string targetProfileId)
        {
        }

        public void MoveControlSettings(string deviceId, string profileId, string sourceControlId, string targetControlId, bool copy)
        {
        }

        public void TransferControlSettings(ControlSlot source, ControlSlot target, bool copy)
        {
        }

        public void SetControlSettings(ControlSlot control, string actionUuid, JsonObject settings, string? step = null) =>
            Kept.Add(new KeptSettings(control, actionUuid, settings.ToJsonString()));
    }

    private sealed class Page(ProfileManagerViewModel profiles, MainViewModel main, RecordingPluginState plugins, DeviceHostService host, VariableStore store, PluginCatalog catalog, string root) : IAsyncDisposable
    {
        public ProfileManagerViewModel Profiles { get; } = profiles;

        public MainViewModel Main { get; } = main;

        public RecordingPluginState Plugins { get; } = plugins;

        public string File { get; } = WriteProfile(root);

        public async ValueTask DisposeAsync()
        {
            Profiles.Detach();
            Main.Dispose();
            await host.DisposeAsync();
            store.Dispose();
            catalog.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<Page> OpenPage()
    {
        var root = Directory.CreateTempSubdirectory("deckhost-import-tests").FullName;
        var store = new VariableStore();
        var device = new GridDevice();
        var catalog = new PluginCatalog(root, [device], SystemPluginSet.Create(), SystemPluginSet.RequiredPluginIds);
        var host = new DeviceHostService([device], catalog.EnabledApplicationPlugins, store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        var plugins = new RecordingPluginState();
        var main = new MainViewModel(host, catalog, pluginState: plugins);
        var missing = new MissingPluginsViewModel(null, _ => Task.FromResult<(IReadOnlyList<StoreEntry>, IReadOnlyList<string>)>(([], [])));
        return new Page(new ProfileManagerViewModel(main, store, missing), main, plugins, host, store, catalog, root);
    }

    private static string WriteProfile(string root)
    {
        var file = Path.Combine(root, "streaming" + StreamDeckProfileImporter.Extension);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("P.sdProfile/manifest.json").Open()))
        {
            writer.Write($$"""
                { "Name": "{{ProfileName}}", "Actions": {
                    "0,0": { "UUID": "com.elgato.streamdeck.system.hotkey", "Settings": { "Hotkeys": [ { "KeyCtrl": true, "QTKeyCode": 77, "VKeyCode": 77 } ] }, "States": [ { "Title": "Mute mic" } ] },
                    "1,0": { "UUID": "{{PluginAction}}", "Name": "Toggle", "Plugin": { "Name": "Lights", "UUID": "com.example.lights" }, "Settings": { "room": "Office" }, "States": [ { "Title": "Office" } ] },
                    "2,0": { "UUID": "com.elgato.streamdeck.system.website", "Settings": { "path": "https://example.com" }, "States": [ { "Image": "Images/site.png" } ] },
                    "3,0": { "UUID": "com.elgato.streamdeck.system.hotkey", "Name": "Paste", "Settings": {}, "States": [ {} ] },
                    "7,3": { "UUID": "com.elgato.streamdeck.system.website", "Name": "Far away", "States": [ {} ] } } }
                """);
        }

        using var bitmap = new SKBitmap(72, 72);
        bitmap.Erase(SKColors.SeaGreen);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var image = zip.CreateEntry("P.sdProfile/Images/site.png").Open();
        png.SaveTo(image);
        return file;
    }

    [AvaloniaTest]
    public async Task Import_AStreamDeckProfile_ShowsItWithoutChangingAnything()
    {
        // Arrange
        await using var page = await OpenPage();
        var before = page.Main.Profiles.Count;

        // Act
        page.Profiles.Import(page.File);

        // Assert
        var preview = page.Profiles.ImportPreview!;
        Assert.That(preview.Title, Does.Contain(ProfileName));
        Assert.That(preview.Summary, Is.EqualTo("2 of 5 keys and dials ready to use, 1 to check, 1 waiting for a plugin, 1 left out."));
        Assert.That(preview.Issues.Select(issue => issue.Name), Is.EqualTo(new[] { "Paste", "Office", "Far away" }));
        Assert.That((page.Main.Profiles.Count, page.Plugins.Kept.Count), Is.EqualTo((before, 0)));
    }

    [AvaloniaTest]
    public async Task ImportCommand_InThePreview_AddsTheProfileAndItsPluginSettings()
    {
        // Arrange
        await using var page = await OpenPage();
        page.Profiles.Import(page.File);

        // Act
        page.Profiles.ImportPreview!.ImportCommand.Execute(null);

        // Assert
        var imported = page.Main.SelectedRootProfile!;
        Assert.That((imported.Name, page.Profiles.HasImportPreview), Is.EqualTo((ProfileName, false)));
        Assert.That(page.Plugins.Kept, Is.EqualTo(new[] { new KeptSettings(new ControlSlot(GridDevice.DeviceId, imported.Id, PluginKey), PluginAction, """{"room":"Office"}""") }));
    }

    [AvaloniaTest]
    public async Task CancelCommand_InThePreview_KeepsTheProfilesAsTheyWere()
    {
        // Arrange
        await using var page = await OpenPage();
        var before = page.Main.Profiles.Count;
        page.Profiles.Import(page.File);

        // Act
        page.Profiles.ImportPreview!.CancelCommand.Execute(null);

        // Assert
        Assert.That((page.Main.Profiles.Count, page.Profiles.HasImportPreview), Is.EqualTo((before, false)));
    }

    [AvaloniaTest]
    public async Task Preview_OnTheProfilesPage_DrawsEveryControlOfTheDevice()
    {
        // Arrange
        await using var page = await OpenPage();
        page.Profiles.Section = ProfileManagerViewModel.ManagerSection.Import;
        page.Profiles.Import(page.File);
        var window = new Window { Width = 1100, Height = 800, Content = new ProfileManagerView { DataContext = page.Profiles } };

        // Act
        window.Show();
        Dispatcher.UIThread.RunJobs();
        using var _ = window.CaptureRenderedFrame();

        // Assert
        var tiles = window.GetVisualDescendants().OfType<Border>().Where(static border => border.Classes.Contains("tile")).ToList();
        Assert.That(tiles, Has.Count.EqualTo(GridDevice.Keys));
        Assert.That(tiles.Count(static tile => tile.Classes.Contains("marked")), Is.EqualTo(2));
        Assert.That(tiles.Select(static tile => tile.TranslatePoint(default, tile.FindAncestorOfType<ItemsControl>()!)).Distinct().Count(), Is.EqualTo(GridDevice.Keys), "each at its own place");
        window.Close();
    }

    [AvaloniaTest]
    public async Task ImportPage_WithTheStreamDockAppOnThisComputer_PreviewsAProfileOfItWithoutAnExport()
    {
        // Arrange
        await using var page = await OpenPage();
        var profiles = Path.Combine(Path.GetDirectoryName(page.File)!, "streamdock");
        var folder = Directory.CreateDirectory(Path.Combine(profiles, "OWN.sdProfile")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "manifest.json"), $$"""
            { "Name": "{{ProfileName}}", "DeviceUUID": "293S", "Pages": { "Pages": [ "OWN.sdProfile" ] },
              "Actions": { "0,0": { "UUID": "com.hotspot.streamdock.system.website", "Settings": { "path": "https://example.com" }, "States": [ { "Title": "Site" } ] } } }
            """);
        page.Profiles.StreamDockFolders = [profiles];
        page.Profiles.Section = ProfileManagerViewModel.ManagerSection.Import;
        var window = new Window { Width = 1100, Height = 800, Content = new ProfileManagerView { DataContext = page.Profiles } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var listed = page.Profiles.ShowStreamDockProfiles;

        // Act
        page.Profiles.StreamDockProfiles.Single().OpenCommand.Execute(null);

        // Assert
        Assert.That((listed, page.Profiles.ShowStreamDockProfiles), Is.EqualTo((true, false)), "the preview takes its place");
        Assert.That(page.Profiles.ImportPreview!.Summary, Is.EqualTo("1 of 1 key ready to use."));
        page.Profiles.ImportPreview.ImportCommand.Execute(null);
        Assert.That(page.Main.SelectedRootProfile!.Name, Is.EqualTo(ProfileName));
        window.Close();
    }
}
