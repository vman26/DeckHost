using Avalonia;
using Avalonia.Controls;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The Variables page; its list follows the variables while it is shown.</summary>
public partial class VariablesView : UserControl
{
    public VariablesView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as VariablesViewModel)?.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as VariablesViewModel)?.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
