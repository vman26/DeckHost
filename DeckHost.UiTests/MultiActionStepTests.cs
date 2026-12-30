using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;

namespace DeckHost.UiTests;

/// <summary>The steps of a Multi Action in the main window: one whose plugin is off, and a step's own settings page.</summary>
public sealed class MultiActionStepTests
{
    private const string Key = "key.0";
    private const string MultiAction = "Multi Action";
    private const string LockComputer = "Lock Computer";
    private const string PageHost = "http://settings.test/";

    /// <summary>An action whose settings page's address says which step it was opened for.</summary>
    private sealed class PagedAction : IDeckAction
    {
        public const string ActionName = "Lamp";

        public string Id => "test.lamp";

        public string Name => ActionName;

        public InputCapabilities RequiredInputs => InputCapabilities.None;

        public OutputCapabilities RequiredOutputs => OutputCapabilities.None;

        public bool CanBeMultiActionStep => true;

        public bool HasSettingsPage => true;

        public Uri? GetSettingsPageUri(ActionContext context) => new(PageHost + context.Settings.Get(StepInstance.Key));

        public void Execute(ActionContext context)
        {
        }

        public void Render(IRenderContext context)
        {
        }
    }

    private sealed class LampPlugin : IApplicationPlugin
    {
        public const string PluginId = "test.lamps";

        public string Id => PluginId;

        public string Name => "Lamps";

        public IReadOnlyCollection<IDeckAction> Actions { get; } = [new PagedAction()];
    }

    private sealed class Editor(MainViewModel main, DeviceHostService host, VariableStore store, PluginCatalog catalog, string root) : IAsyncDisposable
    {
        public MainViewModel Main { get; } = main;

        public PluginCatalog Catalog { get; } = catalog;

        public void Drop(string action) => Main.AssignActionToControl(
            Main.ControlItems.First(static control => control.Id == Key).Control,
            Catalog.EnabledApplicationPlugins.SelectMany(static plugin => plugin.Actions).First(candidate => candidate.Name == action));

        public void Add(string action) => Main.PlaceOnKey(
            KeyPlace.Then,
            Catalog.EnabledApplicationPlugins.SelectMany(static plugin => plugin.Actions).First(candidate => candidate.Name == action));

        public async Task SettleAsync()
        {
            await host.WhenIdleAsync();
            Dispatcher.UIThread.RunJobs();
        }

        public async ValueTask DisposeAsync()
        {
            Main.Dispose();
            await host.DisposeAsync();
            store.Dispose();
            Catalog.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The main view model with the first key selected and an empty Multi Action on it.</summary>
    private static async Task<Editor> OpenEditor()
    {
        var root = Directory.CreateTempSubdirectory("deckhost-step-tests").FullName;
        var store = new VariableStore();
        var device = new GridDevice();
        var catalog = new PluginCatalog(root, [device], [.. SystemPluginSet.Create(), new LampPlugin()], SystemPluginSet.RequiredPluginIds);
        var host = new DeviceHostService([device], catalog.EnabledApplicationPlugins, store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        var editor = new Editor(new MainViewModel(host, catalog), host, store, catalog, root);
        await editor.SettleAsync();
        editor.Main.RemoveAssignment(Key);
        editor.Drop(MultiAction);
        return editor;
    }

    [AvaloniaTest]
    public async Task ToggleSettingsPage_TheSecondOfTwoEqualSteps_OpensThatStepsPage()
    {
        // Arrange
        await using var editor = await OpenEditor();
        editor.Add(PagedAction.ActionName);
        editor.Add(PagedAction.ActionName);
        await editor.SettleAsync();
        var steps = editor.Main.Editor!.Steps;
        var names = steps.Select(static step => step.ToSettings().Get(StepInstance.Key)).ToList();

        // Act
        steps[1].ToggleSettingsPageCommand.Execute(null);
        await editor.SettleAsync();

        // Assert
        Assert.That(names, Is.Unique);
        Assert.That(editor.Main.Editor.SettingsPageUri, Is.EqualTo(new Uri(PageHost + names[1])));
        Assert.That(editor.Main.Editor.SettingsPageTitle, Does.EndWith(PagedAction.ActionName));
    }

    [AvaloniaTest]
    public async Task RemoveStep_WithItsSettingsPageOpen_ClosesThePage()
    {
        // Arrange
        await using var editor = await OpenEditor();
        editor.Add(PagedAction.ActionName);
        await editor.SettleAsync();
        var step = editor.Main.Editor!.Steps[0];
        step.ToggleSettingsPageCommand.Execute(null);
        await editor.SettleAsync();
        var opened = editor.Main.Editor.ShowSettingsPage;

        // Act
        step.RemoveCommand.Execute(null);

        // Assert
        Assert.That((opened, editor.Main.Editor.ShowSettingsPage), Is.EqualTo((true, false)));
    }

    [AvaloniaTest]
    public async Task RemoveCommand_ForAStepWhosePluginIsOff_KeepsTheOtherSteps()
    {
        // Arrange
        await using var editor = await OpenEditor();
        editor.Add(PagedAction.ActionName);
        editor.Add(LockComputer);
        editor.Catalog.SetEnabled(LampPlugin.PluginId, enabled: false);
        await editor.SettleAsync();
        var card = editor.Main.SelectedUnavailable!;

        // Act
        card.RemoveCommand.Execute(null);

        // Assert
        Assert.That((card.IsStep, card.ActionName, card.Reason), Is.EqualTo((true, PagedAction.ActionName, UnavailableReason.TurnedOff)));
        Assert.That(editor.Main.Editor!.Steps.Select(static step => step.Action.Name), Is.EqualTo(new[] { LockComputer }));
        Assert.That(editor.Main.HasSelectedUnavailable, Is.False);
    }
}
