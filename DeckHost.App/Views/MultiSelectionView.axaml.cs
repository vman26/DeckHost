using Avalonia.Controls;

namespace DeckHost.App.Views;

/// <summary>The editor below the device while several controls are selected (<see cref="ViewModels.MultiSelectionViewModel"/>).</summary>
public partial class MultiSelectionView : UserControl
{
    /// <summary>Below this width the cards go in one column.</summary>
    private const double TwoColumnWidth = 820;

    private bool? _twoColumns;

    public MultiSelectionView()
    {
        InitializeComponent();
        Columns.SizeChanged += (_, e) => Arrange(e.NewSize.Width >= TwoColumnWidth);
    }

    private void Arrange(bool two)
    {
        if (_twoColumns == two)
        {
            return;
        }

        _twoColumns = two;
        Columns.ColumnDefinitions = new ColumnDefinitions(two ? "*,*" : "*");
        Columns.RowDefinitions = new RowDefinitions(two ? "Auto" : "Auto,Auto");
        Grid.SetColumn(BackgroundCard, two ? 1 : 0);
        Grid.SetRow(BackgroundCard, two ? 0 : 1);
        BackgroundCard.Margin = two ? default : new Avalonia.Thickness(0, 14, 0, 0);
    }
}
