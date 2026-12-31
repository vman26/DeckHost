using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using DeckHost.App.Platform;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>DeckHost's own header as the window's title bar.</summary>
public sealed class WindowTitleBarTests
{
    [Test]
    public void RoomFor_WindowsAndLinux_IsTheButtonsOnTheRight()
    {
        // Act
        var room = WindowTitleBar.RoomFor(isMac: false, buttons: 3);

        // Assert
        Assert.That(room, Is.EqualTo((0d, 3 * WindowTitleBar.ButtonWidth)));
    }

    [Test]
    public void RoomFor_MacOS_IsTheSystemsButtonsOnTheLeft()
    {
        // Act
        var room = WindowTitleBar.RoomFor(isMac: true, buttons: 3);

        // Assert
        Assert.That(room, Is.EqualTo((WindowTitleBar.MacButtonsWidth, 0d)));
    }

    [AvaloniaTest]
    public void Merge_WhatIsInTheHeader_StaysClickable()
    {
        // Arrange
        var button = new Button();
        var header = new Border { Child = button };

        // Act
        WindowTitleBar.Merge(new Window { Content = header }, header, button);

        // Assert
        Assert.That(WindowDecorationProperties.GetElementRole(button), Is.EqualTo(WindowDecorationsElementRole.User));
    }

    [AvaloniaTest]
    public void Follow_SystemTitleBarChosen_LeavesTheSystemsBar()
    {
        // Arrange
        var header = new Border();
        var window = new Window { Content = header };
        var titleBar = WindowTitleBar.Merge(window, header);

        // Act
        titleBar.Follow(new AppSettingsData { SystemTitleBar = true });

        // Assert
        Assert.That(window.ExtendClientAreaToDecorationsHint, Is.False);
    }

    [AvaloniaTest]
    public void MainWindow_EveryButtonInTheHeader_StaysClickable()
    {
        // Arrange
        var window = new MainWindow();

        // Act
        var tools = window.FindControl<StackPanel>("HeaderTools")!.Children;

        // Assert
        Assert.That(tools.Select(WindowDecorationProperties.GetElementRole), Is.All.EqualTo(WindowDecorationsElementRole.User));
    }

    [AvaloniaTest]
    public void ColorField_NotOpened_HasNoPickerYet()
    {
        // Arrange
        var field = new ColorField { Hex = "#2F5FE0" };

        // Act
        var flyout = (Flyout)field.FindControl<Button>("SwatchButton")!.Flyout!;

        // Assert
        Assert.That(flyout.Content, Is.Null);
    }
}
