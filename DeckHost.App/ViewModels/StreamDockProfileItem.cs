using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Profiles;
using System;

namespace DeckHost.App.ViewModels;

/// <summary>A profile of the StreamDock app on the import page.</summary>
public sealed partial class StreamDockProfileItem(StreamDockInstalledProfile profile, Action open) : ViewModelBase
{
    public string Name => profile.Name;

    /// <summary>"3 pages · VSDN4Pro": the app may have a profile of the same name for each device.</summary>
    public string Details => Plural(profile.Pages, $"{profile.Pages} page", $"{profile.Pages} pages") + (profile.Device.Length > 0 ? $" · {profile.Device}" : string.Empty);

    /// <summary>Shows it on the device first, like a chosen file.</summary>
    [RelayCommand]
    private void Open() => open();
}
