using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LayoutRect = DeckHost.Contracts.Models.Rect;
using Rect = Avalonia.Rect;

namespace DeckHost.App.Simulator;

/// <summary>
/// Draws the simulated device from its description (every control where the device plugin puts it,
/// with the images and lights DeckHost sends) and turns the mouse into the device's input:
/// click = press and release, wheel = turn a knob or switch, drag across a swipe surface = swipe.
/// </summary>
public sealed class SimulatorSurface : Control
{
    private const double SwipeDistance = 24;

    private static readonly IBrush Label = new SolidColorBrush(Color.Parse("#8A93A6"));
    private static readonly IBrush PressedOverlay = new SolidColorBrush(Colors.White, 0.18);
    private static readonly Typeface Font = new(FontFamily.Default);

    private readonly SimulatorViewModel _viewModel;
    private readonly Dictionary<string, double> _knobAngles = new(StringComparer.Ordinal);
    private PhysicalControl? _pressed;
    private Point _pressPoint;

    public SimulatorSurface(SimulatorViewModel viewModel)
    {
        _viewModel = viewModel;
        _viewModel.Changed += (_, _) => InvalidateVisual();
        ClipToBounds = true;
        Focusable = true;
    }

    // ---------------------------------------------------------------- layout

    /// <summary>Where things go on screen: <see cref="Views.DeviceGeometry"/> (shared with the editor), scaled to fit.</summary>
    private sealed record Geometry(double Scale, Point Offset, Views.DeviceGeometry Device)
    {
        public Rect Body => ToScreen(Device.Body);

        public Rect ToScreen(LayoutRect rect) =>
            new((rect.X * Scale) + Offset.X, (rect.Y * Scale) + Offset.Y, rect.Width * Scale, rect.Height * Scale);

        public Rect Place(PhysicalControl control) => ToScreen(Device.Place(control));
    }

    private Geometry? Layout()
    {
        if (_viewModel.Device is not { Controls.Count: > 0 } device)
        {
            return null;
        }

        var shape = Views.DeviceGeometry.Of(device);
        var scale = Math.Max(0.1, Math.Min((Bounds.Width - 32) / shape.Width, (Bounds.Height - 32) / shape.Height));
        var offset = new Point((Bounds.Width - (shape.Width * scale)) / 2, (Bounds.Height - (shape.Height * scale)) / 2);
        return new Geometry(scale, offset, shape);
    }

    private PhysicalControl? HitTest(Point point) =>
        Layout() is { } geometry
            ? _viewModel.Device?.Controls.LastOrDefault(control => geometry.Place(control).Inflate(4).Contains(point))
            : null;

