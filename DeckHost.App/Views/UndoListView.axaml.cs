using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The list behind the Undo and Redo buttons (right-click).</summary>
public partial class UndoListView : UserControl
{
    public UndoListView() => InitializeComponent();

    /// <summary>A step was taken: the list can close.</summary>
    public event EventHandler? Taken;

    private void Mark(object? sender) =>
        (DataContext as UndoListViewModel)?.Mark((sender as Control)?.DataContext as UndoListItemViewModel);

    private void Step_OnPointed(object? sender, PointerEventArgs e) => Mark(sender);

    private void Step_OnFocused(object? sender, RoutedEventArgs e) => Mark(sender);

    private void Steps_OnPointerExited(object? sender, PointerEventArgs e) => Mark(null);

    private void Step_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is UndoListViewModel list && sender is Control { DataContext: UndoListItemViewModel step })
        {
            Taken?.Invoke(this, EventArgs.Empty);
            list.Take(step);
        }
    }
}
