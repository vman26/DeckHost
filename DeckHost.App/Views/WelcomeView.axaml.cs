using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The welcome guide's card; the main window places it and ends it.</summary>
public partial class WelcomeView : UserControl
{
    private WelcomeViewModel? _vm;

    public WelcomeView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as WelcomeViewModel);
    }

    private void Bind(WelcomeViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelChanged;
            _vm.StopWatching();
        }

        _vm = vm;
        if (vm is not null)
        {
            vm.PropertyChanged += OnViewModelChanged;
            if (TopLevel.GetTopLevel(this) is not null)
            {
                vm.StartWatching();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Follows plugged-in devices only while shown (the guide goes when it ends).
        _vm?.StartWatching();
        FocusNext();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm?.StopWatching();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WelcomeViewModel.Step))
        {
            FocusNext();
        }
    }

    /// <summary>The keyboard starts on Next, on every step.</summary>
    private void FocusNext() => Dispatcher.UIThread.Post(() => NextButton?.Focus(), DispatcherPriority.Loaded);

    private async void CopyCommands_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        var copied = false;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            try
            {
                await clipboard.SetTextAsync(_vm.HelpCommands);
                copied = true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                copied = false;
            }
        }

        _vm.CommandsCopied(copied);
    }
}
