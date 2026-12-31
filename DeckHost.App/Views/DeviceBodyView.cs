using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Linq;

namespace DeckHost.App.Views;

/// <summary>
/// The device behind the controls on the editor canvas: its body and, in the profile's background
/// color, the screens the controls sit on (<see cref="DeviceGeometry"/> and <see cref="DeviceLook"/>,
/// as in the device simulator). The controls are drawn on top.
/// </summary>
public sealed class DeviceBodyView : Control
{
    public static readonly StyledProperty<DeviceGeometry?> GeometryProperty =
        AvaloniaProperty.Register<DeviceBodyView, DeviceGeometry?>(nameof(Geometry));

    public static readonly StyledProperty<IBrush?> ScreenProperty =
        AvaloniaProperty.Register<DeviceBodyView, IBrush?>(nameof(Screen));

    static DeviceBodyView() => AffectsRender<DeviceBodyView>(GeometryProperty, ScreenProperty);

    public DeviceGeometry? Geometry
    {
        get => GetValue(GeometryProperty);
        set => SetValue(GeometryProperty, value);
    }

    /// <summary>The screens' color: the profile's background.</summary>
    public IBrush? Screen
    {
        get => GetValue(ScreenProperty);
        set => SetValue(ScreenProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Geometry is not { Width: > 0 } geometry)
        {
            return;
        }

        DeviceLook.DrawBody(context, ToRect(geometry.Body));
        DeviceLook.DrawScreens(context, geometry.Glass.Select(ToRect), geometry.Displays.Select(ToRect), Screen);
    }

    private static Rect ToRect(Contracts.Models.Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
}
