using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>The welcome guide over the real window: what each step lights up, what still works, and how it ends.</summary>
public sealed class WelcomeViewTests
{
    private static async Task<(TestEditor Editor, MainWindow Window)> OpenGuideAsync(int next = 0)
    {
        var editor = await TestEditor.OpenAsync();
        var window = new MainWindow { DataContext = editor.Main, Width = 1300, Height = 850 };
        window.Show();
        window.OpenWelcome();
        Dispatcher.UIThread.RunJobs();
        for (var step = 0; step < next; step++)
        {
            Guide(window)!.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }

        return (editor, window);
    }

    private static WelcomeViewModel? Guide(MainWindow window) => (window.FindControl<GuideOverlay>("GuideLayer")!.Card)?.DataContext as WelcomeViewModel;

    private static bool IsShown(MainWindow window) => window.FindControl<Control>("GuideLayer")!.IsVisible;

    /// <summary>Whether a click in the middle of a part gets to it, or to the dim guide over it.</summary>
    private static bool IsReached(MainWindow window, Control part)
    {
        // Clicks go by what was drawn last.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        var middle = part.TranslatePoint(new Point(part.Bounds.Width / 2, part.Bounds.Height / 2), window)!.Value;
        return window.InputHitTest(middle) is Visual hit && (hit == part || part.IsVisualAncestorOf(hit));
    }

    [AvaloniaTest]
    public async Task OpenWelcome_TheFirstStep_IsAboutTheDeviceWithTheFocusOnNext()
    {
        // Arrange and act
        var (editor, window) = await OpenGuideAsync();
        await using var _ = editor;

        // Assert
        Assert.That((Guide(window)!.Step, Guide(window)!.StepText), Is.EqualTo((GuideStep.Device, "1 of 6")));
        Assert.That(window.GetVisualDescendants().OfType<Button>().First(static button => button.Name == "NextButton").IsFocused, Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task OpenWelcome_TheFirstStep_OnlyLetsTheDeviceButtonThrough()
    {
        // Arrange and act
        var (editor, window) = await OpenGuideAsync();
        await using var _ = editor;

        // Assert
        Assert.That((IsReached(window, window.FindControl<Button>("DeviceButton")!), IsReached(window, window.FindControl<Button>("PluginsNav")!)), Is.EqualTo((true, false)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task Next_ToTheSecondStep_ShowsReadyMadeOpenAndUsable()
    {
        // Arrange and act
        var (editor, window) = await OpenGuideAsync(next: 1);
        await using var _ = editor;

        // Assert
        Assert.That(editor.Main.ReadyMade.IsExpanded, Is.True);
        Assert.That(IsReached(window, window.FindControl<Control>("ReadyMadeArea")!.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First()), Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task Next_ToTheActionsStep_ShowsActionsReadyForAnEmptyKey()
    {
        // Arrange and act
        var (editor, window) = await OpenGuideAsync(next: (int)GuideStep.Actions);
        await using var _ = editor;

        // Assert
        Assert.That(window.FindControl<RadioButton>("ActionsTab")!.IsChecked, Is.True);
        Assert.That(editor.Main.ActionGroups[0].IsExpanded, Is.True);
        Assert.That(editor.Main.SelectedControl, Is.Not.Null);
        Assert.That(IsReached(window, window.FindControl<Control>("ActionSearch")!), Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task Next_ToTheAskStep_OpensAskAndKeepsTheFocusOnNext()
    {
        // Arrange and act
        var (editor, window) = await OpenGuideAsync(next: (int)GuideStep.Ask);
        await using var _ = editor;

        // Assert
        Assert.That(window.FindControl<RadioButton>("AssistantButton")!.IsChecked, Is.True);
        Assert.That(editor.Main.ActionGroups[0].IsExpanded, Is.False);
        Assert.That(window.GetVisualDescendants().OfType<Button>().First(static button => button.Name == "NextButton").IsFocused, Is.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task OpenSearch_DuringTheGuide_IsOnTopAndBringsTheGuideBack()
    {
        // Arrange
        var (editor, window) = await OpenGuideAsync(next: (int)GuideStep.Actions);
        await using var _ = editor;

        // Act
        window.OpenSearch();
        var during = IsShown(window);
        window.CloseSearch();

        // Assert
        Assert.That((during, IsShown(window)), Is.EqualTo((false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task SelectControl_InTheKeyStep_ExplainsItsSetup()
    {
        // Arrange
        var (editor, window) = await OpenGuideAsync(next: (int)GuideStep.Key);
        await using var _ = editor;
        var before = Guide(window)!.Title;

        // Act
        editor.Main.SelectControl(editor.Main.ControlItems[0].Control);

        // Assert
        Assert.That((before, Guide(window)!.Title), Is.EqualTo(("Click a key", "This is its Setup")));
        window.Close();
    }

    [AvaloniaTest]
    public async Task Next_InEveryStep_KeepsTheCardInsideTheWindow()
    {
        // Arrange
        var (editor, window) = await OpenGuideAsync();
        await using var _ = editor;
        var host = window.FindControl<GuideOverlay>("GuideLayer")!.CardHost;
        var inside = new List<bool>();

        // Act
        for (var step = 0; step < WelcomeViewModel.StepCount; step++)
        {
            Dispatcher.UIThread.RunJobs();
            inside.Add(new Rect(window.Bounds.Size).Contains(new Rect(Canvas.GetLeft(host), Canvas.GetTop(host), host.Bounds.Width, host.Bounds.Height)));
            if (step < WelcomeViewModel.StepCount - 1)
            {
                Guide(window)!.NextCommand.Execute(null);
            }
        }

        // Assert
        Assert.That(inside, Is.All.True);
        window.Close();
    }

    [AvaloniaTest]
    public async Task OpenPage_DuringTheGuide_ComesFirstAndBringsTheGuideBack()
    {
        // Arrange
        var (editor, window) = await OpenGuideAsync(next: 1);
        await using var _ = editor;

        // Act
        window.OpenPage("Import a profile", new TextBlock { Text = "import" });
        Dispatcher.UIThread.RunJobs();
        var during = IsShown(window);
        window.StepBack();
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That((during, IsShown(window), Guide(window)!.Step), Is.EqualTo((false, true, GuideStep.Start)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task Escape_DuringTheGuide_EndsItAndFoldsReadyMade()
    {
        // Arrange
        var (editor, window) = await OpenGuideAsync(next: 1);
        await using var _ = editor;

        // Act
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That((IsShown(window), Guide(window), editor.Main.ReadyMade.IsExpanded), Is.EqualTo((false, (WelcomeViewModel?)null, false)));
        window.Close();
    }
}
