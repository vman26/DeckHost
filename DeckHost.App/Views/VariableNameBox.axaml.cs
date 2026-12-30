using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;

namespace DeckHost.App.Views;

/// <summary>
/// A box for a name (a variable, an app): type any, or open the list of the ones DeckHost knows. Shared by the workflow editor,
/// the Customize and Device Settings pages (a <see cref="ViewModels.SuggestionSettingField"/>) and the Background Studio.
/// </summary>
public partial class VariableNameBox : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<VariableNameBox, string?>(nameof(Text), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IEnumerable<string>?> ItemsProperty =
        AvaloniaProperty.Register<VariableNameBox, IEnumerable<string>?>(nameof(Items));

    public static readonly StyledProperty<string?> WatermarkProperty =
        AvaloniaProperty.Register<VariableNameBox, string?>(nameof(Watermark));

    public static readonly StyledProperty<string?> PickToolTipProperty =
        AvaloniaProperty.Register<VariableNameBox, string?>(nameof(PickToolTip));

    public static readonly StyledProperty<Func<string, string>?> GroupOfProperty =
        AvaloniaProperty.Register<VariableNameBox, Func<string, string>?>(nameof(GroupOf));

    public VariableNameBox()
    {
        InitializeComponent();
        SetCurrentValue(PickToolTipProperty, T("Pick one of the variables DeckHost knows (or type a new name)"));
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public IEnumerable<string>? Items
    {
        get => GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public string? Watermark
    {
        get => GetValue(WatermarkProperty);
        set => SetValue(WatermarkProperty, value);
    }

    /// <summary>The tooltip of the ▾ button.</summary>
    public string? PickToolTip
    {
        get => GetValue(PickToolTipProperty);
        set => SetValue(PickToolTipProperty, value);
    }

    /// <summary>The heading each item is listed under; the items of one heading follow each other.</summary>
    public Func<string, string>? GroupOf
    {
        get => GetValue(GroupOfProperty);
        set => SetValue(GroupOfProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GroupOfProperty)
        {
            Box.ItemTemplate = GroupOf is { } groupOf ? new FuncDataTemplate<string>((item, _) => item is null ? null : Row(item, groupOf)) : null;
        }
    }

    /// <summary>An item, with the heading above the first one of its group that the typed text leaves.</summary>
    private StackPanel Row(string item, Func<string, string> groupOf)
    {
        var group = groupOf(item);
        var heading = new TextBlock { Text = group, Classes = { "hint" }, IsHitTestVisible = false, Margin = new Thickness(0, 0, 0, 4) };
        heading.Bind(IsVisibleProperty, Box.GetObservable(AutoCompleteBox.SearchTextProperty).Select(typed =>
            Items?.FirstOrDefault(other => groupOf(other) == group && other.Contains(typed ?? string.Empty, StringComparison.Ordinal)) == item).ToBinding());
        var title = Core.State.VariableCatalog.TitleOf(item);
        return new StackPanel { Children = { heading, new TextBlock { Text = title is null ? item : $"{title} ({item})" } } };
    }

    private void Box_OnGotFocus(object? sender, RoutedEventArgs e) => Box.IsDropDownOpen = true;

    private void List_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Box.IsDropDownOpen)
        {
            Box.IsDropDownOpen = false;
            return;
        }

        Box.Focus();
        Box.IsDropDownOpen = true;
    }
}
