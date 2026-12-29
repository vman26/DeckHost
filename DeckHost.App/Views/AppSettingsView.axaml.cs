using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

public partial class AppSettingsView : UserControl
{
    public AppSettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is AppSettingsViewModel { LocalApi: { } api })
            {
                api.CopyRequested += text => _ = Copy(text);
            }
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as AppSettingsViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private async System.Threading.Tasks.Task Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private async void BrowseLockBackground_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AppSettingsViewModel vm)
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select the lock background"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            vm.LockBackgroundImage = path;
        }
    }

    private void OpenSupport_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow main)
        {
            main.OpenSupport();
        }
        else
        {
            Pages.Open(this, T("Help and support"), new SupportView { DataContext = new ViewModels.SupportViewModel() });
        }
    }
}
