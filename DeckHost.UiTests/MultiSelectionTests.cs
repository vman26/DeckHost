using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Devices;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;

namespace DeckHost.UiTests;

/// <summary>Several controls at once: selecting, moving, copying, deleting and styling them together.</summary>
public sealed class MultiSelectionTests
{
    // Two rows of five keys (key.0–key.4 above key.5–key.9) and two knobs below them.
    private const int Columns = 5;
    private const string CounterAction = "builtin.counter";
    private const string Red = "#FF0000";

    private sealed class Editor(MainViewModel main, DeviceHostService host, VariableStore store, PluginCatalog catalog, SettingsRecorder settings, string root) : IAsyncDisposable
    {
        public MainViewModel Main { get; } = main;

        public SettingsRecorder Settings { get; } = settings;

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

    /// <summary>An editor whose keys show their own id as text, so a test sees which binding went where.</summary>
    private static async Task<Editor> OpenEditor(params string[] keys)
    {
        var root = Path.Combine(Path.GetTempPath(), "deckhost-selection-" + Guid.NewGuid().ToString("N"));
        var store = new VariableStore();
        var device = new GridDevice();
        var settings = new SettingsRecorder();
        var catalog = new PluginCatalog(root, [device], SystemPluginSet.Create(), SystemPluginSet.RequiredPluginIds);
        var host = new DeviceHostService([device], catalog.EnabledApplicationPlugins, store);
        await host.StartAsync(CancellationToken.None);
        await host.WhenIdleAsync();
        var editor = new Editor(new MainViewModel(host, catalog, null, settings), host, store, catalog, settings, root);
        foreach (var key in keys)
        {
            editor.Main.ApplyBinding(key, Counter(key));
            settings.Values[new ControlSlot(GridDevice.DeviceId, editor.FirstPage.Id, key)] = key;
        }

        return editor;
    }

    private static ControlBinding Counter(string controlId) =>
        new(controlId, ProfileActionKind.Single,
            new ActionReference(SystemPluginSet.BuiltInPluginId, "Built-ins", CounterAction, "Counter", InputCapabilities.Press, OutputCapabilities.ColorImage),
            new ControlAppearance { Text = controlId }, []);

    private static ControlItemViewModel Item(MainViewModel main, string controlId) => main.ControlItems.First(item => item.Id == controlId);

    private static void Select(MainViewModel main, params string[] controlIds)
    {
        main.SelectControl(Item(main, controlIds[0]).Control);
        foreach (var id in controlIds.Skip(1))
        {
            main.ToggleSelection(Item(main, id));
        }
    }

    private static string[] SelectedIds(MainViewModel main) => [.. main.SelectedControls.Select(static item => item.Id)];

    private static string?[] Texts(ProfileItemViewModel layout, params string[] controlIds) =>
        [.. controlIds.Select(id => layout.GetModel(id)?.Appearance.Text)];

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
        var folderAction = main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.folder").Action;
        main.AssignActionToControl(Item(main, controlId).Control, folderAction);
        var folderId = LayoutTransfer.FolderIdOf(main.SelectedProfile!.GetModel(controlId))!;
        return main.AllLayouts.First(layout => layout.Id == folderId);
    }

    // ---------------------------------------------------------------- selecting

    [AvaloniaTest]
    public async Task ToggleSelection_ASecondControl_SelectsBothAndShowsTheEditorForSeveral()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        main.SelectControl(Item(main, "key.0").Control);

        // Act
        main.ToggleSelection(Item(main, "key.2"));

