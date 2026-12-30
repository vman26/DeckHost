using System;
using CommunityToolkit.Mvvm.Input;

namespace DeckHost.App.ViewModels;

/// <summary>What the workflow editor's guide is at.</summary>
public enum WorkflowGuideStep
{
    /// <summary>What a workflow is, how a run goes, and when the simple list is enough.</summary>
    Run,

    /// <summary>Adding nodes and actions.</summary>
    Add,

    /// <summary>Linking them.</summary>
    Link,

    /// <summary>Setting a node up.</summary>
    SetUp,

    /// <summary>Trying it.</summary>
    Try,
}

/// <summary>
/// The workflow editor's guide: a few cards over the real canvas, the first time the editor opens and from its ⋯ menu.
/// The view lights up what each step is about (<c>WorkflowEditorView.Guide.cs</c>).
/// </summary>
public sealed partial class WorkflowGuideViewModel : ViewModelBase
{
    public const int StepCount = 5;

    private WorkflowGuideStep _step;

    /// <summary>Raised when the guide is finished or skipped.</summary>
    public event EventHandler? Finished;

    public WorkflowGuideStep Step
    {
        get => _step;
        private set
        {
            if (SetProperty(ref _step, value))
            {
                foreach (var name in new[] { nameof(StepText), nameof(Title), nameof(Text), nameof(More), nameof(CanGoBack), nameof(IsLast), nameof(NextLabel) })
                {
                    OnPropertyChanged(name);
                }
            }
        }
    }

    public bool CanGoBack => Step > WorkflowGuideStep.Run;

    public bool IsLast => Step == WorkflowGuideStep.Try;

    public string NextLabel => IsLast ? T("Done") : T("Next");

    public string StepText => T($"{(int)Step + 1} of {StepCount}");

    public string Title => Step switch
    {
        WorkflowGuideStep.Run => T("This is a workflow"),
        WorkflowGuideStep.Add => T("Add what it should do"),
        WorkflowGuideStep.Link => T("Link the nodes"),
        WorkflowGuideStep.SetUp => T("Set a node up"),
        _ => T("Try it"),
    };

    public string Text => Step switch
    {
        WorkflowGuideStep.Run => T("A run starts at a When node and follows the lines from left to right, one node after the other."),
        WorkflowGuideStep.Add => T("Click a node or an action to add it after the selected one, or drag it onto the canvas. Drop it on a line and it goes in between."),
        WorkflowGuideStep.Link => T("Drag from a dot on the right of a node onto another node. Two lines from one dot run side by side. An If has a dot for yes and one for no."),
        WorkflowGuideStep.SetUp => T("Click a node and its settings are here: which key starts it, how long it waits, what it checks. Each change is on your device right away."),
        _ => T("Run starts it as if you used the key, and its actions really happen. Each node lights up when it runs, and the run log at the bottom right says what happened."),
    };

    /// <summary>The smaller text under it: when you need this, and what else there is.</summary>
    public string More => Step switch
    {
        WorkflowGuideStep.Run => T("Only a few actions in a row? The list in Setup is easier: Press, Press twice and Hold can each have several steps. A workflow can also choose, repeat, and start by itself."),
        WorkflowGuideStep.Add => T("Wait pauses, If and Switch choose, Repeat does it again, and Set variable remembers something."),
        WorkflowGuideStep.Link => T("Click a line and press Delete to take it off. Arrange tidies everything up."),
        WorkflowGuideStep.SetUp => T("A When node can also start by itself: on a timer, when an app comes to the front, or when a value changes."),
        _ => T("Undo takes back any change. This guide is in the ⋯ menu at the top right."),
    };

    [RelayCommand]
    private void Next()
    {
        if (IsLast)
        {
            Finish();
            return;
        }

        Step++;
    }

    [RelayCommand]
    private void Back()
    {
        if (CanGoBack)
        {
            Step--;
        }
    }

    [RelayCommand]
    private void Finish() => Finished?.Invoke(this, EventArgs.Empty);
}
