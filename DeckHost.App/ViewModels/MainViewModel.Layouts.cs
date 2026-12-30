using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>What the list on the left does with profiles, pages and folders, and the short message that offers Undo.</summary>
public partial class MainViewModel
{
    /// <summary>How long "Page 2 deleted, Undo" stays.</summary>
    public static readonly TimeSpan UndoOfferShownFor = TimeSpan.FromSeconds(8);

    private Avalonia.Threading.DispatcherTimer? _undoOfferTimer;
    private ProfileTreeViewModel? _profileTree;

    /// <summary>The profiles with their pages and folders, for the list on the left.</summary>
    public ProfileTreeViewModel ProfileTree => _profileTree ??= new ProfileTreeViewModel(this);

    /// <summary>What just happened and can be undone from the message itself; empty when nothing is offered.</summary>
    public string UndoOffer
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(HasUndoOffer));
            }
        }
    } = string.Empty;

    public bool HasUndoOffer => UndoOffer.Length > 0;

    private void OfferUndo(string message)
    {
        if (_restoring || _group is not null)
        {
            return;
        }

        UndoOffer = message;
        if (_undoOfferTimer is null)
        {
            _undoOfferTimer = new Avalonia.Threading.DispatcherTimer { Interval = UndoOfferShownFor };
            _undoOfferTimer.Tick += (_, _) => DismissUndoOffer();
        }

        _undoOfferTimer.Stop();
        _undoOfferTimer.Start();
    }

    [RelayCommand]
    public void DismissUndoOffer()
    {
        _undoOfferTimer?.Stop();
        UndoOffer = string.Empty;
    }

    /// <summary>
    /// Puts an action from the list on a control, as <see cref="AssignActionToControl"/> does, and offers
    /// Undo when it took the place of another one. False when it doesn't fit there.
    /// </summary>
    public bool PlaceAction(PhysicalControl control, IDeckAction action, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(action);
        var before = SelectedProfile?.GetBinding(control.Id);
        AssignActionToControl(control, action, replace);
        var after = SelectedProfile?.GetBinding(control.Id);
        if (ReferenceEquals(before?.Model, after?.Model))
        {
            return false;
        }

        if (before is { IsDisplayContentOnly: false } && after?.Model.ActionKind == ProfileActionKind.Single)
        {
            OfferUndo(T($"{after.DisplayName} replaced {before.DisplayName}"));
        }

        return true;
    }

    /// <summary>Renames a profile, page or folder. An empty name gives a page its number back; others keep their name.</summary>
    /// <param name="isPage">Whether a profile stands for its first page here, not for itself.</param>
    public void RenameLayout(ProfileItemViewModel layout, string name, bool isPage)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var clean = (name ?? string.Empty).Trim();
        if (isPage)
        {
            // A page typed back to its number has no name of its own.
            layout.PageName = clean == T($"Page {layout.PageNumber}") ? null : clean;
            if (!layout.IsRoot)
            {
                layout.Name = layout.PageTitle;
            }
        }
        else if (clean.Length == 0)
        {
            return;
        }
        else if (layout.IsRoot)
        {
            layout.Name = Profiles.Any(other => other != layout && string.Equals(other.Name, clean, StringComparison.OrdinalIgnoreCase)) ? UniqueProfileName(clean) : clean;
        }
        else
        {
            Grouped(T($"renaming {layout.Name}"), () => Rename(layout, clean));
        }

        RefreshPages();
        OnPropertyChanged(nameof(SelectedRootProfile));
        NotifyProfilesEdited();
    }

    /// <summary>Moves a profile, or a page after the first, one place up or down.</summary>
    public void MoveLayout(ProfileItemViewModel layout, bool isPage, int offset)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!isPage)
        {
            MoveProfile(layout, offset);
            return;
        }

        var position = layout.PageNumber + offset;
        if (layout.IsRoot || position < 2 || position > layout.PageLayouts.Count)
        {
            return;
        }

        Reposition(layout, position);
        RefreshPages();
        SyncProfilesToHost();
    }

    /// <summary>Adds a copy of a page, with its folders, at the end of the profile and shows it.</summary>
    public void DuplicatePage(ProfileItemViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.IsFolder)
        {
            return;
        }

        var root = page.RootProfile;
        var title = page.PageTitle;
        List<DeviceProfile> tree = [.. root.AllLayouts.Where(layout => layout.PageLayout == page).Select(static layout => layout.ToModel())];
        var (copies, ids) = LayoutTransfer.CopyTree(page.Id, tree, root.Id, () => NewLayoutId(root, "page"));
        ProfileItemViewModel? top = null;
        foreach (var copy in copies)
        {
            var isTop = copy.Id == ids[page.Id];
            var item = new ProfileItemViewModel(copy.Id, isTop ? T($"{title} copy") : copy.Name, root.DeviceId, null, copy.Background, copy.OverridesBackground)
            {
                SoundAppLook = copy.SoundAppLook,
                ParentId = copy.ParentId,
                Kind = isTop ? ProfileKinds.Page : ProfileKinds.Folder,
                PageName = isTop && page.PageName is not null ? T($"{title} copy") : null,
                Owner = root,
            };
            foreach (var binding in copy.Bindings)
            {
                PutOn(item, binding.ControlId, binding);
            }

            root.Layouts.Add(item);
            top = isTop ? item : top;
        }

        foreach (var (from, to) in ids)
        {
            _pluginState?.CopyProfileSettings(from, to);
        }

        SelectedProfile = top;
        StatusMessage = T($"Copied {title}.");
    }

    /// <summary>Deletes a folder: the keys that open it go too, and undo brings both back.</summary>
    public void DeleteFolder(ProfileItemViewModel folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!folder.IsFolder)
        {
            return;
        }

        var name = folder.Name;
        var parent = folder.ParentLayout ?? folder.RootProfile;
        var showsIt = SelectedProfile is { } shown && LayoutTransfer.Subtree(folder.Id, folder.RootProfile.ToModels()).Contains(shown.Id);
        if (showsIt)
        {
            SelectedProfile = parent;
        }

        Grouped(T($"deleting {name}"), () =>
        {
            foreach (var (on, key) in KeysOpening(folder))
            {
                SetOn(on, key, null);
            }

            var order = folder.RootProfile.Layouts.ToList();
            _removedGroup?.AddRange(RemoveLayoutTree(folder));
            _orderGroup = order;
        });
        RefreshPages();
        SyncProfilesToHost();
        StatusMessage = T($"Deleted the folder {name}.");
        OfferUndo(T($"{name} deleted"));
    }
}
