using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.Localization;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Core.Localization;

namespace DeckHost.UiTests;

/// <summary>
/// Another language while DeckHost runs: the window is made again, everything behind it stays. The language belongs to the
/// whole process, so nothing else runs meanwhile.
/// </summary>
[NonParallelizable]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class LanguageSwitchTests : IDisposable
{
    private const string Key = "key.0";

    public LanguageSwitchTests() => Translator.Use(null);

    public void Dispose() => Translator.Use(null);

    private static void Use(string? code)
    {
        Translator.Use(code is null ? null : Languages.Load(code, string.Empty));
        ViewTexts.Install();
    }

    /// <summary>
    /// A shown window with its keys drawn. A key says its name until its picture is there; the host makes
    /// those in the background, again for each window that is shown.
    /// </summary>
    private static async Task<MainWindow> ShowAsync(TestEditor editor)
    {
        var window = new MainWindow { DataContext = editor.Main };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        await editor.Host.WhenIdleAsync();
        Draw(window);
        return window;
    }

    private static void Draw(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
    }

    private static async Task<MainWindow> SwitchAsync(MainWindow window, TestEditor editor, string? code)
    {
        Use(code);
        window.LetGo();
        editor.Main.FollowLanguage();
        window.Close();
        return await ShowAsync(editor);
    }

    private static List<string> TextsOf(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(static text => text.IsEffectivelyVisible).Select(static text => text.Text ?? string.Empty)];

    /// <summary>The names of profiles are the user's own, also the ones DeckHost gave the first profiles: no language changes them.</summary>
    private static void NameProfiles(MainViewModel main)
    {
        foreach (var profile in main.Profiles)
        {
            profile.Name = "Profile of mine";
        }
    }

    private static async Task<TestEditor> OpenWithClockAsync(Action<MainViewModel>? prepare = null)
    {
        var editor = await TestEditor.OpenAsync();
        prepare?.Invoke(editor.Main);
        var key = editor.Main.ControlItems.First(static item => item.Id == Key);
        editor.Main.AssignActionToControl(key.Control, editor.Main.ListedActions.First(static action => action.Id == "builtin.clock").Action);
        editor.Main.SelectedControl = key;
        return editor;
    }

    [TestCase("de")]
    [TestCase("nl")]
    [TestCase(null)]
    [AvaloniaTest]
    public async Task FollowLanguage_WindowMadeAgain_SaysWhatOneStartedInThatLanguageSays(string? code)
    {
        // Arrange: the same deck, opened in the language from the start
        Use(code);
        await using var fresh = await OpenWithClockAsync(NameProfiles);
        var freshWindow = await ShowAsync(fresh);
        var expected = TextsOf(freshWindow);
        freshWindow.Close();
        Use("fr");
        await using var editor = await OpenWithClockAsync(NameProfiles);
        var window = await ShowAsync(editor);

        // Act
        window = await SwitchAsync(window, editor, code);

        // Assert: apart from the status line, which says what was done last
        var texts = TextsOf(window);
        window.Close();
        Assert.That(texts.Except([editor.Main.StatusMessage]), Is.EquivalentTo(expected.Except([fresh.Main.StatusMessage])));
    }

    [AvaloniaTest]
    public async Task FollowLanguage_WithAnEditedDeck_KeepsTheSelectionTheKeyAndUndo()
    {
        // Arrange
        await using var editor = await OpenWithClockAsync();
        var window = await ShowAsync(editor);

        // Act
        window = await SwitchAsync(window, editor, "de");

        // Assert
        var selected = editor.Main.SelectedControl;
        var canUndo = editor.Main.CanUndo;
        window.Close();
        Assert.Multiple(() =>
        {
            Assert.That(selected?.Id, Is.EqualTo(Key));
            Assert.That(selected?.AssignedBinding, Is.Not.Null);
            Assert.That(canUndo, Is.True);
        });
    }

    [AvaloniaTest]
    public async Task LetGo_TheOldWindow_NoLongerFollowsTheEditor()
    {
        // Arrange
        await using var editor = await OpenWithClockAsync();
        var window = await ShowAsync(editor);

        // Act
        window.LetGo();

        // Assert
        Assert.That(window.DataContext, Is.Null);
        Assert.That(TextsOf(window), Has.None.EqualTo(editor.Main.SelectedControl!.DisplayName));
        window.Close();
    }

    [AvaloniaTest]
    public void PerLanguage_AnotherLanguage_IsMadeAgainOnce()
    {
        // Arrange
        Use(null);
        var english = StarterLayouts.WorkStarter.Name;

        // Act
        Use("de");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(StarterLayouts.WorkStarter.Name, Is.Not.EqualTo(english));
            Assert.That(StarterLayouts.WorkStarter, Is.SameAs(StarterLayouts.WorkStarter));
        });
    }
}
