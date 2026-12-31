using Avalonia.Media;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using System;

namespace DeckHost.App.ViewModels;

public class ControlItemViewModel : ViewModelBase
{
    private const double CompactHeight = 60;

    private ControlBindingViewModel? _assignedBinding;
    private bool _isSelected;
    private bool _isCut;

    /// <param name="placed">Where it is drawn on the canvas (<see cref="Views.DeviceGeometry"/>); its layout bounds when not given.</param>
    public ControlItemViewModel(PhysicalControl control, Rect? placed = null)
    {
        Control = control;
        Id = control.Id;
        DisplayName = Numbered(control.DisplayName);
        Type = control.Type;
        var rect = placed ?? control.Bounds;
        X = rect.X;
        Y = rect.Y;
        Width = rect.Width;
        Height = rect.Height;
        InputsLabel = CapabilityFormatter.Format(control.Inputs, T("None"));
        OutputsLabel = CapabilityFormatter.Format(control.Outputs, T("None"));
        SupportsAppearance = control.Outputs != OutputCapabilities.None || control.HasLinkedDisplay;
    }

    public PhysicalControl Control { get; }

    public string Id { get; }

    public string DisplayName { get; }

    public ControlType Type { get; }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    /// <summary>Whether text and images can be set: the control has a display, or borrows one (a knob and its touch zone).</summary>
    public bool SupportsAppearance { get; }

    public bool SupportsLight => Control.HasLight;

    /// <summary>Every control can be customized: appearance, action settings, Multi Action steps or its LED.</summary>

    /// <summary>Thin controls (the swipe bar) only show their name.</summary>
    public bool IsCompact => Height < CompactHeight;

    public bool ShowDetails => !IsCompact && !IsKnob;

    /// <summary>Keys and zones show their name until the first frame arrives; a knob shows no text (its tooltip names it).</summary>
    public bool ShowName => Control.HasImageOutput;

    /// <summary>The texts on a key or screen until its first picture comes.</summary>
    public bool ShowsPlaceholder => !HasPreview && Control.HasImageOutput;

    /// <summary>A button without a screen says what it does in the middle; a small round one has no room for it.</summary>
    public bool ShowButtonName => !Control.HasImageOutput && !IsKnob && !IsSwipe && !Views.ControlFaceView.IsRound(Control);

    /// <summary>As large as the bar for a swipe allows.</summary>
    public double SwipeTextSize => Math.Clamp(Height * 0.6, 6, 11);

    public string InputsLabel { get; }

    public string OutputsLabel { get; }

    public string TypeLabel => Type switch
    {
        ControlType.Key => T("Key"),
        ControlType.Button => T("Button"),
        ControlType.Encoder => T("Knob"),
        ControlType.TouchSurface => T("Touch"),
        ControlType.Display => T("Display"),
        ControlType.Slider => T("Slider"),
        _ => Type.ToString(),
    };

    public ControlBindingViewModel? AssignedBinding
    {
        get => _assignedBinding;
        set
        {
            if (ReferenceEquals(_assignedBinding, value))
            {
                return;
            }

            _assignedBinding = value;
            OnPropertyChanged(nameof(AssignedBinding));
            RefreshComputedState();
        }
    }

    private Avalonia.Media.Imaging.WriteableBitmap? _previewBitmap;
    private bool _isPressed;
    private ControlBinding? _unavailableBinding;
    private string _inputIndicator = string.Empty;
    private Avalonia.Threading.DispatcherTimer? _flashTimer;

    /// <summary>The exact image the device shows for this control (null for controls without a display).</summary>
    public Avalonia.Media.Imaging.WriteableBitmap? PreviewBitmap
    {
        get => _previewBitmap;
        private set
        {
            if (SetProperty(ref _previewBitmap, value))
            {
                OnPropertyChanged(nameof(HasPreview));
                OnPropertyChanged(nameof(ShowTextPreview));
                OnPropertyChanged(nameof(ShowsPlaceholder));
            }
        }
    }

    public bool HasPreview => PreviewBitmap is not null;

    /// <summary>Text card for a control before its first frame (not on knobs: they show only their LED ring).</summary>
    public bool ShowTextPreview => !HasPreview && ShowDetails;

    /// <summary>True while the control is held down on the device (or double-clicked in the editor).</summary>
    public bool IsPressed
    {
        get => _isPressed;
        private set => SetProperty(ref _isPressed, value);
    }

    /// <summary>Short-lived marker for rotations and swipes, e.g. "◀" or "▶".</summary>
    public string InputIndicator
    {
        get => _inputIndicator;
        private set
        {
            if (SetProperty(ref _inputIndicator, value))
            {
                OnPropertyChanged(nameof(HasInputIndicator));
            }
        }
    }

