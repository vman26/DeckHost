using System;
using Avalonia;
using Avalonia.Controls;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The layouts other people shared, opened from Ready-made.</summary>
public partial class SharedLayoutsView : UserControl
{
    private SharedLayoutsViewModel? _shown;

    public SharedLayoutsView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shown is not null)
        {
            _shown.Added -= OnAdded;
        }

        _shown = DataContext as SharedLayoutsViewModel;
        if (_shown is not null)
        {
            _shown.Added += OnAdded;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_shown is { Items.Count: 0, IsLoading: false })
        {
            _ = _shown.LoadAsync();
        }
    }

    private void OnAdded(object? sender, EventArgs e) => Pages.Close(this);
}
