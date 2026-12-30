using Avalonia.Controls;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The page of a plugin in Discover: what it is, where it runs, and its README before you install it.</summary>
public partial class StorePluginView : UserControl, IHasHeading
{
    public StorePluginView()
    {
        InitializeComponent();
    }

    /// <param name="manager">For the line that says how the installation goes.</param>
    public StorePluginView(PluginManagerViewModel manager)
        : this()
    {
        Status.DataContext = manager;
    }
}
