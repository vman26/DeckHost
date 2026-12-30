using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using System;

namespace DeckHost.App.Simulator;

/// <summary>The application for <c>DeckHost --simulator [model]</c>: one simulator window, its own process.</summary>
public sealed class SimulatorApp : Application
{
    /// <summary>The model to start as (<c>{pluginId}/{deviceId}</c>), else the last one used.</summary>
    internal static string? StartModel { get; set; }

    public override void Initialize()
    {
        Localization.ViewTexts.Install();
        Styles.Add(new FluentTheme());
        foreach (var theme in new[] { "Colors", "TitleBar" })
        {
            var source = new Uri($"avares://DeckHost.App/Themes/{theme}.axaml");
            Resources.MergedDictionaries.Add(new ResourceInclude(source) { Source = source });
        }

        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new SimulatorWindow(new SimulatorViewModel(StartModel));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
