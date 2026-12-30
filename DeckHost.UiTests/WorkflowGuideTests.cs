using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Models;
using DeckHost.Core.Models;

namespace DeckHost.UiTests;

/// <summary>The workflow editor's guide: cards over the real canvas that end without closing the editor.</summary>
public sealed class WorkflowGuideTests
{
    private static async Task<(TestEditor Editor, MainWindow Window, WorkflowEditorView View)> OpenGuideAsync()
    {
        var editor = await TestEditor.OpenAsync();
        var window = new MainWindow { DataContext = editor.Main, Width = 1300, Height = 850 };
        window.Show();
        OpenWorkflow(editor);
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<WorkflowEditorView>().Single();
        view.ShowGuide();
        Dispatcher.UIThread.RunJobs();
        return (editor, window, view);
    }

    private static void OpenWorkflow(TestEditor editor)
    {
        var control = editor.Main.ControlItems[0].Id;
        var scaffold = editor.Main.ActionGroups.SelectMany(static group => group.Actions).First(static action => action.Id == "builtin.workflow").ToActionReference();
        editor.Main.ApplyBinding(control, new ControlBinding(control, ProfileActionKind.Workflow, scaffold, new ControlAppearance(), []) { Workflow = new Workflow { Nodes = [new WorkflowNode("t", WorkflowNodeKinds.Trigger)] } });
        editor.Main.OpenWorkflowEditor(control);
    }

    private static WorkflowGuideViewModel Guide(WorkflowEditorView view) => (WorkflowGuideViewModel)view.FindControl<GuideOverlay>("GuideLayer")!.Card!.DataContext!;

    [AvaloniaTest]
    public async Task OpenWorkflowEditor_InATestWindow_DoesNotOpenTheGuideByItself()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var window = new MainWindow { DataContext = editor.Main, Width = 1300, Height = 850 };
        window.Show();

        // Act
        OpenWorkflow(editor);
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That(window.GetVisualDescendants().OfType<WorkflowEditorView>().Single().ShowsGuide, Is.False);
        window.Close();
    }

    [AvaloniaTest]
    public async Task Next_ThroughEveryStep_EndsTheGuideAndKeepsTheEditor()
    {
        // Arrange
        var (editor, window, view) = await OpenGuideAsync();
        await using var _ = editor;
        var guide = Guide(view);

        // Act
        for (var step = 0; step < WorkflowGuideViewModel.StepCount; step++)
        {
            guide.NextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }

        // Assert
        Assert.That((view.ShowsGuide, view.IsAttachedToVisualTree()), Is.EqualTo((false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task Escape_DuringTheGuide_EndsItAndKeepsTheEditor()
    {
        // Arrange
        var (editor, window, view) = await OpenGuideAsync();
        await using var _ = editor;

        // Act
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That((view.ShowsGuide, view.IsAttachedToVisualTree()), Is.EqualTo((false, true)));
        window.Close();
    }
}