    public bool HasInputIndicator => InputIndicator.Length > 0;

    public void SetPreview(int width, int height, byte[] rgba)
    {
        var bitmap = Views.FrameBitmaps.Copy(width, height, rgba, PreviewBitmap);

        // A new instance makes the Image control redraw.
        PreviewBitmap = null;
        PreviewBitmap = bitmap;
    }

    /// <summary>Shows an input on the canvas: held state for press/release, a short flash for the rest.</summary>
    public void ShowInput(Contracts.Enums.InputCapabilities inputEvent, int value)
    {
        switch (inputEvent)
        {
            case Contracts.Enums.InputCapabilities.Press when Type != ControlType.TouchSurface:
                IsPressed = true;
                InputIndicator = string.Empty;
                return;
            case Contracts.Enums.InputCapabilities.Release when Type == ControlType.TouchSurface:
                // A tap's release comes right after its press: let the flash finish.
                return;
            case Contracts.Enums.InputCapabilities.Release:
                IsPressed = false;
                return;
            case Contracts.Enums.InputCapabilities.Rotate:
                Turned = (Turned + (value * Views.DeviceLook.DegreesPerStep)) % 360;
                Flash(value < 0 ? "◀" : "▶");
                return;
            case Contracts.Enums.InputCapabilities.Swipe:
                Flash(value < 0 ? "◀" : "▶");
                return;
            case Contracts.Enums.InputCapabilities.LongPress:
                Flash("⏱");
                return;
            default:
                // A tap on a touch zone: flash it.
                Flash(string.Empty);
                return;
        }
    }

    private void Flash(string indicator)
    {
        IsPressed = true;
        InputIndicator = indicator;
        _flashTimer ??= new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _flashTimer.Stop();
        _flashTimer.Tick -= OnFlashEnded;
        _flashTimer.Tick += OnFlashEnded;
        _flashTimer.Start();
    }

