using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;
using System;
using System.Threading.Tasks;

namespace DeckHost.App.Views;

/// <summary>Importing a profile, and what goes for all of them: the default background and the backups.</summary>
public partial class ProfileManagerView : UserControl
{
    public ProfileManagerView()
    {
        InitializeComponent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as ProfileManagerViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is ProfileManagerViewModel profiles)
        {
            profiles.RefreshBackups();
            if (profiles.IsImportSection)
            {
                profiles.FindStreamDockProfiles();
            }
        }
    }

    private async void ImportProfile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (await PickProfileAsync(this) is { } path)
        {
            (DataContext as ProfileManagerViewModel)?.Import(path);
        }
    }

    /// <summary>Asks for a profile of DeckHost, the Stream Deck app or the StreamDock app; null when cancelled.</summary>
    internal static async Task<string?> PickProfileAsync(Visual from)
    {
        var files = await TopLevel.GetTopLevel(from)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Import a profile"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(T("Profiles (DeckHost, Stream Deck, StreamDock)")) { Patterns = ["*.deckhostprofile", "*.streamDeckProfile", "*.streamDockProfile"] },
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void ShowImported_OnClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.GoHome();

    private async void BrowseDefaultBackground_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileManagerViewModel vm)
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select the default background for all profiles"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            vm.DefaultBackgroundImage = path;
        }
    }
}
