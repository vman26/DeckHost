using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DeckHost.App.ViewModels;
using DeckHost.Core.Sharing;

namespace DeckHost.App.Views;

/// <summary>Shares a page or profile: shows what goes along, and opens the form on GitHub.</summary>
public partial class ShareLayoutView : UserControl
{
    public ShareLayoutView()
    {
        InitializeComponent();
    }

    /// <summary>Opens a web page; replaced in tests.</summary>
    internal Func<Uri, Task<bool>>? OpenAddress { get; set; }

    /// <summary>Opens the page for a layout: a page, or its whole profile.</summary>
    internal static void Open(Visual from, MainViewModel main, ProfileItemViewModel layout, bool wholeProfile) =>
        Pages.Open(from, T("Share a layout"), new ShareLayoutView { DataContext = new ShareLayoutViewModel(main, layout, wholeProfile) });

    private async void Share_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShareLayoutViewModel { CanShare: true } share || TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        var layout = share.ToShare();
        var code = layout.ToCode();
        var (address, hasCode) = SharedLayoutCatalog.ShareAddress(layout, code);
        if (!hasCode)
        {
            if (window.Clipboard is not { } clipboard)
            {
                share.Result = T("The clipboard can't be used here, and this layout is too long to open the form with it. Share fewer keys.");
                return;
            }

            await clipboard.SetTextAsync(code);
        }

        var opened = await (OpenAddress?.Invoke(new Uri(address)) ?? window.Launcher.LaunchUriAsync(new Uri(address)));
        share.Result = !opened ? T($"The browser didn't open. The form is at {SharedLayoutCatalog.ShareUrl}?template={SharedLayoutCatalog.ShareForm}")
            : hasCode ? T("The form is open in your browser with everything filled in. Submit it there.")
            : T("The form is open in your browser. The layout is on your clipboard: paste it in the field Layout, then submit it.");
    }
}
