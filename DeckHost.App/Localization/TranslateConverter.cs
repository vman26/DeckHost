using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace DeckHost.App.Localization;

/// <summary>Shows a text the code also uses as a value (a filter's "All sources") in the user's language.</summary>
public sealed class TranslateConverter : IValueConverter
{
    public static TranslateConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? T(text) : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