    private void OnFlashEnded(object? sender, EventArgs e)
    {
        _flashTimer?.Stop();
        IsPressed = false;
        InputIndicator = string.Empty;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(Layer));
            }
        }
    }

    /// <summary>The other half of the selected knob or screen: a dashed line shows that they belong together.</summary>
    public bool IsLinked
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(Layer));
            }
        }
    }

    /// <summary>The selected control and its other half lie over their neighbors, so the line around them stays whole.</summary>
    public int Layer => IsSelected ? 2 : IsLinked ? 1 : 0;

    /// <summary>How far outside the control the line around the selected one is.</summary>
    internal const double RingDistance = 5;

    /// <summary>The rounding of that line: it runs along the control's own edge.</summary>
    public Avalonia.CornerRadius RingRadius => new(CornerRadius.TopLeft + RingDistance);

    /// <summary>The same for the dashed line, which takes a number.</summary>
    public double RingSize => RingRadius.TopLeft;

    /// <summary>The bar that stands for a swipe over the whole touch strip: it has no picture of its own.</summary>
    public bool IsSwipe => Views.ControlFaceView.IsSwipe(Control);

    /// <summary>What a control without a picture says on the canvas: its name, or what a swipe does.</summary>
    public string CardText => !IsSwipe ? DisplayName : AssignedBinding is { } binding ? T($"Swipe: {binding.DisplayName}") : IsUnavailable ? DisplayName : T("Swipe: pages");

    public string AssignmentLabel => AssignedBinding?.DisplayName ?? (MissingAction is { } missing ? T($"{T(missing.ActionName)} (unavailable)") : T("Drop action here"));

    /// <summary>
    /// The control's binding when its plugin isn't installed or is turned off (null otherwise): the canvas marks it
    /// and the editor offers to install the plugin or remove the action.
    /// </summary>
    public ControlBinding? UnavailableBinding
    {
        get => _unavailableBinding;
        set
        {
            if (Equals(_unavailableBinding, value))
            {
                return;
            }

            _unavailableBinding = value;
            OnPropertyChanged(nameof(UnavailableBinding));
            OnPropertyChanged(nameof(IsUnavailable));
            OnPropertyChanged(nameof(UnavailableText));
            RefreshComputedState();
        }
    }

    public bool IsUnavailable => UnavailableBinding is not null;

    /// <summary>Which action of <see cref="UnavailableBinding"/> isn't there, when it's a step; set before the binding.</summary>
    public ActionReference? UnavailableStep { get; set; }

    private ActionReference? MissingAction => UnavailableBinding is { } binding ? UnavailableStep ?? binding.Action : null;

    private string? _stoppedPlugin;

    /// <summary>The name of the control's plugin when it crashed and DeckHost stopped restarting it (null otherwise).</summary>
    public string? StoppedPlugin
    {
        get => _stoppedPlugin;
        set
        {
            if (SetProperty(ref _stoppedPlugin, value))
            {
                OnPropertyChanged(nameof(HasStoppedPlugin));
                RefreshComputedState();
            }
        }
    }

    public bool HasStoppedPlugin => StoppedPlugin is not null;

    /// <summary>Cut and waiting for a paste: the card shows faded (<see cref="CardOpacity"/>) until then.</summary>
    public bool IsCut
    {
        get => _isCut;
        set
        {
            if (_isCut != value)
            {
                _isCut = value;
                OnPropertyChanged(nameof(IsCut));
                OnPropertyChanged(nameof(CardOpacity));
            }
        }
    }

    /// <summary>The card's opacity: faded while cut.</summary>
    public double CardOpacity => IsCut ? CutOpacity : 1;

    /// <summary>How visible a cut control stays: still recognisable, clearly not normal.</summary>
    internal const double CutOpacity = 0.4;

    /// <summary>Why the control does nothing: "Needs the Discord plugin".</summary>
    public string UnavailableText => MissingAction is { } missing ? UnavailableAction.Describe(missing) : string.Empty;

    public bool HasAssignment => AssignedBinding is not null;

    public bool ShowRemoveHint => HasAssignment && ShowDetails;

    public string CapabilitySummary => $"{InputsLabel} / {OutputsLabel}";

    public string PreviewText => !string.IsNullOrWhiteSpace(AssignedBinding?.AppearanceText)
        ? AssignedBinding.AppearanceText
        : AssignedBinding is null ? DisplayName
        : AssignedBinding.IsDisplayContentOnly ? string.Empty
        : AssignedBinding.DisplayName;

    public string PreviewImageLabel => string.IsNullOrWhiteSpace(AssignedBinding?.AppearanceImagePath)
        ? string.Empty
        : System.IO.Path.GetFileName(AssignedBinding.AppearanceImagePath);

    public bool HasPreviewImage => !string.IsNullOrWhiteSpace(AssignedBinding?.AppearanceImagePath);

    public bool ShowPreviewLabel => SupportsAppearance;

    /// <summary>What a screen reader says for this control: its name and what it does.</summary>
    public string AccessibleName => AssignedBinding is null
        ? IsUnavailable ? $"{DisplayName}, {UnavailableText}" : T($"{DisplayName}, empty")
        : $"{DisplayName}, {AssignedBinding.DisplayName}{(HasStoppedPlugin ? T($", {StoppedPlugin} stopped working") : string.Empty)}";

    /// <summary>The keys that work on a control that has the keyboard focus.</summary>
    public string AccessibleHelp =>
        T("Enter to customize, Space to press") + (IsKnob ? T(", plus and minus to turn") : string.Empty)
        + T(", Delete to remove its action, arrow keys to go to the next control, with Shift to select more, Control+Space to add it to the selection, the menu key for more.");

    public string ToolTipText => AssignedBinding is null
        ? IsUnavailable ? T($"{DisplayName}: {UnavailableText}. Select it to install the plugin, or drop another action here.") : T($"{DisplayName}: drop an action here.")
        : HasStoppedPlugin ? T($"{DisplayName}: {AssignedBinding.DisplayName}. {StoppedPlugin} stopped working; select the control to restart it.")
        : T($"{DisplayName}: {AssignedBinding.DisplayName}. Double-click to press it{(IsKnob ? T(", scroll to turn it") : string.Empty)}; drag to move, Ctrl+drag to copy.");

    /// <summary>Knobs are round, keys and zones rounded rectangles (a CornerRadius, so the binding takes it).</summary>
    public Avalonia.CornerRadius CornerRadius => new(
        Views.ControlFaceView.IsRound(Control) ? Math.Min(Width, Height) / 2d
        : IsSwipe ? Height / 2d
        : Views.DeviceLook.KeyRadius(Width, Height));

    public bool IsKnob => Type == ControlType.Encoder;

    /// <summary>How far the drawing of the knob is turned, in degrees: it follows the real one.</summary>
    public double Turned
    {
        get;
        private set => SetProperty(ref field, value);
    }

    /// <summary>The LED's current color (the host reports it, effects included), for the ring around a knob; null when it is dark.</summary>
    public Color? Light
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public void SetLight(byte red, byte green, byte blue) =>
        Light = red > 0 || green > 0 || blue > 0 ? Color.FromRgb(red, green, blue) : null;

    private void RefreshComputedState()
    {
        OnPropertyChanged(nameof(HasAssignment));
        OnPropertyChanged(nameof(ShowRemoveHint));
        OnPropertyChanged(nameof(AssignmentLabel));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(CardText));
        OnPropertyChanged(nameof(PreviewImageLabel));
        OnPropertyChanged(nameof(HasPreviewImage));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(AccessibleName));
    }
}
