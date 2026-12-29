using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DeckHost.App.Assistant;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>Choosing an AI app, connecting it, and the steps that are left for the user.</summary>
public partial class AiAppSetupView : UserControl
{
    private AiAppSetupViewModel? _shown;

    public AiAppSetupView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow(DataContext as AiAppSetupViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as AiAppSetupViewModel);
    }

    private void Follow(AiAppSetupViewModel? setup)
    {
        if (_shown is not null)
        {
            _shown.CopyRequested -= Copy;
        }

        _shown = setup;
        if (_shown is not null)
        {
            _shown.CopyRequested += Copy;
        }
    }

    private async void Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    /// <summary>Says on the button that it worked.</summary>
    private void Copy_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SetupStep { Copy: { } text } } button)
        {
            Copy(text);
            button.SetCurrentValue(ContentControl.ContentProperty, T("Copied"));
        }
    }

    private void GetApp_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_shown?.AppPage is { } page)
        {
            _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(page));
        }
    }
}