    // ---------------------------------------------------------------- drawing

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_viewModel.Device is not { } device)
        {
            var text = Text(_viewModel.Status, 14, Label);
            context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Bounds.Height - text.Height) / 2));
            return;
        }

        if (Layout() is not { } geometry)
        {
            return;
        }

        // Side controls first: the body covers their inner part, so they stick out of its edge.
        foreach (var control in device.Controls.Where(static control => !Views.DeviceGeometry.IsFront(control)))
        {
            DrawFace(context, control, geometry.Place(control));
        }

        Views.DeviceLook.DrawBody(context, geometry.Body, geometry.Scale);

        // The screens behind the keys, in the color DeckHost sets (its backdrop).
        var backdrop = new SolidColorBrush(_viewModel.Backdrop);
        Views.DeviceLook.DrawScreens(context, geometry.Device.Glass.Select(geometry.ToScreen), geometry.Device.Displays.Select(geometry.ToScreen), backdrop, geometry.Scale);

        var dim = new SolidColorBrush(Colors.Black, 1 - (Math.Clamp(_viewModel.Brightness, 0, 100) / 100.0));
        foreach (var control in device.Controls)
        {
            var rect = geometry.Place(control);
            if (!Views.DeviceGeometry.IsFront(control))
            {
                // Drawn before the body; only the press shows on top.
                if (ReferenceEquals(control, _pressed))
                {
                    context.DrawRectangle(PressedOverlay, null, rect, 6, 6);
                }

                continue;
            }

            if (control.HasImageOutput)
            {
                DrawScreen(context, control, rect, dim);
            }
            else
            {
                DrawFace(context, control, rect);
                if (control.Type != ControlType.Encoder)
                {
                    DrawName(context, control, rect);
                }
            }

            if (ReferenceEquals(control, _pressed))
            {
                var radius = Views.ControlFaceView.IsRound(control) ? Math.Min(rect.Width, rect.Height) / 2 : Views.DeviceLook.KeyRadius(rect.Width, rect.Height);
                context.DrawRectangle(PressedOverlay, null, rect, radius, radius);
            }
        }
    }

    private void DrawScreen(DrawingContext context, PhysicalControl control, Rect rect, IBrush dim)
    {
        var radius = Views.DeviceLook.KeyRadius(rect.Width, rect.Height);
        if (_viewModel.Images.TryGetValue(control.Id, out var image))
        {
            using (context.PushClip(new RoundedRect(rect, radius)))
            {
                context.DrawImage(image, new Rect(image.Size), rect);
            }
        }
        else
        {
            context.DrawRectangle(Views.DeviceLook.EmptyKey, null, rect, radius, radius);
            var name = Text(control.DisplayName, Math.Max(9, rect.Height * 0.12), Label);
            context.DrawText(name, new Point(rect.X + ((rect.Width - name.Width) / 2), rect.Y + ((rect.Height - name.Height) / 2)));
        }

        context.DrawRectangle(dim, null, rect, radius, radius);
        context.DrawRectangle(null, new Pen(Views.DeviceLook.KeyRim, 1), rect.Deflate(0.5), radius, radius);
    }

    private void DrawFace(DrawingContext context, PhysicalControl control, Rect rect)
    {
        var light = control.HasLight && _viewModel.Lights.TryGetValue(control.Id, out var color) && color != Colors.Black ? color : (Color?)null;
        Views.ControlFaceView.Draw(context, control, rect, light, _knobAngles.GetValueOrDefault(control.Id));
    }

    private static void DrawName(DrawingContext context, PhysicalControl control, Rect rect)
    {
        var caption = Views.ControlFaceView.IsSwipe(control) ? T("◀  swipe  ▶") : control.DisplayName;
        var text = Text(caption, Math.Max(9, Math.Min(14, rect.Height * 0.35)), Label);
        context.DrawText(text, new Point(rect.X + ((rect.Width - text.Width) / 2), rect.Y + ((rect.Height - text.Height) / 2)));
    }

    private static FormattedText Text(string text, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, size, brush);

    // ---------------------------------------------------------------- input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || HitTest(e.GetPosition(this)) is not { } control)
        {
            return;
        }

        _pressed = control;
        _pressPoint = e.GetPosition(this);
        e.Pointer.Capture(this);
        if (control.Inputs.HasFlag(InputCapabilities.Press))
        {
            _viewModel.SendInput(control.Id, InputCapabilities.Press, 1);
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is not { } control)
        {
            return;
        }

        _pressed = null;
        e.Pointer.Capture(null);
        var distance = e.GetPosition(this).X - _pressPoint.X;
        if (control.Inputs.HasFlag(InputCapabilities.Swipe) && Math.Abs(distance) >= SwipeDistance)
        {
            _viewModel.SendInput(control.Id, InputCapabilities.Swipe, distance < 0 ? -1 : 1);
        }

        if (control.Inputs.HasFlag(InputCapabilities.Release))
        {
            _viewModel.SendInput(control.Id, InputCapabilities.Release, 0);
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (HitTest(e.GetPosition(this)) is not { } control || !control.Inputs.HasFlag(InputCapabilities.Rotate))
        {
            return;
        }

        var steps = e.Delta.Y > 0 ? 1 : e.Delta.Y < 0 ? -1 : 0;
        if (steps == 0)
        {
            return;
        }

        // Wheel up turns clockwise (right), like the scroll wheel of most knob simulators.
        _viewModel.SendInput(control.Id, InputCapabilities.Rotate, steps);
        _knobAngles[control.Id] = control.Shape == ControlShape.Round || control.Side != DeviceSide.Front
            ? (_knobAngles.GetValueOrDefault(control.Id) + (steps * 15)) % 360
            : steps * 15;
        InvalidateVisual();
        e.Handled = true;
    }

    /// <summary>The control under a point in this surface (for tests and tooltips).</summary>
    internal PhysicalControl? ControlAt(Point point) => HitTest(point);

    /// <summary>Where a control is drawn (for tests).</summary>
    internal Rect ScreenBounds(PhysicalControl control) => Layout()?.Place(control) ?? default;
}