        // Assert
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.0", "key.2" }));
        Assert.That(main.MultiEditor, Is.Not.Null);
        Assert.That(main.Editor, Is.Null);
    }

    [AvaloniaTest]
    public async Task ToggleSelection_BackToOneControl_ShowsThatControlsEditor()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        Select(main, "key.0", "key.2");

        // Act
        main.ToggleSelection(Item(main, "key.2"));

        // Assert
        Assert.That(main.MultiEditor, Is.Null);
        Assert.That(main.Editor!.ControlId, Is.EqualTo("key.0"));
    }

    [AvaloniaTest]
    public async Task SelectControl_TheClickedOneOfSeveral_SelectsOnlyIt()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        Select(main, "key.0", "key.2");

        // Act
        main.SelectControl(Item(main, "key.2").Control);

        // Assert
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.2" }));
    }

    [AvaloniaTest]
    public async Task ExtendSelectionTo_AKeyInTheNextRow_SelectsTheBoxBetweenThem()
    {
        // Arrange
        await using var editor = await OpenEditor();
        var main = editor.Main;
        main.SelectControl(Item(main, "key.1").Control);

        // Act
        main.ExtendSelectionTo(Item(main, "key.7"));

        // Assert
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.1", "key.2", "key.6", "key.7" }));
    }

    // ---------------------------------------------------------------- moving

    [AvaloniaTest]
    public async Task MoveSeveral_ToFreeKeys_KeepsTheirShapeAndSelectsThemThere()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.6");
        var main = editor.Main;

        // Act
        main.MoveSeveral(editor.FirstPage, ["key.0", "key.6"], "key.0", "key.2", copy: false);

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.6", "key.2", "key.8"), Is.EqualTo(new[] { null, null, "key.0", "key.6" }));
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.2", "key.8" }));
    }

    [AvaloniaTest]
    public async Task MoveSeveral_OntoAKeyInUse_MovesThatOneToThePlaceThatComesFree()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1", "key.2");

        // Act
        editor.Main.MoveSeveral(editor.FirstPage, ["key.0", "key.1"], "key.0", "key.1", copy: false);

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.2"), Is.EqualTo(new[] { "key.2", "key.0", "key.1" }));
    }

    [AvaloniaTest]
    public async Task MoveSeveral_OverlappingPlaces_TakesEachPluginsSettingsAlong()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1", "key.2");
        var page = editor.FirstPage.Id;

        // Act
        editor.Main.MoveSeveral(editor.FirstPage, ["key.0", "key.1"], "key.0", "key.1", copy: false);

        // Assert
        Assert.That(editor.Settings.Values, Is.EquivalentTo(new Dictionary<ControlSlot, string>
        {
            [new ControlSlot(GridDevice.DeviceId, page, "key.0")] = "key.2",
            [new ControlSlot(GridDevice.DeviceId, page, "key.1")] = "key.0",
            [new ControlSlot(GridDevice.DeviceId, page, "key.2")] = "key.1",
        }));
    }

    [AvaloniaTest]
    public async Task MoveSeveral_ShapeRunsOffTheDevice_ChangesNothingAndWarns()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");

        // Act
        editor.Main.MoveSeveral(editor.FirstPage, ["key.0", "key.1"], "key.0", "key.4", copy: false);

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.4"), Is.EqualTo(new[] { "key.0", "key.1", null }));
        Assert.That(editor.Main.HasDropWarning, Is.True);
    }

    [AvaloniaTest]
    public async Task MoveSeveral_AsACopy_KeepsTheOriginals()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");

        // Act
        editor.Main.MoveSeveral(editor.FirstPage, ["key.0", "key.1"], "key.0", "key.1", copy: true);

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.2"), Is.EqualTo(new[] { "key.0", "key.0", "key.1" }));
    }

    [AvaloniaTest]
    public async Task Undo_AfterMovingSeveral_PutsThemAllBackInOneStep()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1", "key.2");
        editor.Main.MoveSeveral(editor.FirstPage, ["key.0", "key.1"], "key.0", "key.1", copy: false);

        // Act
        editor.Main.Undo();

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.2"), Is.EqualTo(new[] { "key.0", "key.1", "key.2" }));
    }

    [AvaloniaTest]
    public async Task MoveToLayout_SeveralToAPageWithAKeyInUse_KeepsPlacesWhereItCan()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        main.SelectedProfile = page;
        main.ApplyBinding("key.0", Counter("key.0") with { Appearance = new ControlAppearance { Text = "other" } });

        // Act
        main.MoveToLayout(editor.FirstPage, ["key.0", "key.1"], page, copy: false);

        // Assert
        Assert.That(Texts(page, "key.0", "key.1", "key.2"), Is.EqualTo(new[] { "other", "key.1", "key.0" }));
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1"), Is.EqualTo(new string?[] { null, null }));
    }

    [AvaloniaTest]
    public async Task MoveToLayout_MoreThanFit_MovesNone()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var page = AddPageAndReturn(main);
        main.SelectedProfile = page;
        foreach (var index in Enumerable.Range(1, (2 * Columns) - 1))
        {
            main.ApplyBinding($"key.{index}", Counter($"key.{index}"));
        }

        // Act
        main.MoveToLayout(editor.FirstPage, ["key.0", "key.1"], page, copy: false);

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1"), Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(page.GetModel("key.0"), Is.Null);
        Assert.That(main.HasDropWarning, Is.True);
    }

    // ---------------------------------------------------------------- the clipboard

    [AvaloniaTest]
    public async Task PasteToSelection_SeveralCopied_KeepTheirShapeFromTheSelectedKeyOn()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.6");
        var main = editor.Main;
        Select(main, "key.0", "key.6");
        main.CopySelection();
        main.SelectControl(Item(main, "key.3").Control);

        // Act
        main.PasteToSelection();

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.6", "key.3", "key.9"), Is.EqualTo(new[] { "key.0", "key.6", "key.0", "key.6" }));
    }

    [AvaloniaTest]
    public async Task PasteToSelection_ShapeDoesNotFit_FillsTheNextKeysInOrder()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        Select(main, "key.0", "key.1");
        main.CopySelection();
        main.SelectControl(Item(main, "key.4").Control);

        // Act
        main.PasteToSelection();

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.4", "key.5"), Is.EqualTo(new[] { "key.0", "key.1" }));
    }

    [AvaloniaTest]
    public async Task PasteToSelection_SeveralCutOntoAnotherPage_MovesThemInOneUndoStep()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var first = editor.FirstPage;
        var page = AddPageAndReturn(main);
        Select(main, "key.0", "key.1");
        main.CutSelection();
        main.SelectedProfile = page;

        // Act
        main.PasteToSelection();

        // Assert
        Assert.That(Texts(page, "key.0", "key.1"), Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(Texts(first, "key.0", "key.1"), Is.EqualTo(new string?[] { null, null }));
        main.Undo();
        Assert.That(Texts(first, "key.0", "key.1"), Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(Texts(page, "key.0", "key.1"), Is.EqualTo(new string?[] { null, null }));
    }

    [AvaloniaTest]
    public async Task PasteToSelection_OneCopiedAndSeveralSelected_PutsItOnAllOfThem()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0");
        var main = editor.Main;
        main.CopyControl("key.0");
        Select(main, "key.2", "key.3", "key.4");

        // Act
        main.PasteToSelection();

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.2", "key.3", "key.4"), Is.All.EqualTo("key.0"));
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.2", "key.3", "key.4" }));
        main.Undo();
        Assert.That(Texts(editor.FirstPage, "key.2", "key.3", "key.4"), Is.All.Null);
    }

    // ---------------------------------------------------------------- deleting

    [AvaloniaTest]
    public async Task DeleteSelection_WithAFolderKey_UndoBringsBackTheKeysAndTheFolder()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var folder = MakeFolderOn(main, "key.2");
        main.SelectedProfile = folder;
        main.ApplyBinding("key.4", Counter("key.4"));
        main.SelectedProfile = editor.FirstPage;
        main.SelectAllControls();

        // Act
        main.DeleteSelection();

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1"), Is.EqualTo(new string?[] { null, null }));
        Assert.That(main.AllLayouts, Has.None.Matches<ProfileItemViewModel>(layout => layout.Id == folder.Id));
        main.Undo();
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1"), Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(Texts(main.AllLayouts.Single(layout => layout.Id == folder.Id), "key.4"), Is.EqualTo(new[] { "key.4" }));
    }

    [AvaloniaTest]
    public async Task Redo_OfRemovingAFolderKeyWhileItsFolderIsOpen_ShowsThePageAgain()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0");
        var main = editor.Main;
        var page = editor.FirstPage;
        var folder = MakeFolderOn(main, "key.2");
        main.RemoveAssignment("key.2");
        main.Undo();
        main.SelectedProfile = main.AllLayouts.Single(layout => layout.Id == folder.Id);

        // Act
        main.Redo();

        // Assert
        Assert.That(main.SelectedProfile, Is.SameAs(page));
        Assert.That(page.GetModel("key.2"), Is.Null);
    }

    // ---------------------------------------------------------------- styling

    [AvaloniaTest]
    public async Task MultiEditor_TextColorChanged_GoesToAllAndKeepsEachControlsOwnRest()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        main.ApplyBinding("key.1", Counter("key.1") with { Appearance = new ControlAppearance { Text = "key.1", TextStyle = new TextStyle(Bold: true) } });
        Select(main, "key.0", "key.1", "key.2");

        // Act
        main.MultiEditor!.TextColor = Red;

        // Assert
        var styles = new[] { "key.0", "key.1" }.Select(id => editor.FirstPage.GetModel(id)!.Appearance.TextStyle!).ToList();
        Assert.That(styles.Select(static style => style.Color), Is.All.EqualTo(Red));
        Assert.That(styles.Select(static style => style.Bold), Is.EqualTo(new[] { false, true }));
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.2"), Is.EqualTo(new[] { "key.0", "key.1", null }));
    }

    [AvaloniaTest]
    public async Task MultiEditor_ControlsThatDiffer_ShowsNoCommonValue()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        main.ApplyBinding("key.1", Counter("key.1") with { Appearance = new ControlAppearance { BackgroundColor = Red, TextStyle = new TextStyle(Bold: true) } });

        // Act
        Select(main, "key.0", "key.1");

        // Assert
        Assert.That(main.MultiEditor!.Bold, Is.Null);
        Assert.That(main.MultiEditor.SelectedBackgroundMode, Is.Null);
    }

    [AvaloniaTest]
    public async Task MultiEditor_QuickChangesOfOneField_AreOneUndoStep()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var now = DateTimeOffset.UnixEpoch;
        main.UndoClock = () => now;
        Select(main, "key.0", "key.1");
        main.MultiEditor!.SelectedBackgroundMode = main.MultiEditor.BackgroundModes.First(static mode => mode.Value == ControlCustomizationViewModel.BackgroundModeColor);
        main.MultiEditor.BackgroundColor = "#111111";
        main.MultiEditor.BackgroundColor = Red;

        // Act
        main.Undo();

        // Assert
        var colors = new[] { "key.0", "key.1" }.Select(id => editor.FirstPage.GetModel(id)!.Appearance.BackgroundColor);
        Assert.That(colors, Is.All.EqualTo("#1E293B"));
    }

    [AvaloniaTest]
    public async Task MultiSelectionView_Opened_ChangesNothing()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        main.ApplyBinding("key.1", Counter("key.1") with
        {
            Appearance = new ControlAppearance { Text = "key.1", BackgroundColor = Red, ImageFit = ImageFits.Fit, TextStyle = new TextStyle(Red, "Some font", 20, true, true, TextHorizontalAlignment.Left, TextVerticalAlignment.Top, false) },
        });
        var before = new[] { "key.0", "key.1" }.Select(id => editor.FirstPage.GetModel(id)).ToList();
        Select(main, "key.0", "key.1");

        // Act
        var window = new Window { Width = 1000, Height = 700, Content = new MultiSelectionView { DataContext = main.MultiEditor } };
        window.Show();
        using var frame = window.CaptureRenderedFrame();
        window.Close();

        // Assert
        Assert.That(new[] { "key.0", "key.1" }.Select(id => editor.FirstPage.GetModel(id)), Is.EqualTo(before));
    }

    [AvaloniaTest]
    public async Task MultiSelectionView_ClickOnAHalfCheckedBold_TurnsItOnForAll()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        main.ApplyBinding("key.1", Counter("key.1") with { Appearance = new ControlAppearance { TextStyle = new TextStyle(Bold: true) } });
        Select(main, "key.0", "key.1");
        var view = new MultiSelectionView { DataContext = main.MultiEditor };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        var box = view.FindControl<CheckBox>("BoldBox")!;

        // Act
        Click(window, box);

        // Assert
        Assert.That(box.IsChecked, Is.True);
        Assert.That(new[] { "key.0", "key.1" }.Select(id => editor.FirstPage.GetModel(id)!.Appearance.TextStyle?.Bold), Is.All.True);
        window.Close();
    }

    // ---------------------------------------------------------------- in the window

    [AvaloniaTest]
    public async Task MainWindow_CtrlClick_AddsTheKeyAndAClickSelectsOnlyOne()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var window = Show(main);
        Click(window, Card(window, "key.0"));

        // Act
        Click(window, Card(window, "key.1"), RawInputModifiers.Control);
        var both = SelectedIds(main);
        Click(window, Card(window, "key.1"));

        // Assert
        Assert.That(both, Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.1" }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task MainWindow_RectangleAroundKeys_SelectsThemAndDeleteEmptiesThem()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1", "key.2");
        var main = editor.Main;
        var window = Show(main);
        var first = Card(window, "key.0");
        var start = first.TranslatePoint(default, window)!.Value - new Point(8, 8);
        var end = Center(window, Card(window, "key.1"));

        // Act
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(20, 20), RawInputModifiers.LeftMouseButton);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        var selected = SelectedIds(main);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);

        // Assert
        Assert.That(selected, Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.2"), Is.EqualTo(new[] { null, null, "key.2" }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task MainWindow_CtrlAThenEscape_SelectsEverythingAndGoesBackToOne()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0");
        var main = editor.Main;
        var window = Show(main);
        Click(window, Card(window, "key.0"));

        // Act
        window.KeyPressQwerty(PhysicalKey.A, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        var all = main.SelectedControls.Count;
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        // Assert
        Assert.That(all, Is.EqualTo(main.ControlItems.Count));
        Assert.That(SelectedIds(main), Is.EqualTo(new[] { "key.0" }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task MainWindow_SeveralControlsDroppedOnAKey_MovesThemAround()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var window = Show(main);
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormats.Control, "key.0"));
        data.Add(DataTransferItem.Create(DragFormats.Controls, new[] { "key.0", "key.1" }));
        data.Add(DataTransferItem.Create(DragFormats.Layout, editor.FirstPage.Id));
        data.Add(DataTransferItem.Create(DragFormats.Action, main.SelectedProfile!.GetBinding("key.0")!.PrimaryAction.Action));
        var target = Center(window, Card(window, "key.7"));

        // Act
        foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
        {
            window.DragDrop(target, step, data, DragDropEffects.Move | DragDropEffects.Copy);
        }

        // Assert
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1", "key.7", "key.8"), Is.EqualTo(new[] { null, null, "key.0", "key.1" }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task MainWindow_ControlHeldOverNewPage_SaysWhatADropDoes()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var window = Show(editor.Main);
        var row = editor.Main.ProfileTree.Rows.First(static row => row.IsNewPage);

        // Act
        Drag(window, NewPageRow(window), editor.FirstPage, RawDragEventType.DragEnter, RawDragEventType.DragOver);

        // Assert
        Assert.That((row.IsDropTarget, row.Name), Is.EqualTo((true, "To a new page")));
        window.Close();
    }

    [AvaloniaTest]
    public async Task MainWindow_ControlsDroppedOnNewPage_MovesThemToAPageMadeForThem()
    {
        // Arrange
        await using var editor = await OpenEditor("key.0", "key.1");
        var main = editor.Main;
        var window = Show(main);
        var pages = editor.FirstPage.PageLayouts.Count;

        // Act
        Drag(window, NewPageRow(window), editor.FirstPage, RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop);

        // Assert
        var made = editor.FirstPage.PageLayouts[^1];
        Assert.That((editor.FirstPage.PageLayouts.Count, main.SelectedProfile), Is.EqualTo((pages + 1, made)));
        Assert.That(Texts(made, "key.0", "key.1"), Is.EqualTo(new[] { "key.0", "key.1" }));
        Assert.That(Texts(editor.FirstPage, "key.0", "key.1"), Is.EqualTo(new string?[] { null, null }));
        Assert.That(main.ProfileTree.Rows.First(static row => row.IsNewPage).IsDropTarget, Is.False);
        window.Close();
    }

    private static Border NewPageRow(Window window) =>
        window.GetVisualDescendants().OfType<Border>().First(static border => border.Tag is "TreeRow" && border.DataContext is ProfileTreeRowViewModel { IsNewPage: true });

    /// <summary>Drags key.0 and key.1 of a page over a part of the window.</summary>
    private static void Drag(Window window, Control onto, ProfileItemViewModel from, params RawDragEventType[] steps)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormats.Control, "key.0"));
        data.Add(DataTransferItem.Create(DragFormats.Controls, new[] { "key.0", "key.1" }));
        data.Add(DataTransferItem.Create(DragFormats.Layout, from.Id));
        data.Add(DataTransferItem.Create(DragFormats.Action, from.GetBinding("key.0")!.PrimaryAction.Action));
        var target = Center(window, onto);
        foreach (var step in steps)
        {
            window.DragDrop(target, step, data, DragDropEffects.Move | DragDropEffects.Copy);
        }
    }

    private static MainWindow Show(MainViewModel main)
    {
        var window = new MainWindow { DataContext = main };
        window.Show();
        window.CaptureRenderedFrame()?.Dispose();
        return window;
    }

    private static Border Card(Window window, string controlId) =>
        window.GetVisualDescendants().OfType<Border>().First(border => border.Tag is "ControlCard" && border.DataContext is ControlItemViewModel item && item.Id == controlId);

    private static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        if (OperatingSystem.IsMacOS() && modifiers == RawInputModifiers.Control)
        {
            modifiers = RawInputModifiers.Meta;
        }

        var point = Center(window, control);
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
    }

    /// <summary>Plugins' own settings per control, as the Stream Deck runtime keeps them.</summary>
    private sealed class SettingsRecorder : IPluginStateTransfer
    {
        public Dictionary<ControlSlot, string> Values { get; } = [];

        public void MoveControlSettings(string deviceId, string profileId, string sourceControlId, string targetControlId, bool copy) =>
            TransferControlSettings(new ControlSlot(deviceId, profileId, sourceControlId), new ControlSlot(deviceId, profileId, targetControlId), copy);

        public void TransferControlSettings(ControlSlot source, ControlSlot target, bool copy)
        {
            if (Values.TryGetValue(source, out var value))
            {
                Values[target] = value;
                if (!copy)
                {
                    Values.Remove(source);
                }
            }
        }

        public void CopyProfileSettings(string sourceProfileId, string targetProfileId)
        {
        }

        public void SetControlSettings(ControlSlot control, string actionUuid, System.Text.Json.Nodes.JsonObject settings, string? step = null)
        {
        }
    }

    private sealed class GridDevice : IDevicePlugin, IDeviceOutput
    {
        public const string DeviceId = "test.grid";

        private const int Pitch = 100;
        private const int Size = 80;

        public string Id => DeviceId;

        public string Name => "Grid";

        public IReadOnlyCollection<DeviceDefinition> Devices { get; } =
        [
            new DeviceDefinition(DeviceId, "Grid",
            [
                .. Enumerable.Range(0, 2 * Columns).Select(static index => new PhysicalControl($"key.{index}", $"Key {index + 1}", ControlType.Key,
                    new DeckHost.Contracts.Models.Rect(index % Columns * Pitch, index / Columns * Pitch, Size, Size),
                    InputCapabilities.Press | InputCapabilities.Release, OutputCapabilities.ColorImage | OutputCapabilities.Text, 8, 8)),
                .. Enumerable.Range(0, 2).Select(static index => new PhysicalControl($"encoder.{index}", $"Knob {index + 1}", ControlType.Encoder,
                    new DeckHost.Contracts.Models.Rect(index * Pitch, 2 * Pitch, Size, Size),
                    InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.Rotate, OutputCapabilities.ColorImage | OutputCapabilities.Text, 8, 8)),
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
