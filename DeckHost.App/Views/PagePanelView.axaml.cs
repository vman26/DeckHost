using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>A page's or folder's own settings in Setup: its name, its background, and what can be done with it.</summary>
public partial class PagePanelView : UserControl
{
    public PagePanelView()
    {
        InitializeComponent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as ProfileManagerViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    // The name is kept when the field is left; Enter does it right away.
    private void Name_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ProfileManagerViewModel page && sender is TextBox box)
        {
            e.Handled = true;
            page.EditingName = box.Text ?? string.Empty;
            box.Text = page.EditingName;
        }
    }

    private void Share_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProfileManagerViewModel { EditingProfile: { } layout } vm)
        {
            ShareLayoutView.Open(this, vm.Main, layout, wholeProfile: false);
        }
    }
}
