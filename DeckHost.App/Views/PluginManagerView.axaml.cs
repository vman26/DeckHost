using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The Plugins page: what is installed, and Discover to find more.</summary>
public partial class PluginManagerView : UserControl
{
    public PluginManagerView()
    {
        InitializeComponent();
    }

    // Follows the plugins only while shown: also again after a page on top of it was closed.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as PluginManagerViewModel)?.Attach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as PluginManagerViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Opens Discover and searches it.</summary>
    public void ShowStore(string words)
    {
        if (DataContext is PluginManagerViewModel vm)
        {
            vm.SearchText = words;
            vm.IsDiscover = true;
        }
    }

    private void OpenPlugin_OnClick(object? sender, RoutedEventArgs e) => OpenPlugin(sender, e, uninstall: false);

    // Asks on the plugin's page: once its files are gone there is no undo.
    private void Uninstall_OnClick(object? sender, RoutedEventArgs e) => OpenPlugin(sender, e, uninstall: true);

    private void OpenPlugin(object? sender, RoutedEventArgs e, bool uninstall)
    {
        // The Open button is inside the card, which opens the page too.
        e.Handled = true;
        if (sender is Control { DataContext: PluginEntryViewModel entry } && (DataContext as PluginManagerViewModel)?.CreatePage(entry.Id) is { } page)
        {
            if (uninstall)
            {
                page.AskUninstall();
            }

            Pages.Open(this, entry.Name, new PluginPageView { DataContext = page });
        }
    }

    private void OpenStorePlugin_OnClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { DataContext: StoreItemViewModel item } || DataContext is not PluginManagerViewModel vm)
        {
            return;
        }

        if (item.IsInstalled && vm.CreatePage(item.Entry.Id) is { } page)
        {
            Pages.Open(this, item.Name, new PluginPageView { DataContext = page });
            return;
        }

        item.ShowDetails();
        Pages.Open(this, item.Name, new StorePluginView(vm) { DataContext = item });
    }

    private void Devices_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow main)
        {
            main.OpenAppSettings(SettingsPage.Devices);
        }
        else if (DataContext is PluginManagerViewModel vm)
        {
            Pages.Open(this, T("Devices"), new DeviceManagerView { DataContext = vm.CreateDeviceManager() });
        }
    }

    private async void InstallPlugin_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginManagerViewModel vm)
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Install a plugin from a file"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(T("Plugin packages (DeckHost, Stream Deck)")) { Patterns = ["*.zip", "*.dhplugin", "*.streamDeckPlugin"] },
            ],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            await vm.InstallAsync(path);
        }
    }
}
