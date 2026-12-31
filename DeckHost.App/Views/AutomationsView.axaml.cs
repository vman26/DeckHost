using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The Automations page: the workflows of every device and the values they use; both follow what happens while it is shown.</summary>
public partial class AutomationsView : UserControl
{
    public AutomationsView()
    {
        InitializeComponent();
    }

    private void ShowPlace_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AutomationsViewModel page && sender is Control { DataContext: AutomationRowViewModel { Placed: { } placed } })
        {
            var window = TopLevel.GetTopLevel(this) as MainWindow;
            window?.GoHome();
            page.Main.ShowPlace(placed);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as AutomationsViewModel)?.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as AutomationsViewModel)?.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
