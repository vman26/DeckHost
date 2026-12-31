using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The page of one installed plugin; closes by itself when the plugin is uninstalled.</summary>
public partial class PluginPageView : UserControl, IHasHeading
{
    private PluginPageViewModel? _followed;

    public PluginPageView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is PluginPageViewModel page)
        {
            _followed = page;
            page.Gone += Close;
            page.Attach();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_followed is { } page)
        {
            _followed = null;
            page.Gone -= Close;
            page.Detach();
        }

        base.OnDetachedFromVisualTree(e);
    }

    // Not from inside the list's own change, nor while this page is still being shown.
    private void Close() => Dispatcher.UIThread.Post(() =>
    {
        if (_followed is not null)
        {
            Pages.Close(this);
        }
    });
}
