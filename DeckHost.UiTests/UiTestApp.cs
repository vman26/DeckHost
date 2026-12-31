using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using DeckHost.UiTests;

[assembly: AvaloniaTestApplication(typeof(UiTestAppBuilder))]

namespace DeckHost.UiTests;

/// <summary>The application the headless tests run in: DeckHost's colors and the Fluent theme, without DeckHost's start-up.</summary>
public sealed class UiTestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://DeckHost.App/")) { Source = new Uri("avares://DeckHost.App/Themes/Colors.axaml") });
        Styles.Add(new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#2F5FE0"), RegionColor = Color.Parse("#131417") },
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse("#2F5FE0"), RegionColor = Color.Parse("#ECECEF") },
            },
        });
        Styles.Add(new StyleInclude(new Uri("avares://DeckHost.App/")) { Source = new Uri("avares://DeckHost.App/Themes/Look.axaml") });
    }
}

public static class UiTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<UiTestApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
