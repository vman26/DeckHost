using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.NUnit;
using DeckHost.App.Localization;
using DeckHost.Core.Localization;

namespace DeckHost.UiTests;

/// <summary>
/// Which texts of the views get translated. The language belongs to the whole process, so it holds only this
/// class's made-up texts and nothing else runs meanwhile.
/// </summary>
[NonParallelizable]
public sealed class ViewTextsTests : IDisposable
{
    private const string English = "zz-check-now";
    private const string German = "zz-jetzt-prüfen";
    private const string Again = "zz-noch-einmal";

    private readonly IDisposable _watch;

    public ViewTextsTests()
    {
        Translator.Use(new Translation("de", PoFile.Parse($"msgid \"{English}\"\nmsgstr \"{German}\"\n\nmsgid \"{German}\"\nmsgstr \"{Again}\"\n")));
        _watch = TextBlock.TextProperty.Changed.Subscribe(new Watch());
    }

    public void Dispose()
    {
        _watch.Dispose();
        Translator.Use(null);
    }

    [AvaloniaTest]
    public void Translate_TextWrittenInTheView_ShowsItsTranslationOnce()
    {
        // Act
        var text = new TextBlock { Text = English };

        // Assert
        Assert.That(text.Text, Is.EqualTo(German));
    }

    [AvaloniaTest]
    public void Translate_BoundText_StaysAsTheUserTypedIt()
    {
        // Arrange
        var text = new TextBlock { DataContext = English };

        // Act
        text.Bind(TextBlock.TextProperty, new Binding("."));

        // Assert
        Assert.That(text.Text, Is.EqualTo(English));
    }

    private sealed class Watch : IObserver<Avalonia.AvaloniaPropertyChangedEventArgs>
    {
        public void OnNext(Avalonia.AvaloniaPropertyChangedEventArgs value) => ViewTexts.Translate(value);

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}
