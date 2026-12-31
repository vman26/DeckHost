using System;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Enums;
using DeckHost.Core.Rendering;

namespace DeckHost.App.ViewModels;

/// <summary>What belongs together: a knob and the screen it shows itself on, and a profile's own settings in Setup.</summary>
public partial class MainViewModel
{
    /// <summary>The other half of a knob and its screen: the screen of a knob, or the knob that shows itself on a screen.</summary>
    public ControlItemViewModel? LinkedControl(ControlItemViewModel control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.Control.DisplayControlId is { } display
            ? ControlItems.FirstOrDefault(item => SameId(item.Id, display))
            : ControlItems.FirstOrDefault(item => item.Control.DisplayControlId is { } id && SameId(id, control.Id));
    }

    /// <summary>Marks the other half of the selected control on the canvas; none while several are selected.</summary>
    private void MarkLinkedControl()
    {
        var linked = SelectedControl is { } selected && !HasMultiSelection ? LinkedControl(selected) : null;
        foreach (var item in ControlItems)
        {
            item.IsLinked = item == linked;
        }
    }

    /// <summary>Whether a screen shows something of its own, so its knob only gets a strip.</summary>
    internal bool ShowsOwnContent(ControlItemViewModel screen) =>
        SelectedProfile is { } layout && ControlRenderer.HasOwnContent(layout.GetModel(screen.Id), layout.GetBinding(screen.Id)?.PrimaryAction.Action);

    /// <summary>Gives a screen back to its knob: takes off what the screen has, and shows the knob there. One undo step.</summary>
    internal void ShowKnobOn(ControlItemViewModel screen, ControlItemViewModel knob)
    {
        Grouped(T("the knob on its screen"), () =>
        {
            RemoveAssignment(screen.Control);
            ShowOnScreen(knob, true);
        });
        StatusMessage = T($"{screen.DisplayName} shows {knob.DisplayName} now.");
        OfferUndo(StatusMessage);
    }

    /// <summary>Whether a knob draws itself on its screen (as a strip while the screen has an action of its own).</summary>
    internal void ShowOnScreen(ControlItemViewModel knob, bool shows)
    {
        if (SelectedProfile?.GetBinding(knob.Id)?.Model is { } model && model.Appearance.ShowOnLinkedDisplay != shows)
        {
            ApplyBinding(knob.Id, model with { Appearance = model.Appearance with { ShowOnLinkedDisplay = shows } });
        }
    }

    /// <summary>Runs what a control does, as if it was pressed (or swiped) on the device.</summary>
    public void TryControl(ControlItemViewModel control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var inputs = control.Control.Inputs;
        if (inputs.HasFlag(InputCapabilities.Press))
        {
            Simulate(control, InputCapabilities.Press, 1);
            if (inputs.HasFlag(InputCapabilities.Release))
            {
                Simulate(control, InputCapabilities.Release, 0);
            }
        }
        else if (inputs.HasFlag(InputCapabilities.Swipe))
        {
            Simulate(control, InputCapabilities.Swipe, 1);
        }
    }

    /// <summary>Nothing on the device is selected, so Setup shows the profile itself: its name, background and apps.</summary>
    public bool ShowsProfile => !HasEditor && !_setupIsPage && SelectedRootProfile is not null;

    /// <summary>The same for the page or folder on the canvas (<see cref="ShowPage"/>).</summary>
    public bool ShowsPage => !HasEditor && _setupIsPage && SelectedProfile is not null;

    private bool _setupIsPage;

    /// <summary>Shows the profile being edited in Setup, in place of a control.</summary>
    [RelayCommand]
    public void ShowProfile() => ShowInSetup(page: false);

    /// <summary>Shows the page or folder on the canvas in Setup, in place of a control.</summary>
    [RelayCommand]
    public void ShowPage() => ShowInSetup(page: true);

    private void ShowInSetup(bool page)
    {
        _setupIsPage = page;
        SetSelection([], null);
        OnPropertyChanged(nameof(ShowsProfile));
        OnPropertyChanged(nameof(ShowsPage));
    }
}
