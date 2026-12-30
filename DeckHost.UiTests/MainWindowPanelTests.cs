using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>The main window's panel on the right, the list on the left with the mouse and the keyboard, and the remembered window.</summary>
public sealed class MainWindowPanelTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";

    private static MainWindow Show(MainViewModel main)
    {
        var window = new MainWindow { DataContext = main };
        window.Show();
        Draw(window);
        return window;
    }

    private static void Draw(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Draw(window);
    }

    private static Border Card(Window window, string controlId) =>
        window.GetVisualDescendants().OfType<Border>().First(border => border.Tag is "ControlCard" && border.DataContext is ControlItemViewModel item && item.Id == controlId);

    private static Border TreeRow(Window window, string name) =>
        window.GetVisualDescendants().OfType<Border>().First(border => border.Tag is "TreeRow" && border.DataContext is ProfileTreeRowViewModel row && row.Name == name);

    private static ToggleButton Tab(Window window, string name) => window.FindControl<ToggleButton>(name)!;

    private static ControlCustomizationView Setup(Window window) => window.GetVisualDescendants().OfType<ControlCustomizationView>().First();

    private static Border ActionRow(MainWindow window, MainViewModel main, string actionId)
    {
        main.ActionGroups.First(group => group.Actions.Any(action => action.Id == actionId)).IsExpanded = true;
        Draw(window);
        return window.GetVisualDescendants().OfType<Border>().First(border => border.Classes.Contains("actionItem") && border.DataContext is ActionItemViewModel action && action.Id == actionId);
    }

    [AvaloniaTest]
    public async Task ActionClicked_ControlSelected_PutsItThereAndShowsSetup()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        Click(window, Card(window, SecondKey));
        Tab(window, "ActionsTab").IsChecked = true;

        // Act
        Click(window, ActionRow(window, editor.Main, "builtin.clock"));

        // Assert
        Assert.That((editor.Main.SelectedProfile!.GetModel(SecondKey)?.Action.ActionId, Tab(window, "SetupTab").IsChecked), Is.EqualTo(("builtin.clock", (bool?)true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task ActionClicked_ControlInUse_ReplacesItAndOffersUndo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        Click(window, Card(window, FirstKey));
        Tab(window, "ActionsTab").IsChecked = true;
        Click(window, ActionRow(window, editor.Main, "builtin.clock"));
        Tab(window, "ActionsTab").IsChecked = true;
        Click(window, ActionRow(window, editor.Main, "builtin.counter"));
        var offered = editor.Main.HasUndoOffer;

        // Act
        editor.Main.Undo();

        // Assert
        Assert.That((offered, editor.Main.SelectedProfile!.GetModel(FirstKey)?.Action.ActionId), Is.EqualTo((true, "builtin.clock")));
        window.Close();
    }

    [AvaloniaTest]
    public async Task ControlClicked_HowItLooksWasOpen_StaysOnHowItLooks()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        Click(window, Card(window, FirstKey));
        Click(window, Setup(window).FindControl<RadioButton>("LooksTab")!);

        // Act
        Click(window, Card(window, SecondKey));

        // Assert
        Assert.That((Setup(window).ShowsLooks, Setup(window).FindControl<Control>("DoesScroll")!.IsVisible), Is.EqualTo((true, false)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task ControlClicked_ActionsOpen_ShowsSetup()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        Tab(window, "ActionsTab").IsChecked = true;

        // Act
        Click(window, Card(window, FirstKey));

        // Assert
        Assert.That((window.FindControl<Control>("SetupArea")!.IsVisible, window.FindControl<Control>("ActionsArea")!.IsVisible), Is.EqualTo((true, false)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task ChooseWhatItDoes_EmptyControl_ShowsTheActions()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        Click(window, Card(window, FirstKey));

        // Act
        Click(window, Setup(window).FindControl<Button>("ChooseActionButton")!);

        // Assert
        Assert.That(window.FindControl<Control>("ActionsArea")!.IsVisible, Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task SideBySide_TurnedOn_ShowsSetupAndActionsTogether()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);

        // Act
        Tab(window, "SideBySideButton").IsChecked = true;
        Draw(window);

        // Assert
        Assert.That((window.FindControl<Control>("SetupArea")!.IsVisible, window.FindControl<Control>("ActionsArea")!.IsVisible, Tab(window, "ActionsTab").IsVisible), Is.EqualTo((true, true, false)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task SideBySide_SmallWindow_KeepsOnePanel()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        Tab(window, "SideBySideButton").IsChecked = true;

        // Act
        window.Width = window.MinWidth;
        Draw(window);

        // Assert
        Assert.That((window.FindControl<Control>("ActionsArea")!.IsVisible, Tab(window, "ActionsTab").IsVisible), Is.EqualTo((false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task TreeRowClicked_PageOpenOverTheLayout_ShowsThatPageOfTheProfile()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.AddPage();
        var window = Show(editor.Main);
        window.OpenPage("Settings", new TextBlock { Text = "settings" });

        // Act
        Click(window, TreeRow(window, "Page 1"));

        // Assert
        Assert.That((editor.Main.SelectedProfile!.IsRoot, window.FindControl<Control>("Workspace")!.IsVisible), Is.EqualTo((true, true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task TreeRowKeys_LeftOnAProfile_CollapsesIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = Show(editor.Main);
        TreeRow(window, editor.Main.SelectedRootProfile!.Name).Focus();

        // Act
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);

        // Assert
        Assert.That(editor.Main.ProfileTree.Rows.Any(static row => row.IsPage), Is.False);
        window.Close();
    }

    [AvaloniaTest]
    public async Task RememberLayout_NextStart_OpensAsItWasLeft()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var file = Path.Combine(editor.Root, "window.json");
        var first = new MainWindow { DataContext = editor.Main };
        first.RememberLayout(file);
        first.Show();
        first.Width = 1300;
        Tab(first, "SideBySideButton").IsChecked = true;
        editor.Main.ProfileTree.CollapseAll();
        Draw(first);
        first.SaveLayout();
        first.Close();

        // Act
        var next = new MainWindow { DataContext = editor.Main };
        next.RememberLayout(file);

        // Assert
        Assert.That((next.Width, Tab(next, "SideBySideButton").IsChecked, WindowLayout.Load(file).Folded?.Values.All(static folded => folded)), Is.EqualTo((1300d, (bool?)true, (bool?)true)));
    }

    [Test]
    public void IsReachable_MonitorUnplugged_IsFalse()
    {
        // Arrange
        var left = new WindowLayout(X: 2500, Y: 100);
        PixelRect[] screens = [new(0, 0, 1920, 1080)];

        // Act, Assert
        Assert.That(left.IsReachable(screens), Is.False);
    }

    [Test]
    public void IsReachable_TitleBarOnAScreen_IsTrue()
    {
        // Arrange
        var left = new WindowLayout(X: -200, Y: 20);
        PixelRect[] screens = [new(0, 0, 1920, 1080)];

        // Act, Assert
        Assert.That(left.IsReachable(screens), Is.True);
    }

    [Test]
    public void Load_BrokenFile_GivesTheDefaults()
    {
        // Arrange
        var file = Path.Combine(Path.GetTempPath(), "deckhost-window-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{ not json");

        // Act
        var layout = WindowLayout.Load(file);
        File.Delete(file);

        // Assert
        Assert.That(layout, Is.EqualTo(new WindowLayout()));
    }
}
