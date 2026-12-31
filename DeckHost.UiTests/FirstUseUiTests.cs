using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>The main window's first-use helpers: the first close to the tray.</summary>
public sealed class FirstUseUiTests
{
    [AvaloniaTest]
    public void AskTrayNotice_Escape_KeepsRunningAndHidesTheNotice()
    {
        // Arrange
        var window = new MainWindow();
        window.Show();
        bool? keepRunning = null;
        window.AskTrayNotice(answer => keepRunning = answer);
        var notice = window.FindControl<Control>("TrayNotice")!;

        // Act
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        // Assert
        Assert.That((keepRunning, notice.IsVisible), Is.EqualTo(((bool?)true, false)));
        window.Close();
    }
}
