using System;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The settings of one page or folder in Setup. They are those of a profile (background, keys with sound apps), but what it
/// doesn't have of its own comes from its profile. The first page is the profile's own layout, so its look is the profile's.
/// </summary>
public partial class ProfileManagerViewModel
{
    private readonly bool _forPage;

    /// <summary>What this follows: the page or folder on the canvas, or its profile.</summary>
    private ProfileItemViewModel? Shown => _forPage ? _main.SelectedProfile : _main.SelectedRootProfile;

    private string PageName => EditingProfile is not { } layout ? string.Empty : layout.IsFolder ? layout.Name : layout.PageTitle;

    /// <summary>Its row in the list on the left, which can do the same (duplicate, move, delete).</summary>
    public ProfileTreeRowViewModel? Row { get; private set; }

    /// <summary>Whether it can look different from its profile: not the first page, which is the profile.</summary>
    public bool CanDiffer => EditingProfile is { IsRoot: false };

    public bool CanDifferInSoundApps => CanDiffer && HasSoundApps;

    public bool ShowsOwnBackground => CanDiffer && EditingOverridesBackground;

    /// <summary>What there is to it, under its name.</summary>
    public string PageSummary
    {
        get
        {
            if (EditingProfile is not { } layout)
            {
                return string.Empty;
            }

            var profile = layout.RootProfile.Name;
            var used = layout.ToModel().Bindings.Count;
            var where = layout.IsFolder ? T($"Folder in {profile}") : T($"Page {layout.PageNumber} of {profile}");
            return where + Plural(used, $", {used} control in use", $", {used} controls in use");
        }
    }

    public string BackgroundHint => EditingProfile is not { } layout ? string.Empty
        : layout.IsRoot ? T($"The first page looks like its profile. Change the background of {layout.Name} there.")
        : layout.IsFolder ? T($"Follows {layout.RootProfile.Name}. Choose Its own to give only this folder another color or picture.")
        : T($"Follows {layout.RootProfile.Name}. Choose Its own to give only this page another color or picture.");

    public string ThisText => EditingProfile is { IsFolder: true } ? T("This folder") : T("This page");

    public string OpenProfileText => T($"Open {EditingProfile?.RootProfile.Name}");

    /// <summary>The other choice next to <see cref="EditingOwnSoundLook"/>.</summary>
    public bool UsesProfileSoundLook
    {
        get => !EditingOwnSoundLook;
        set
        {
            if (value)
            {
                EditingOwnSoundLook = false;
            }
        }
    }

    /// <summary>What keys with sound apps show without a look of its own: its profile's, else the one from DeckHost's settings.</summary>
    private SoundAppParts InheritedSoundLook =>
        (EditingProfile is { IsRoot: false } layout ? layout.RootProfile.SoundAppLook : null) ?? SoundAppOptionsStore.Shared.Current.Shown;

    [RelayCommand]
    private void OpenProfile() => _main.ShowProfile();

    private void RenamePage(string? name)
    {
        if (EditingProfile is { } layout && name is not null && name.Trim() != PageName)
        {
            _main.RenameLayout(layout, name, isPage: !layout.IsFolder);
        }

        // Also when it stayed the same: an empty name is the page's number again.
        OnPropertyChanged(nameof(EditingName));
    }

    private void RefreshPage()
    {
        if (!_forPage)
        {
            return;
        }

        Row = EditingProfile is { } layout ? _main.ProfileTree.RowFor(layout) : null;
        foreach (var name in (string[])[nameof(Row), nameof(CanDiffer), nameof(CanDifferInSoundApps), nameof(ShowsOwnBackground), nameof(PageSummary), nameof(BackgroundHint), nameof(ThisText), nameof(OpenProfileText), nameof(UsesProfileSoundLook), nameof(EditingName)])
        {
            OnPropertyChanged(name);
        }
    }
}
