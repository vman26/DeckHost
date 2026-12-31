using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
    private WelcomeViewModel? _guide;
    private bool _openedReadyMade;
    private string? _openedGroup;

    /// <summary>Finds the programs the guide offers (tests say which there are).</summary>
    internal Func<IReadOnlyList<Platform.UsedProgram>> FindPrograms { get; set; } = Platform.UsedPrograms.Find;

    /// <summary>The guide dims the panel on the right: a plugin's web page there would be drawn over it.</summary>
    private bool GuideCoversPanel => GuideLayer.IsVisible && _guide is not ({ IsKeyStep: true } or { IsActionsStep: true });

    /// <summary>The welcome guide, from its first step (by itself on the first start).</summary>
    public void OpenWelcome()
    {
        GoHome();
        if (_guide is not null)
        {
            return;
        }

        var guide = new WelcomeViewModel(DataContext as MainViewModel, TryResolve<DeckHost.Core.Interfaces.IDeviceHostService>(), TryResolve<UpdateViewModel>(), TryResolve<DeviceSettingsService>(), FindPrograms);
        guide.DeviceCreatorRequested += (_, _) => OpenDeviceCreator();
        guide.DesktopDeckRequested += (_, _) => OpenDesktopDeck_OnClick(null, new RoutedEventArgs());
        guide.SimulatorRequested += (_, _) => OpenSimulator_OnClick(null, new RoutedEventArgs());
        guide.ImportRequested += (_, _) => ImportProfile_OnClick(null, new RoutedEventArgs());
        guide.PropertyChanged += OnGuideChanged;
        guide.Finished += (_, _) => EndGuide();
        _guide = guide;
        GuideLayer.Card = new WelcomeView { DataContext = guide };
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

            if (step == GuideStep.Actions)
            {
                // An empty key is ready for the action that is clicked, and one group shows what actions are.
                main.SelectedControl = main.ControlItems.FirstOrDefault(static item => item.AssignedBinding is null && item.Control.Type == DeckHost.Contracts.Models.ControlType.Key);
                main.SearchText = string.Empty;
                OpenFirstGroup(main);
            }
            else
            {
                CloseGroup(main);
            }

            if (step == GuideStep.Key)
            {
                // Nothing is selected: the click on a key is what this step is about.
                main.SelectedControl = null;
            }
        }

        if (step == GuideStep.Ask)
        {
            AssistantButton.IsChecked = true;
        }
        else if (step is GuideStep.Start or GuideStep.Actions)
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

    private void OpenFirstGroup(MainViewModel main)
    {
        if (main.ActionGroups.FirstOrDefault() is { } group && !main.ActionGroups.Any(static item => item.IsExpanded))
        {
            _openedGroup = group.PluginId;
            group.IsExpanded = true;
        }
    }

    private void CloseGroup(MainViewModel main)
    {
        if (_openedGroup is { } id && main.ActionGroups.FirstOrDefault(group => group.PluginId == id) is { } group)
        {
            group.IsExpanded = false;
        }

        _openedGroup = null;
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
        GuideLayer.Card = null;
        if (DataContext is MainViewModel main)
        {
            CloseReadyMade(main);
            CloseGroup(main);
        }

        UpdateGuide();
    }

    /// <summary>Shows the guide while no page, window or search is open over what it points at.</summary>
    private void UpdateGuide()
    {
        GuideLayer.IsVisible = _guide is not null && _pages.Count == 0 && !IsSearching;
        HideWebPages(IsSearching || HasWindow || GuideCoversPanel);
        if (GuideLayer.IsVisible)
        {
            Dispatcher.UIThread.Post(PlaceGuide, DispatcherPriority.Background);
        }
    }

    // The parts change size by themselves (a Ready-made opens, the help for a missing device appears).
    private void OnGuideLayoutUpdated(object? sender, EventArgs e) => PlaceGuide();

    /// <summary>The parts of the window a step is about (see <see cref="GuideOverlay.Light"/>).</summary>
    private IEnumerable<Control[]> PartsFor(GuideStep step) => step switch
    {
        GuideStep.Device => [[DeviceButton]],
        GuideStep.Programs => [[DeviceArea], .. JustHappened],
        GuideStep.Start => [[DeviceArea], [ReadyMadeArea.IsEffectivelyVisible ? ReadyMadeArea : ActionsArea], .. JustHappened],
        GuideStep.Actions => [[DeviceArea], ActionsPart, [SearchButton], .. JustHappened],
        GuideStep.Key => [[DeviceArea], [ActionsArea.IsVisible && !IsSideBySide ? ActionsArea : SetupArea], .. JustHappened],
        GuideStep.Ask => [[PanelHead, AssistantArea]],
        _ => [[SettingsNav]],
    };

    /// <summary>The actions with the tabs above them; after a click on an action, its Setup.</summary>
    private Control[] ActionsPart => IsSideBySide ? [ActionsArea] : [PanelHead, ActionsArea.IsVisible ? ActionsArea : SetupArea];

    /// <summary>The offer to undo what the user just did there.</summary>
    private IEnumerable<Control[]> JustHappened => UndoOffer.IsEffectivelyVisible ? [[UndoOffer]] : [];

    private void PlaceGuide()
    {
        if (_guide is { } guide)
        {
            GuideLayer.Light(PartsFor(guide.Step), overFirst: guide.IsStartStep || guide.IsActionsStep || guide.IsKeyStep);
        }
    }
}
