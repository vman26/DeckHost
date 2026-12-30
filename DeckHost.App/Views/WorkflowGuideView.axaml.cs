using Avalonia.Controls;
using Avalonia.Threading;

namespace DeckHost.App.Views;

/// <summary>The card of the workflow editor's guide.</summary>
public partial class WorkflowGuideView : UserControl
{
    public WorkflowGuideView()
    {
        InitializeComponent();
    }

    /// <summary>The keyboard starts on Next, on every step.</summary>
    internal void FocusNext() => Dispatcher.UIThread.Post(() => NextButton?.Focus(), DispatcherPriority.Background);
}
