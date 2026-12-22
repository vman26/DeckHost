using Avalonia.Headless.NUnit;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;

namespace DeckHost.UiTests;

/// <summary>Cut, copy and paste of controls, and moving them to other pages and into or out of folders.</summary>
public sealed class ClipboardAndMoveTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string ThirdKey = "key.2";
    private const string FourthKey = "key.3";
    private const string Knob = "encoder.0";
    private const string OtherText = "Other";
    private const string CounterAction = "builtin.counter";
    private const string StepSetting = "step";
    private const string StepValue = "5";

    private sealed class Editor(MainViewModel main, DeviceHostService host, VariableStore store, PluginCatalog catalog, string root) : IAsyncDisposable
    {
        public MainViewModel Main { get; } = main;

        public ProfileItemViewModel FirstPage => Main.SelectedProfile!.RootProfile;

        public async ValueTask DisposeAsync()
        {
            Main.Dispose();
            await host.DisposeAsync();
            store.Dispose();
            catalog.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static async Task<Editor> OpenEditor()
    {
        var root = Path.Combine(Path.GetTempPath(), "deckhost-clipboard-" + Guid.NewGuid().ToString("N"));
        var store = new VariableStore();
        var device = new FourKeyDevice();
        var catalog = new PluginCatalog(root, [device], SystemPluginSet.Create(), SystemPluginSet.RequiredPluginIds);
        var host = new DeviceHostService([device], catalog.EnabledApplicationPlugins, store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        return new Editor(new MainViewModel(host, catalog), host, store, catalog, root);
    }

    private static ControlBinding Counter(string controlId) =>
        new(controlId, ProfileActionKind.Single,
            new ActionReference(SystemPluginSet.BuiltInPluginId, "Built-ins", CounterAction, "Counter", InputCapabilities.Press, OutputCapabilities.ColorImage,
                new ActionSettings([new KeyValuePair<string, string>(StepSetting, StepValue)])),
            new ControlAppearance { Text = "Mine" }, []);

    private static string? StepOf(ControlBinding? binding) =>
        binding?.Action.EffectiveSettings.TryGetValue(StepSetting, out var value) == true ? value : null;

    private static IDeckAction FolderAction(MainViewModel main) =>
        main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.folder").Action;

    private static ProfileItemViewModel AddPageAndReturn(MainViewModel main)
    {
        var first = main.SelectedProfile!;
        main.AddPage();
        var page = main.SelectedProfile!;
        main.SelectedProfile = first;
        return page;
    }

    private static ProfileItemViewModel MakeFolderOn(MainViewModel main, string controlId)
    {
        var control = main.ControlItems.First(item => item.Id == controlId).Control;
        main.AssignActionToControl(control, FolderAction(main));
        var folderId = LayoutTransfer.FolderIdOf(main.SelectedProfile!.GetModel(controlId))!;
        return main.AllLayouts.First(layout => layout.Id == folderId);
    }

    [AvaloniaTest]
    public async Task PasteToControl_CopiedOnAnotherPage_PutsTheSameSettingsThereAndKeepsTheOriginal()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.CopyControl(FirstKey);
        main.SelectedProfile = page;

        // Act
        main.PasteToControl(SecondKey);

        // Assert
        Assert.That(StepOf(page.GetModel(SecondKey)), Is.EqualTo(StepValue));
        Assert.That(page.GetModel(SecondKey)!.Appearance.Text, Is.EqualTo("Mine"));
        Assert.That(StepOf(editor.FirstPage.GetModel(FirstKey)), Is.EqualTo(StepValue));
    }

    [AvaloniaTest]
    public async Task PasteToControl_AfterCut_MovesTheBinding()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.CutControl(FirstKey);
        main.SelectedProfile = page;

        // Act
        main.PasteToControl(ThirdKey);

        // Assert
        Assert.That(StepOf(page.GetModel(ThirdKey)), Is.EqualTo(StepValue));
        Assert.That(editor.FirstPage.GetModel(FirstKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task CutControl_BeforePaste_KeepsTheBindingAndFadesTheControl()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        main.ApplyBinding(FirstKey, Counter(FirstKey));

        // Act
        main.CutControl(FirstKey);

        // Assert
        Assert.That(StepOf(editor.FirstPage.GetModel(FirstKey)), Is.EqualTo(StepValue));
        Assert.That(main.ControlItems.First(item => item.Id == FirstKey).IsCut, Is.True);
    }

    [AvaloniaTest]
    public async Task CancelCut_AfterCut_KeepsTheBindingAndShowsTheControlAgain()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.CutControl(FirstKey);

        // Act
        var cancelled = main.CancelCut();

        // Assert
        Assert.That(cancelled, Is.True);
        Assert.That(main.CanPaste, Is.False);
        Assert.That(main.ControlItems.First(item => item.Id == FirstKey).IsCut, Is.False);
        Assert.That(StepOf(editor.FirstPage.GetModel(FirstKey)), Is.EqualTo(StepValue));
    }

    [AvaloniaTest]
    public async Task Undo_AfterCutAndPaste_PutsTheBindingBackInOneStep()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.CutControl(FirstKey);
        main.PasteToControl(ThirdKey);

        // Act
        main.Undo();

        // Assert
        Assert.That(StepOf(editor.FirstPage.GetModel(FirstKey)), Is.EqualTo(StepValue));
        Assert.That(editor.FirstPage.GetModel(ThirdKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task CopyControl_NothingOnTheControl_LeavesNothingToPaste()
    {
        // Arrange
        await using var editor = await OpenEditor();

        // Act
        editor.Main.CopyControl(ThirdKey);

        // Assert
        Assert.That(editor.Main.CanPaste, Is.False);
    }

    [AvaloniaTest]
    public async Task MoveToLayout_OntoAFolder_PutsTheBindingInTheFolderOnTheSameKey()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var folder = MakeFolderOn(main, FirstKey);
        main.ApplyBinding(SecondKey, Counter(SecondKey));

        // Act
        main.MoveToLayout(SecondKey, main.LayoutBehind(FirstKey)!, copy: false);

        // Assert
        Assert.That(StepOf(folder.GetModel(SecondKey)), Is.EqualTo(StepValue));
        Assert.That(editor.FirstPage.GetModel(SecondKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task MoveToLayout_SameKeyTakenThere_UsesTheFirstFreeKey()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var folder = MakeFolderOn(main, FirstKey); // the folder's first key is its Back key
        main.ApplyBinding(SecondKey, Counter(SecondKey));
        main.SelectedProfile = folder;
        main.ApplyBinding(SecondKey, Counter(SecondKey));
        main.SelectedProfile = editor.FirstPage;

        // Act
        main.MoveToLayout(SecondKey, folder, copy: false);

        // Assert
        Assert.That(StepOf(folder.GetModel(ThirdKey)), Is.EqualTo(StepValue));
    }

    [AvaloniaTest]
    public async Task MoveToLayout_OutOfAFolderOntoItsBackKey_PutsTheBindingOnThePage()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var folder = MakeFolderOn(main, FirstKey);
        main.SelectedProfile = folder;
        main.ApplyBinding(ThirdKey, Counter(ThirdKey));

        // Act
        main.MoveToLayout(ThirdKey, main.LayoutBehind(FirstKey)!, copy: false);

        // Assert
        Assert.That(StepOf(editor.FirstPage.GetModel(ThirdKey)), Is.EqualTo(StepValue));
        Assert.That(folder.GetModel(ThirdKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task Undo_AfterMoveToLayout_PutsTheBindingBack()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.MoveToLayout(FirstKey, page, copy: false);

        // Act
        main.Undo();

        // Assert
        Assert.That(StepOf(editor.FirstPage.GetModel(FirstKey)), Is.EqualTo(StepValue));
        Assert.That(page.GetModel(FirstKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task MoveToLayout_AFolderKeyToAnotherPage_TakesTheFolderAlong()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        var folder = MakeFolderOn(main, SecondKey);

        // Act
        main.MoveToLayout(SecondKey, page, copy: false);

        // Assert
        Assert.That(LayoutTransfer.FolderIdOf(page.GetModel(SecondKey)), Is.EqualTo(folder.Id));
        Assert.That(folder.ParentId, Is.EqualTo(page.Id));
    }

    [AvaloniaTest]
    public async Task PasteToControl_ACopiedFolderKey_GetsAFolderOfItsOwnWithTheSameKeys()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var folder = MakeFolderOn(main, FirstKey);
        main.SelectedProfile = folder;
        main.ApplyBinding(ThirdKey, Counter(ThirdKey));
        main.SelectedProfile = editor.FirstPage;
        main.CopyControl(FirstKey);

        // Act
        main.PasteToControl(SecondKey);

        // Assert
        var copiedId = LayoutTransfer.FolderIdOf(editor.FirstPage.GetModel(SecondKey));
        var copy = main.AllLayouts.Single(layout => layout.Id == copiedId);
        Assert.That(copiedId, Is.Not.EqualTo(folder.Id));
        Assert.That(StepOf(copy.GetModel(ThirdKey)), Is.EqualTo(StepValue));
        Assert.That(copy.ParentId, Is.EqualTo(editor.FirstPage.Id));
    }

    [AvaloniaTest]
    public async Task PasteToControl_ACutFolderKeyOnAnotherPage_MovesTheFolder()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        var folder = MakeFolderOn(main, FirstKey);
        main.CutControl(FirstKey);
        main.SelectedProfile = page;

        // Act
        main.PasteToControl(FirstKey);

        // Assert
        Assert.That(LayoutTransfer.FolderIdOf(page.GetModel(FirstKey)), Is.EqualTo(folder.Id));
        Assert.That(folder.ParentId, Is.EqualTo(page.Id));
    }

    [AvaloniaTest]
    public async Task MoveToLayout_AFolderKeyIntoItsOwnFolder_IsRefused()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var folder = MakeFolderOn(main, SecondKey);

        // Act
        main.MoveToLayout(SecondKey, folder, copy: false);

        // Assert
        Assert.That(LayoutTransfer.FolderIdOf(editor.FirstPage.GetModel(SecondKey)), Is.EqualTo(folder.Id));
        Assert.That(folder.ParentId, Is.EqualTo(editor.FirstPage.Id));
    }

    [AvaloniaTest]
    public async Task MoveFromLayout_DraggedFromThePageOntoAKeyOfTheOpenedFolder_PutsItOnThatKey()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = editor.FirstPage;
        var folder = MakeFolderOn(main, FirstKey);
        main.ApplyBinding(SecondKey, Counter(SecondKey));
        main.SelectedProfile = folder; // the drag held on the Folder key opened it

        // Act
        main.MoveFromLayout(page, SecondKey, FourthKey, copy: false);

        // Assert
        Assert.That(StepOf(folder.GetModel(FourthKey)), Is.EqualTo(StepValue));
        Assert.That(page.GetModel(SecondKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task MoveFromLayout_OntoATakenKey_SwapsTheTwo()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = editor.FirstPage;
        var other = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.SelectedProfile = other;
        main.ApplyBinding(ThirdKey, Counter(ThirdKey) with { Appearance = new ControlAppearance { Text = OtherText } });

        // Act
        main.MoveFromLayout(page, FirstKey, ThirdKey, copy: false);

        // Assert
        Assert.That(other.GetModel(ThirdKey)!.Appearance.Text, Is.EqualTo("Mine"));
        Assert.That(page.GetModel(FirstKey)!.Appearance.Text, Is.EqualTo(OtherText));
    }

    [AvaloniaTest]
    public async Task MoveFromLayout_WithCopy_KeepsTheOriginal()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = editor.FirstPage;
        var other = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.SelectedProfile = other;

        // Act
        main.MoveFromLayout(page, FirstKey, ThirdKey, copy: true);

        // Assert
        Assert.That(StepOf(other.GetModel(ThirdKey)), Is.EqualTo(StepValue));
        Assert.That(StepOf(page.GetModel(FirstKey)), Is.EqualTo(StepValue));
    }

    [AvaloniaTest]
    public async Task Undo_AfterMoveFromLayout_PutsTheBindingBackOnItsPage()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = editor.FirstPage;
        var other = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.SelectedProfile = other;
        main.MoveFromLayout(page, FirstKey, ThirdKey, copy: false);

        // Act
        main.Undo();

        // Assert
        Assert.That(StepOf(page.GetModel(FirstKey)), Is.EqualTo(StepValue));
        Assert.That(other.GetModel(ThirdKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task RemoveFromLayout_ADragFromAnotherPageDroppedOffTheDevice_RemovesItThere()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = editor.FirstPage;
        var other = AddPageAndReturn(main);
        main.ApplyBinding(FirstKey, Counter(FirstKey));
        main.SelectedProfile = other;

        // Act
        main.RemoveFromLayout(page, FirstKey);

        // Assert
        Assert.That(page.GetModel(FirstKey), Is.Null);
    }

    [AvaloniaTest]
    public async Task MoveToLayout_IntoAFullFolder_KeepsTheBindingAndWarns()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        var page = editor.FirstPage;
        var folder = MakeFolderOn(main, FirstKey); // its Back key is on the first key
        main.SelectedProfile = folder;
        foreach (var key in new[] { SecondKey, ThirdKey, FourthKey })
        {
            main.ApplyBinding(key, Counter(key));
        }

        main.SelectedProfile = page;
        main.ApplyBinding(SecondKey, Counter(SecondKey) with { Appearance = new ControlAppearance { Text = OtherText } });

        // Act
        main.MoveToLayout(SecondKey, folder, copy: false);

        // Assert
        Assert.That(page.GetModel(SecondKey)!.Appearance.Text, Is.EqualTo(OtherText));
        Assert.That(folder.GetModel(Knob), Is.Null);
        Assert.That(main.HasDropWarning, Is.True);
    }

    /// <summary>A device with four keys in a row and a knob.</summary>
    private sealed class FourKeyDevice : IDevicePlugin, IDeviceOutput
    {
        public string Id => "test.four-keys";

        public string Name => "Four keys";

        public IReadOnlyCollection<DeviceDefinition> Devices { get; } =
        [
            new DeviceDefinition("test.four-keys", "Four keys",
            [
                .. Enumerable.Range(0, 4).Select(static index => new PhysicalControl($"key.{index}", $"Key {index + 1}", ControlType.Key,
                    new Rect(index * 10, 0, 10, 10), InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage | OutputCapabilities.Text, 8, 8)),
                new PhysicalControl(Knob, "Knob", ControlType.Encoder, new Rect(0, 10, 10, 10),
                    InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.Rotate, OutputCapabilities.ColorImage | OutputCapabilities.Text, 8, 8),
            ], true),
        ];

        public IDeviceOutput Output => this;

        public event EventHandler? DevicesChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync(IDevicePluginContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        public bool TryPushImage(string deviceId, string controlId, ReadOnlySpan<byte> rgba, int width, int height, out string? error)
        {
            error = null;
            return true;
        }

        public bool TrySetLight(string deviceId, string controlId, byte red, byte green, byte blue, out string? error)
        {
            error = null;
            return true;
        }

        public void Clear(string deviceId)
        {
        }

        public void Dispose()
        {
        }
    }
}
