using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Styling;
using DeckHost.App.Platform;

namespace DeckHost.App.Views;

/// <summary>
/// Makes a window's own header its title bar, so there is no system bar in another color above it: the header moves the
/// window, and minimize, maximize and close are in it. On Windows and Linux the buttons are drawn in DeckHost's look
/// (<c>Themes/TitleBar.axaml</c>) and snapping keeps working; macOS keeps its own buttons, on the left. The user can keep the
/// system's bar (<see cref="AppSettingsData.SystemTitleBar"/>).
/// </summary>
internal sealed class WindowTitleBar
{
    /// <summary>The width of one button in <c>Themes/TitleBar.axaml</c>.</summary>
    internal const double ButtonWidth = 46;

    /// <summary>The room macOS needs for its three buttons.</summary>
    internal const double MacButtonsWidth = 72;

    /// <summary>How far the pointer goes before the window follows it.</summary>
    private const double DragDistance = 4;

    private readonly Window _window;
    private readonly Border _header;
    private readonly Thickness _padding;

    /// <summary>The press on the header that moves the window once the pointer moves.</summary>
    private PointerPressedEventArgs? _pressed;

    private bool _wanted;

    private WindowTitleBar(Window window, Border header)
    {
        _window = window;
        _header = header;
        _padding = header.Padding;
        if (OperatingSystem.IsLinux())
        {
            // There a title bar's press goes to the window manager at once, which then takes the second click of a double click.
            KeepClickable(header);
            header.PointerPressed += Header_OnPointerPressed;
            header.PointerMoved += Header_OnPointerMoved;
            header.PointerReleased += (_, _) => _pressed = null;
        }
        else
        {
            WindowDecorationProperties.SetElementRole(header, WindowDecorationsElementRole.TitleBar);
        }

        header.SizeChanged += (_, _) => FollowHeader();
        window.PropertyChanged += (_, change) =>
        {
            if (change.Property == Window.IsExtendedIntoWindowDecorationsProperty || change.Property == Window.WindowDecorationMarginProperty ||
                change.Property == Window.WindowStateProperty)
            {
                MakeRoom();
            }
            else if (change.Property == TopLevel.ActualTransparencyLevelProperty)
            {
                Extend();
            }
        };
        if (OperatingSystem.IsLinux() && window.TryFindResource("FramedWindow", out var theme) && theme is ControlTheme framed)
        {
            window.Theme = framed;
        }

        if (OperatingSystem.IsLinux())
        {
            window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        }

        Follow(AppSettings.Load());
    }

    /// <summary>Makes <paramref name="header"/>, the bar at the top of <paramref name="window"/>, its title bar.</summary>
    /// <param name="interactive">What in the header is clicked instead of moving the window.</param>
    public static WindowTitleBar Merge(Window window, Border header, params ReadOnlySpan<Control> interactive)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(header);
        foreach (var control in interactive)
        {
            KeepClickable(control);
        }

        return new WindowTitleBar(window, header);
    }

    /// <summary>For what is in the header, or drawn over it, that is clicked instead of moving the window.</summary>
    public static void KeepClickable(Control control) => WindowDecorationProperties.SetElementRole(control, WindowDecorationsElementRole.User);

    /// <summary>Takes over the user's choice between this and the system's bar.</summary>
    public void Follow(AppSettingsData settings)
    {
        _wanted = !settings.SystemTitleBar;
        Extend();
    }

    /// <summary>A Linux desktop without a compositor can't show the shadow DeckHost draws (it would be a black edge): the system's bar stays there.</summary>
    private void Extend() => _window.ExtendClientAreaToDecorationsHint =
        _wanted && (!OperatingSystem.IsLinux() || _window.ActualTransparencyLevel == WindowTransparencyLevel.Transparent);

    /// <summary>The room for the buttons at the left and right of the header.</summary>
    internal static (double Left, double Right) RoomFor(bool isMac, int buttons) => isMac ? (MacButtonsWidth, 0) : (0, buttons * ButtonWidth);

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_window.IsExtendedIntoWindowDecorations || !e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pressed = null;
        if (e.ClickCount == 2 && _window.CanMaximize)
        {
            _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            _pressed = e;
        }
    }

    private void Header_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is { } pressed && Point.Distance(e.GetPosition(_window), pressed.GetPosition(_window)) >= DragDistance)
        {
            _pressed = null;
            _window.BeginMoveDrag(pressed);
        }
    }

    /// <summary>The buttons are as high as the header, which grows with an update's progress.</summary>
    private void FollowHeader()
    {
        var height = Math.Round(_header.Bounds.Height);
        if (height > 0 && Math.Abs(_window.ExtendClientAreaTitleBarHeightHint - height) >= 1)
        {
            _window.ExtendClientAreaTitleBarHeightHint = height;
        }
    }

    private void MakeRoom()
    {
        var merged = _window.IsExtendedIntoWindowDecorations && _window.WindowState != WindowState.FullScreen;
        var buttons = 1 + (_window.CanMinimize ? 1 : 0) + (_window.CanMaximize && _window.CanResize ? 1 : 0);
        var (left, right) = merged ? RoomFor(OperatingSystem.IsMacOS(), buttons) : default;
        _header.Padding = new Thickness(_padding.Left + left, _padding.Top, _padding.Right + right, _padding.Bottom);

        // Linux: DeckHost draws the border and shadow too, around the content. The top includes the header, so its frame is what the sides have.
        var margin = _window.WindowDecorationMargin;
        _window.Padding = merged ? new Thickness(margin.Left, margin.Left, margin.Right, margin.Bottom) : default;
    }
}
