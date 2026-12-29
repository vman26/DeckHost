using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Models;

namespace DeckHost.UiTests;

/// <summary>The app picker of App Volume.</summary>
[NonParallelizable]
public sealed class AudioAppPickerTests : IDisposable
{
    private const string App = "Spotify";

    private readonly Func<IReadOnlyList<string>> _source = AudioAppSettingField.Source;

    public void Dispose() => AudioAppSettingField.Source = _source;

    [AvaloniaTest]
    public async Task Suggestions_TheAppsAreListed_ReachTheOpenPicker()
    {
        // Arrange
        AudioAppSettingField.Source = static () => [App];
        var field = new AudioAppSettingField(new ActionSettingDefinition("app", "App", ActionSettingKind.AudioApp), string.Empty);
        var picker = new VariableNameBox { [!VariableNameBox.ItemsProperty] = new Avalonia.Data.Binding(nameof(field.Suggestions)), DataContext = field };
        var window = new Window { Content = picker };
        window.Show();

        // Act
        await field.Loaded;
        Dispatcher.UIThread.RunJobs();

        // Assert
        var box = picker.GetVisualDescendants().OfType<AutoCompleteBox>().Single();
        Assert.That(box.ItemsSource, Is.EqualTo(new[] { App }));
        window.Close();
    }

    [AvaloniaTest]
    public void CustomizeTemplates_AnAppSetting_UseThePicker()
    {
        // Arrange
        AudioAppSettingField.Source = static () => [App];
        var field = new AudioAppSettingField(new ActionSettingDefinition("app", "App", ActionSettingKind.AudioApp), App);
        var window = new Window { Content = field };
        window.DataTemplates.AddRange(new ControlCustomizationView().DataTemplates);

        // Act
        window.Show();
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.That(window.GetVisualDescendants().OfType<VariableNameBox>().Single().Text, Is.EqualTo(App));
        window.Close();
    }
}
