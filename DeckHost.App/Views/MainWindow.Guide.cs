using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>
/// The welcome guide over the window: everything dims except the part a step is about, which works as always, and the
/// card (<see cref="WelcomeView"/>) stands next to it. A page or window opened meanwhile (importing a profile, teaching
/// a USB device) comes first; the guide is back when it closes.
/// </summary>
public partial class MainWindow
{
    private const double GuideGap = 14;
    private const double GuideInflate = 4;
    private const double GuideCorner = 12;

    private WelcomeViewModel? _guide;
    private IReadOnlyList<Rect> _guideParts = [];
    private Rect _guideArea;
    private bool _openedReadyMade;

    /// <summary>The guide dims the panel on the right: a plugin's web page there would be drawn over it.</summary>
    private bool GuideCoversPanel => GuideLayer.IsVisible && _guide is not { IsKeyStep: true };

    /// <summary>The welcome guide, from its first step (by itself on the first start).</summary>
    public void OpenWelcome()
    {
        GoHome();
        if (_guide is not null)
        {
            return;
        }

        var guide = new WelcomeViewModel(DataContext as MainViewModel, TryResolve<DeckHost.Core.Interfaces.IDeviceHostService>(), TryResolve<UpdateViewModel>(), TryResolve<DeviceSettingsService>());
        guide.DeviceCreatorRequested += (_, _) => OpenDeviceCreator();
        guide.DesktopDeckRequested += (_, _) => OpenDesktopDeck_OnClick(null, new RoutedEventArgs());
        guide.SimulatorRequested += (_, _) => OpenSimulator_OnClick(null, new RoutedEventArgs());
        guide.ImportRequested += (_, _) => ImportProfile_OnClick(null, new RoutedEventArgs());
        guide.PropertyChanged += OnGuideChanged;
        guide.Finished += (_, _) => EndGuide();
        _guide = guide;
        GuideHost.Content = new WelcomeView { DataContext = guide };
        LayoutUpdated += OnGuideLayoutUpdated;
        UpdateGuide();
    }

    private void ShowTips_OnClick(object? sender, RoutedEventArgs e)
    {
        MenuButton.Flyout?.Hide();
        OpenWelcome();
    }

    private void OnGuideChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WelcomeViewModel.Step) && _guide is { } guide)
        {
            ShowPartFor(guide.Step);
        }
    }

    /// <summary>Opens what a step is about.</summary>
    private void ShowPartFor(GuideStep step)
    {
        if (DataContext is MainViewModel main)
        {
            if (step == GuideStep.Start)
            {
                _openedReadyMade |= !main.ReadyMade.IsExpanded;
                main.SearchText = string.Empty;
                main.ReadyMade.IsExpanded = true;
            }
            else
            {
                CloseReadyMade(main);
            }

            if (step == GuideStep.Key)
            {
                // Nothing is selected: the click on a key is what this step is about.
                main.SelectedControl = null;
            }
        }

        if (step == GuideStep.Start)
        {
            if (!IsSideBySide)
            {
                ActionsTab.IsChecked = true;
            }
        }
        else
        {
            ShowSetup();
        }

        UpdateGuide();
    }

    /// <summary>Ready-made is folded again when the guide was the one that opened it.</summary>
    private void CloseReadyMade(MainViewModel main)
    {
        if (_openedReadyMade)
        {
            _openedReadyMade = false;
            main.ReadyMade.IsExpanded = false;
        }
    }

    private void EndGuide()
    {
        if (_guide is not { } guide)
        {
            return;
        }

        guide.PropertyChanged -= OnGuideChanged;
        LayoutUpdated -= OnGuideLayoutUpdated;
        _guide = null;
        _guideParts = [];
        GuideHost.Content = null;
        if (DataContext is MainViewModel main)
        {
            CloseReadyMade(main);
        }

        UpdateGuide();
    }

    /// <summary>Shows the guide while no page or window is open over what it points at.</summary>
    private void UpdateGuide()
    {
        GuideLayer.IsVisible = _guide is not null && _pages.Count == 0;
        HideWebPages(IsSearching || HasWindow || GuideCoversPanel);
        if (GuideLayer.IsVisible)
        {
            Dispatcher.UIThread.Post(PlaceGuide, DispatcherPriority.Background);
        }
    }

    // The parts change size by themselves (a Ready-made opens, the help for a missing device appears).
    private void OnGuideLayoutUpdated(object? sender, EventArgs e) => PlaceGuide();

    /// <summary>The parts of the window a step is about; the card goes with the first.</summary>
    private IEnumerable<Control> PartsFor(GuideStep step) => step switch
    {
        GuideStep.Device => [DeviceButton],
        GuideStep.Start => [DeviceArea, ReadyMadeArea.IsEffectivelyVisible ? ReadyMadeArea : ActionsArea, .. JustHappened],
        GuideStep.Key => [DeviceArea, ActionsArea.IsVisible && !IsSideBySide ? ActionsArea : SetupArea, .. JustHappened],
        _ => [SettingsNav],
    };

    /// <summary>The offer to undo what the user just did there.</summary>
    private IEnumerable<Control> JustHappened => UndoOffer.IsEffectivelyVisible ? [UndoOffer] : [];

    private void PlaceGuide()
    {
        if (_guide is not { } guide || !GuideLayer.IsVisible || GuideHost.Content is not Control card)
        {
            return;
        }

        var area = new Rect(GuideLayer.Bounds.Size);
        var parts = PartsFor(guide.Step).Select(part => PartIn(part, area)).Where(static part => part is { Width: > 0, Height: > 0 }).ToList();
        if (parts.Count > 0 && (area != _guideArea || !parts.SequenceEqual(_guideParts)))
        {
            _guideArea = area;
            _guideParts = parts;
            GuideDim.Data = Shape(parts.Prepend(area));
            GuideOutline.Data = Shape(parts);
        }

        if (parts.Count == 0)
        {
            return;
        }

        card.MaxHeight = Math.Max(0, area.Height - 2 * GuideGap);
        var place = guide.IsStartStep || guide.IsKeyStep
            ? GuidePlacement.OverTheBottomOf(parts[0], card.Bounds.Size, area.Size, GuideGap)
            : GuidePlacement.Beside(parts[0], card.Bounds.Size, area.Size, GuideGap);
        if (place != new Point(Canvas.GetLeft(GuideHost), Canvas.GetTop(GuideHost)))
        {
            Canvas.SetLeft(GuideHost, place.X);
            Canvas.SetTop(GuideHost, place.Y);
        }
    }

    /// <summary>Where a part is in the window, with some room around it. A Viewbox draws its child in another scale.</summary>
    private Rect PartIn(Control part, Rect area) =>
        part.TransformToVisual(GuideLayer) is { } toLayer
            ? new Rect(part.Bounds.Size).TransformToAABB(toLayer).Inflate(GuideInflate).Intersect(area)
            : default;

    /// <summary>The rectangles as one shape: where a second one lies in the first there is a hole, which lets clicks through.</summary>
    private static GeometryGroup Shape(IEnumerable<Rect> parts)
    {
        var shape = new GeometryGroup { FillRule = FillRule.EvenOdd };
        foreach (var part in parts)
        {
            shape.Children.Add(new RectangleGeometry(part, GuideCorner, GuideCorner));
        }

        return shape;
    }
}
