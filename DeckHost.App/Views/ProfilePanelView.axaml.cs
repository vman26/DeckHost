using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>A profile's own settings in Setup: its name, background, apps, and what can be done with it.</summary>
public partial class ProfilePanelView : UserControl
{
    public ProfilePanelView()
    {
        InitializeComponent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as ProfileManagerViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private void ChangeDefault_OnClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.OpenDefaultBackground();

    private async void ExportProfile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileManagerViewModel { EditingProfile: { } profile } vm)
        {
            return;
        }

        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Export the profile"),
            SuggestedFileName = profile.Name + Core.Profiles.ProfileBundle.Extension,
            DefaultExtension = Core.Profiles.ProfileBundle.Extension,
            FileTypeChoices = [new FilePickerFileType(T("DeckHost profile")) { Patterns = ["*.deckhostprofile"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            vm.Export(path);
        }
    }

    private async void BrowseBackground_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileManagerViewModel vm)
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select a profile background"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            vm.EditingBackgroundImage = path;
        }
    }
}
