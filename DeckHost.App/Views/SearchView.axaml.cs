using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The search box and its results; the window says what a choice does.</summary>
public partial class SearchView : UserControl
{
    public SearchView()
    {
        InitializeComponent();

        // Tunnel: the box would use the arrow keys itself.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => SearchBox.Focus());
    }

    public event EventHandler<SearchResultViewModel>? Chosen;

    /// <summary>Esc.</summary>
    public event EventHandler? Cancelled;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SearchViewModel search)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                search.Move(e.Key == Key.Down ? 1 : -1);
                if (search.Current is { } current)
                {
                    ResultList.ContainerFromItem(current)?.BringIntoView();
                }

                break;
            case Key.Enter when search.Current is { } chosen:
                Chosen?.Invoke(this, chosen);
                break;
            case Key.Escape:
                Cancelled?.Invoke(this, EventArgs.Empty);
                break;
            case Key.Tab:
                // Nothing else to go to: the results are the arrow keys'.
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Result_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SearchResultViewModel result })
        {
            Chosen?.Invoke(this, result);
        }
    }
}
