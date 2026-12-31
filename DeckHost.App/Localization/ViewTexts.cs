using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using DeckHost.App.Views;
using DeckHost.Core.Localization;

namespace DeckHost.App.Localization;

/// <summary>
/// Translates the texts written in the views. A view keeps its plain English (<c>Content="Check now"</c>); when a
/// control gets such a text, its translation takes the place. A bound text comes from a view model, which
/// translates its own (<see cref="Translator.T(string?)"/>), and a name the user typed is never looked up.
/// </summary>
public static class ViewTexts
{
    /// <summary>The properties whose literal texts are translated: the extraction (<c>TranslationTests</c>) reads the same names.</summary>
    internal static readonly AvaloniaProperty[] Properties =
    [
        TextBlock.TextProperty,
        Run.TextProperty,
        ContentControl.ContentProperty,
        HeaderedContentControl.HeaderProperty,
        HeaderedItemsControl.HeaderProperty,
        HeaderedSelectingItemsControl.HeaderProperty,
        ToolTip.TipProperty,
        TextBox.PlaceholderTextProperty,
        ComboBox.PlaceholderTextProperty,
        AutoCompleteBox.PlaceholderTextProperty,
        NumericUpDown.PlaceholderTextProperty,
        ToggleSwitch.OnContentProperty,
        ToggleSwitch.OffContentProperty,
        AutomationProperties.NameProperty,
        AutomationProperties.HelpTextProperty,
        Window.TitleProperty,
        ColorField.PlaceholderProperty,
        VariableNameBox.WatermarkProperty,
    ];

    private static bool _installed;

    /// <summary>Starts translating; nothing is installed for English, so call it again when another language is picked.</summary>
    public static void Install()
    {
        if (_installed || Translator.Current is null)
        {
            return;
        }

        _installed = true;
        foreach (var property in Properties)
        {
            property.Changed.Subscribe(new Observer());
        }
    }

    internal static void Translate(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Priority == BindingPriority.LocalValue && change.NewValue is string text &&
            BindingOperations.GetBindingExpressionBase(change.Sender, change.Property) is null &&
            Translator.T(text) is var translated && !ReferenceEquals(translated, text) && translated != text)
        {
            change.Sender.SetCurrentValue(change.Property, translated);
        }
    }

    private sealed class Observer : System.IObserver<AvaloniaPropertyChangedEventArgs>
    {
        public void OnNext(AvaloniaPropertyChangedEventArgs value) => Translate(value);

        public void OnCompleted()
        {
        }

        public void OnError(System.Exception error)
        {
        }
    }
}
