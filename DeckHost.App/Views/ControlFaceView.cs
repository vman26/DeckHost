using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using Rect = Avalonia.Rect;

namespace DeckHost.App.Views;

/// <summary>What one control of a device looks like without a picture (<see cref="DeviceLook"/>): a knob, a button, a wheel, or a key's dark glass.</summary>
public sealed class ControlFaceView : Control
{
    public static readonly StyledProperty<PhysicalControl?> ShownProperty =
        AvaloniaProperty.Register<ControlFaceView, PhysicalControl?>(nameof(Shown));

    public static readonly StyledProperty<Color?> LightProperty =
        AvaloniaProperty.Register<ControlFaceView, Color?>(nameof(Light));

    public static readonly StyledProperty<double> TurnedProperty =
        AvaloniaProperty.Register<ControlFaceView, double>(nameof(Turned));

    static ControlFaceView() => AffectsRender<ControlFaceView>(ShownProperty, LightProperty, TurnedProperty);

    public PhysicalControl? Shown
    {
        get => GetValue(ShownProperty);
        set => SetValue(ShownProperty, value);
    }

    /// <summary>The color of its light, null when it is off.</summary>
    public Color? Light
    {
        get => GetValue(LightProperty);
        set => SetValue(LightProperty, value);
    }

    /// <summary>How far a knob or wheel was turned, in degrees.</summary>
    public double Turned
    {
        get => GetValue(TurnedProperty);
        set => SetValue(TurnedProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Shown is { } control && Bounds is { Width: > 0, Height: > 0 })
        {
            Draw(context, control, new Rect(Bounds.Size), Light, Turned);
        }
    }

    internal static bool IsSwipe(PhysicalControl control) =>
        control.Inputs.HasFlag(InputCapabilities.Swipe) && !control.Inputs.HasFlag(InputCapabilities.Press) && control.Outputs == OutputCapabilities.None;

    internal static bool IsRound(PhysicalControl control) => control.Shape == ControlShape.Round;

    internal static void Draw(DrawingContext context, PhysicalControl control, Rect rect, Color? light, double turned)
    {
        if (!DeviceGeometry.IsFront(control))
        {
            DeviceLook.DrawWheel(context, rect, light, turned);
        }
        else if (control.HasImageOutput)
        {
            var radius = DeviceLook.KeyRadius(rect.Width, rect.Height);
            context.DrawRectangle(DeviceLook.EmptyKey, null, rect, radius, radius);
        }
        else if (IsSwipe(control))
        {
            DeviceLook.DrawSwipe(context, rect);
        }
        else if (control.Type != ControlType.Encoder)
        {
            DeviceLook.DrawButton(context, rect, IsRound(control), light);
        }
        else if (IsRound(control))
        {
            DeviceLook.DrawKnob(context, rect, control.HasLight, light, turned);
        }
        else
        {
            DeviceLook.DrawSwitch(context, rect, light, turned);
        }
    }
}
