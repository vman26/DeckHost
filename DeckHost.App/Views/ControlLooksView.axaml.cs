using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The tab "How it looks" of <see cref="ControlCustomizationView"/>. A view of its own, so selecting a control only makes it when the tab is shown.</summary>
public partial class ControlLooksView : UserControl
{
    public ControlLooksView() => InitializeComponent();

    private async void ChooseIcon_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ControlCustomizationViewModel viewModel ||
            CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService(typeof(DeckHost.Core.Icons.IconLibrary)) is not DeckHost.Core.Icons.IconLibrary library)
        {
            return;
        }

        var iconify = CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService(typeof(DeckHost.Core.Icons.IconifyClient)) as DeckHost.Core.Icons.IconifyClient;
        var picker = new IconPickerWindow { DataContext = new IconPickerViewModel(library, iconify) };
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        if (await picker.ShowDialog<IconChoice?>(owner) is { } choice)
        {
            if (choice.AsPicture)
            {
                viewModel.ImagePath = choice.Path;
            }
            else
            {
                viewModel.IconPath = choice.Path;
            }
        }
    }

    private async void BrowseImage_OnClick(object? sender, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select control image"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (DataContext is ControlCustomizationViewModel vm && files.Count > 0)
        {
            vm.ImagePath = files[0].TryGetLocalPath() ?? files[0].Name;
        }
    }

    private void FontBox_OnGotFocus(object? sender, RoutedEventArgs e) => FontBox.IsDropDownOpen = true;

    /// <summary>Opens the whole font list (scroll), while typing in the box still filters it.</summary>
    private void FontList_OnClick(object? sender, RoutedEventArgs e)
    {
        if (FontBox.IsDropDownOpen)
        {
            FontBox.IsDropDownOpen = false;
            return;
        }

        FontBox.Focus();
        FontBox.IsDropDownOpen = true;
    }
}
