using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The workflow editor's guide: what it is about is the real canvas, which keeps working.</summary>
public partial class WorkflowEditorView
{
    private WorkflowGuideViewModel? _guide;

    /// <summary>Whether the guide is shown.</summary>
    internal bool ShowsGuide => _guide is not null;

    /// <summary>The guide, from its first step (by itself the first time the editor opens).</summary>
    public void ShowGuide()
    {
        if (_guide is not null)
        {
            return;
        }

        var guide = new WorkflowGuideViewModel();
        var card = new WorkflowGuideView { DataContext = guide };
        guide.Finished += (_, _) => EndGuide();
        guide.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkflowGuideViewModel.Step))
            {
                Dispatcher.UIThread.Post(PlaceGuide, DispatcherPriority.Background);
                card.FocusNext();
            }
        };
        _guide = guide;
        GuideLayer.Card = card;
        GuideLayer.IsVisible = true;
        LayoutUpdated += OnGuideLayoutUpdated;
        card.FocusNext();
    }

    private void ShowGuide_OnClick(object? sender, RoutedEventArgs e) => ShowGuide();

    private void EndGuide()
    {
        LayoutUpdated -= OnGuideLayoutUpdated;
        _guide = null;
        GuideLayer.IsVisible = false;
        GuideLayer.Card = null;
        Canvas.Focus();
    }

    /// <summary>Esc ends the guide, not the editor.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (e is { Key: Key.Escape, Handled: false } && _guide is not null)
        {
            e.Handled = true;
            EndGuide();
        }
    }

    private void OnGuideLayoutUpdated(object? sender, EventArgs e) => PlaceGuide();

    private void PlaceGuide()
    {
        if (_guide is { } guide)
        {
            GuideLayer.Light(PartsFor(guide.Step), overFirst: true);
        }
    }

    // The canvas comes first: the card stands over the bottom of it, free of the nodes.
    private IEnumerable<Control[]> PartsFor(WorkflowGuideStep step) => step switch
    {
        WorkflowGuideStep.Run or WorkflowGuideStep.Link => [[Canvas]],
        WorkflowGuideStep.Add => [[Canvas], [Palette]],
        WorkflowGuideStep.SetUp => [[Canvas], [Inspector]],
        _ => [[Canvas], [RunButtons], [RunLogArea]],
    };
}
