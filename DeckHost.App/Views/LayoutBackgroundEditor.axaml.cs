using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The color, picture and layers of a background of its own (a profile, a page or a folder).</summary>
public partial class LayoutBackgroundEditor : UserControl
{
    public LayoutBackgroundEditor()
    {
        InitializeComponent();
    }

    private async void BrowseBackground_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileManagerViewModel vm)
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select a background"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            vm.EditingBackgroundImage = path;
        }
    }
}
