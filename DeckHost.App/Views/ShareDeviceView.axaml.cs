using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DeckHost.App.Sharing;
using DeckHost.App.ViewModels;
using DeckHost.Core.Sharing;

namespace DeckHost.App.Views;

/// <summary>Shares a USB device from the device creator: shows what goes along, and opens the form on GitHub.</summary>
public partial class ShareDeviceView : UserControl
{
    public ShareDeviceView()
    {
        InitializeComponent();
    }

    /// <summary>Opens a web page; replaced in tests.</summary>
    internal Func<Uri, Task<bool>>? OpenAddress { get; set; }

    private async void Share_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShareDeviceViewModel { CanShare: true } share || TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        var device = share.ToShare();
        var code = device.ToCode();
        var (address, hasCode) = SharedDeviceCatalog.ShareAddress(device, code);
        if (!hasCode)
        {
            if (window.Clipboard is not { } clipboard)
            {
                share.Result = T("The clipboard can't be used here, and this device is too long to open the form with it.");
                return;
            }

            await clipboard.SetTextAsync(code);
        }

        var opened = await (OpenAddress?.Invoke(new Uri(address)) ?? window.Launcher.LaunchUriAsync(new Uri(address)));
        share.Result = !opened ? T($"The browser didn't open. The form is at {SharedLayoutCatalog.ShareUrl}?template={SharedDeviceCatalog.ShareForm}")
            : hasCode ? T("The form is open in your browser with everything filled in. Submit it there.")
            : T("The form is open in your browser. The device is on your clipboard: paste it in the field Device, then submit it.");
    }
}
