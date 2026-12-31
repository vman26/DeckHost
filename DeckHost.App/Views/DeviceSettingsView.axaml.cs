using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

public partial class DeviceSettingsView : UserControl
{
    public DeviceSettingsView()
    {
        InitializeComponent();
    }

    private async void BrowseFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: FilePathSettingField field })
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T($"Select {InSentence(field.Label)}"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll, FilePickerFileTypes.All],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            field.Value = path;
        }
    }

    private async void ChooseFirmware_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DeviceSettingsViewModel { Firmware: { } firmware })
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Choose a firmware file"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(T("Firmware")) { Patterns = [.. System.Linq.Enumerable.Select(firmware.FileExtensions, static extension => "*" + extension)] }, FilePickerFileTypes.All],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            firmware.ChooseFile(path);
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        // A change made just before leaving still counts.
        (DataContext as DeviceSettingsViewModel)?.ApplyPending();
        base.OnDetachedFromVisualTree(e);
    }
}
