using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Contracts.Models;
using DeckHost.Core.Profiles;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Profile Manager: create, duplicate, rename, reorder and delete profiles, and choose the apps
/// that switch to a profile automatically.
/// </summary>
public partial class ProfileManagerViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private ProfileItemViewModel? _editingProfile;
    private string _newAppName = string.Empty;
    private string? _selectedRunningApp;
    private bool _confirmingDelete;

    /// <param name="missingPlugins">What a Stream Deck import lacks; one with the app's plugin catalog (if any) when null.</param>
    public ProfileManagerViewModel(MainViewModel main, Core.State.VariableStore? variables = null, MissingPluginsViewModel? missingPlugins = null)
    {
        _main = main;
        MissingPlugins = missingPlugins ?? new MissingPluginsViewModel(TryResolveCatalog());
        _main.PropertyChanged += OnMainPropertyChanged;
        _editingProfile = main.SelectedRootProfile ?? main.Profiles.FirstOrDefault();
        ProfileLayers = new BackgroundLayersViewModel(_editingProfile?.BackgroundLayers, layers =>
        {
            if (EditingProfile is { } profile)
            {
                profile.BackgroundLayers = layers;
                _main.NotifyProfilesEdited();
            }
        });
        DefaultLayers = new BackgroundLayersViewModel(main.DefaultBackgroundLayers, layers => _main.DefaultBackgroundLayers = layers);
        ProfilePreview = new BackgroundPreviewViewModel(variables,
            () => EditingProfile is { } profile ? _main.DeviceOf(profile.DeviceId) : _main.SelectedDevice,
            () => EditingProfile is { } profile ? _main.EffectiveBackground(profile) : null);
        DefaultPreview = new BackgroundPreviewViewModel(variables, () => _main.SelectedDevice, () => _main.DefaultBackground);
        RefreshRunningApps();
    }

    /// <summary>The edited profile's background on its device, as the device shows it.</summary>
    public BackgroundPreviewViewModel ProfilePreview { get; }

    /// <summary>The default background on the device being edited.</summary>
    public BackgroundPreviewViewModel DefaultPreview { get; }

    /// <summary>The layers over the edited profile's background color and image (Background Studio).</summary>
    public BackgroundLayersViewModel ProfileLayers { get; }

    /// <summary>The layers of the default background for all profiles.</summary>
    public BackgroundLayersViewModel DefaultLayers { get; }

    public ObservableCollection<ProfileItemViewModel> Profiles => _main.Profiles;

    public ObservableCollection<string> RunningApps { get; } = [];

    public ProfileItemViewModel? EditingProfile
    {
        get => _editingProfile;
        set
        {
            if (SetProperty(ref _editingProfile, value))
            {
                ConfirmingDelete = false;
                OnPropertyChanged(nameof(EditingName));
                OnPropertyChanged(nameof(EditingBackgroundColor));
                OnPropertyChanged(nameof(EditingBackgroundImage));
                OnPropertyChanged(nameof(EditingOverridesBackground));
                OnPropertyChanged(nameof(EditingOwnSoundLook));
                SoundParts.Refresh();
                ProfileLayers.Load(value?.BackgroundLayers);
                ProfilePreview?.Invalidate();
                OnPropertyChanged(nameof(BackgroundColorError));
                OnPropertyChanged(nameof(HasBackgroundColorError));
                OnPropertyChanged(nameof(HasEditingProfile));
                OnPropertyChanged(nameof(ShowsDetails));
                OnPropertyChanged(nameof(IsEditingActiveProfile));
                OnPropertyChanged(nameof(CanDelete));
            }
        }
    }

    public bool HasEditingProfile => EditingProfile is not null;

    /// <summary>The parts of the Profile Manager: the profiles, the default background for all of them, and the backups.</summary>
    public enum ManagerSection
    {
        Profiles,
        DefaultBackground,
        Backups,
    }

    private ManagerSection _section;

    public ManagerSection Section
    {
        get => _section;
        set
        {
            if (SetProperty(ref _section, value))
            {
                OnPropertyChanged(nameof(IsProfilesSection));
                OnPropertyChanged(nameof(IsDefaultSection));
                OnPropertyChanged(nameof(IsBackupsSection));
                if (value == ManagerSection.Backups)
                {
                    RefreshBackups();
                }

                DefaultPreview.Invalidate();
            }
        }
    }

    public bool IsProfilesSection => _section == ManagerSection.Profiles;

    public bool IsDefaultSection => _section == ManagerSection.DefaultBackground;

    public bool IsBackupsSection => _section == ManagerSection.Backups;

    [RelayCommand]
    private void ShowProfiles() => Section = ManagerSection.Profiles;

    [RelayCommand]
    private void ShowDefaultBackground() => Section = ManagerSection.DefaultBackground;

    [RelayCommand]
    private void ShowBackups() => Section = ManagerSection.Backups;

    /// <summary>Whether the edited profile uses a background of its own instead of the default. Off keeps what was set, unused.</summary>
    public bool EditingOverridesBackground
    {
        get => EditingProfile?.OverridesBackground ?? false;
        set
        {
            if (EditingProfile is null || value == EditingProfile.OverridesBackground)
            {
                return;
            }

            EditingProfile.OverridesBackground = value;
            OnPropertyChanged();
            _main.NotifyProfilesEdited();
            ProfilePreview.Invalidate();
        }
    }

    /// <summary>Whether Sound App keys have a look of their own on the edited profile. On starts with the look from DeckHost's settings.</summary>
    public bool EditingOwnSoundLook
    {
        get => EditingProfile?.SoundAppLook is not null;
        set
        {
            if (EditingProfile is null || value == EditingOwnSoundLook)
            {
                return;
            }

            SetSoundLook(value ? SoundAppOptionsStore.Shared.Current.Shown : null);
            OnPropertyChanged();
            SoundParts.Refresh();
        }
    }

    /// <summary>What Sound App keys show on the edited profile.</summary>
    public SoundAppPartsViewModel SoundParts => field ??= new(
        () => EditingProfile?.SoundAppLook ?? SoundAppOptionsStore.Shared.Current.Shown,
        SetSoundLook);

    /// <summary>macOS has no volume per app, so no Sound App keys.</summary>
    public bool HasSoundApps => AppVolume.IsSupported;

    private void SetSoundLook(SoundAppParts? look)
    {
        if (EditingProfile is not null)
        {
            EditingProfile.SoundAppLook = look;
            _main.NotifyProfilesEdited();
        }
    }

    public string EditingName
    {
        get => EditingProfile?.Name ?? string.Empty;
        set
        {
            if (EditingProfile is null || string.IsNullOrWhiteSpace(value) || value.Trim() == EditingProfile.Name)
            {
                return;
            }

            EditingProfile.Name = value;
            _main.NotifyProfilesEdited();
            OnPropertyChanged();
        }
    }

    /// <summary>Profile background color (#RRGGBB); applied when valid or empty.</summary>
    public string EditingBackgroundColor
    {
        get => EditingProfile?.BackgroundColor ?? string.Empty;
        set
        {
            if (EditingProfile is null || value == EditingProfile.BackgroundColor)
            {
                return;
            }

            EditingProfile.BackgroundColor = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BackgroundColorError));
            OnPropertyChanged(nameof(HasBackgroundColorError));
            if (BackgroundColorError is null)
            {
                _main.NotifyProfilesEdited();
            }
        }
    }

    public string? BackgroundColorError =>
        string.IsNullOrWhiteSpace(EditingBackgroundColor) ||
        System.Text.RegularExpressions.Regex.IsMatch(EditingBackgroundColor.Trim(), "^#?[0-9A-Fa-f]{6}$")
            ? null
            : T("Use #RRGGBB, for example #0F172A.");

    public bool HasBackgroundColorError => BackgroundColorError is not null;

    /// <summary>Profile background image or GIF; spans all controls.</summary>
    public string EditingBackgroundImage
    {
        get => EditingProfile?.BackgroundImagePath ?? string.Empty;
        set
        {
            if (EditingProfile is null || value == EditingProfile.BackgroundImagePath)
            {
                return;
            }

            EditingProfile.BackgroundImagePath = value ?? string.Empty;
            OnPropertyChanged();
            _main.NotifyProfilesEdited();
        }
    }

    /// <summary>Background color for every profile without one of its own.</summary>
    public string DefaultBackgroundColor
    {
        get => _main.DefaultBackgroundColor;
        set
        {
            if (value != _main.DefaultBackgroundColor)
            {
                _main.DefaultBackgroundColor = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DefaultBackgroundColorError));
                OnPropertyChanged(nameof(HasDefaultBackgroundColorError));
            }
        }
    }

    public string? DefaultBackgroundColorError =>
        string.IsNullOrWhiteSpace(DefaultBackgroundColor) ||
        System.Text.RegularExpressions.Regex.IsMatch(DefaultBackgroundColor.Trim(), "^#?[0-9A-Fa-f]{6}$")
            ? null
            : T("Use #RRGGBB, for example #0F172A.");

    public bool HasDefaultBackgroundColorError => DefaultBackgroundColorError is not null;

    /// <summary>Background image for every profile without a background of its own.</summary>
    public string DefaultBackgroundImage
    {
        get => _main.DefaultBackgroundImage;
        set
        {
            if (value != _main.DefaultBackgroundImage)
            {
                _main.DefaultBackgroundImage = value ?? string.Empty;
                OnPropertyChanged();
            }
        }
    }

    [RelayCommand]
    private void ClearDefaultBackground()
    {
        DefaultBackgroundColor = string.Empty;
        DefaultBackgroundImage = string.Empty;
    }

    [RelayCommand]
    private void ClearBackground()
    {
        EditingBackgroundColor = string.Empty;
        EditingBackgroundImage = string.Empty;
    }

    public bool IsEditingActiveProfile => EditingProfile is not null && EditingProfile == _main.SelectedRootProfile;

    public bool CanDelete => EditingProfile is not null && Profiles.Count > 1;

    public bool ConfirmingDelete
    {
        get => _confirmingDelete;
        private set
        {
            if (SetProperty(ref _confirmingDelete, value))
            {
                OnPropertyChanged(nameof(DeleteButtonText));
            }
        }
    }

    public string DeleteButtonText => ConfirmingDelete ? T("Click again to delete") : T("Delete");

    public bool AutoSwitchEnabled
    {
        get => _main.AutoSwitchEnabled;
        set => _main.AutoSwitchEnabled = value;
    }

    public bool AutoSwitchSupported => _main.AutoSwitchSupported;

    public bool AutoSwitchUnsupported => !_main.AutoSwitchSupported;

    public string AutoSwitchUnsupportedReason => Platform.ForegroundAppWatcher.UnsupportedReason;

    public string CurrentAppName => _main.CurrentAppName;

    public string NewAppName
    {
        get => _newAppName;
        set => SetProperty(ref _newAppName, value);
    }

    public string? SelectedRunningApp
    {
        get => _selectedRunningApp;
        set => SetProperty(ref _selectedRunningApp, value);
    }

    public void Detach()
    {
        _main.PropertyChanged -= OnMainPropertyChanged;
        ProfilePreview.Dispose();
        DefaultPreview.Dispose();
    }

    private string _message = string.Empty;

    /// <summary>What the last import, export, backup or restore did.</summary>
    public string Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => Message.Length > 0;

    /// <summary>The daily backups of all profiles, newest first.</summary>
    public System.Collections.ObjectModel.ObservableCollection<BackupItemViewModel> Backups { get; } = [];

    public void RefreshBackups()
    {
        Backups.Clear();
        foreach (var file in _main.ProfileBackups)
        {
            Backups.Add(new BackupItemViewModel(this, file.FullName, $"{file.LastWriteTime:dddd d MMMM yyyy, HH:mm}"));
        }
    }

    [RelayCommand]
    private void BackUpNow()
    {
        _main.BackUpProfiles();
        RefreshBackups();
        Message = T("Backed up all profiles.");
    }

    internal void Restore(string path)
    {
        try
        {
            _main.RestoreBackup(path);
            EditingProfile = _main.SelectedRootProfile ?? _main.Profiles.FirstOrDefault();
            RefreshBackups();
            Message = _main.StatusMessage;
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Message = T($"Couldn't restore: {ex.Message}");
        }
    }

    /// <summary>The plugins the last imported Stream Deck profile uses that aren't installed.</summary>
    public MissingPluginsViewModel MissingPlugins { get; }

    /// <summary>The app's plugin catalog, or null outside the app (tests, previews).</summary>
    private static Core.Plugins.PluginCatalog? TryResolveCatalog()
    {
        try
        {
            return CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<Core.Plugins.PluginCatalog>();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private StreamDeckImportPreviewViewModel? _importPreview;

    /// <summary>The Stream Deck profile waiting for Import or Cancel; shown instead of the profile's details.</summary>
    public StreamDeckImportPreviewViewModel? ImportPreview
    {
        get => _importPreview;
        private set
        {
            if (SetProperty(ref _importPreview, value))
            {
                OnPropertyChanged(nameof(HasImportPreview));
                OnPropertyChanged(nameof(ShowsDetails));
            }
        }
    }

    public bool HasImportPreview => ImportPreview is not null;

    public bool ShowsDetails => HasEditingProfile && !HasImportPreview;

    /// <summary>Imports a DeckHost profile file; a Stream Deck one is shown first (<see cref="ImportPreview"/>).</summary>
    public void Import(string path)
    {
        if (!path.EndsWith(DeckHost.App.Profiles.StreamDeckProfileImporter.Extension, StringComparison.OrdinalIgnoreCase))
        {
            ImportNow(path);
            return;
        }

        try
        {
            var preview = _main.PreviewStreamDeckProfile(path);
            preview.ImportRequested += (_, _) =>
            {
                ImportPreview = null;
                ImportNow(path);
            };
            preview.CancelRequested += (_, _) => ImportPreview = null;
            ImportPreview = preview;
        }
        catch (Exception ex) when (ex is Core.Profiles.ProfileBundleException or System.IO.IOException or UnauthorizedAccessException)
        {
            ImportPreview = null;
            Message = ex.Message;
        }
    }

    private void ImportNow(string path)
    {
        try
        {
            Message = _main.ImportProfile(path);
            EditingProfile = _main.SelectedRootProfile;
            var missing = DeckHost.App.Profiles.StreamDeckProfileImporter.FindMissingPlugins(_main.LastImportUnavailableActions, MissingPlugins.InstalledPluginIds);
            _ = MissingPlugins.ShowAsync(missing);
        }
        catch (Exception ex) when (ex is Core.Profiles.ProfileBundleException or System.IO.IOException or UnauthorizedAccessException)
        {
            Message = ex.Message;
        }
    }

    /// <summary>Exports the profile being edited.</summary>
    public void Export(string path)
    {
        if (EditingProfile is null)
        {
            return;
        }

        try
        {
            _main.ExportProfile(EditingProfile, path);
            Message = _main.StatusMessage;
        }
        catch (Core.Profiles.ProfileBundleException ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private void NewProfile() => EditingProfile = _main.CreateProfile(T("New Profile"));

    [RelayCommand]
    private void DuplicateProfile()
    {
        if (EditingProfile is not null)
        {
            EditingProfile = _main.CreateProfile(T($"{EditingProfile.Name} copy"), EditingProfile);
        }
    }

    /// <summary>The other devices a profile can be copied to (each has its own profiles).</summary>
    public IReadOnlyList<DeviceChoiceViewModel> OtherDevices => _main.OtherDevices;

    public bool HasOtherDevices => OtherDevices.Count > 0;

    private DeviceChoiceViewModel? _copyTarget;

    public DeviceChoiceViewModel? CopyTarget
    {
        get => _copyTarget ??= OtherDevices.FirstOrDefault();
        set => SetProperty(ref _copyTarget, value);
    }

    [RelayCommand]
    private void CopyToDevice()
    {
        if (EditingProfile is not null && CopyTarget is { } target)
        {
            Message = _main.CopyProfileToDevice(EditingProfile, target.Id);
        }
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (EditingProfile is null || !CanDelete)
        {
            return;
        }

        // Deleting throws away the profile's mappings, so it takes a second click.
        if (!ConfirmingDelete)
        {
            ConfirmingDelete = true;
            return;
        }

        var index = Profiles.IndexOf(EditingProfile);
        if (_main.DeleteProfile(EditingProfile))
        {
            EditingProfile = Profiles[Math.Clamp(index, 0, Profiles.Count - 1)];
        }

        OnPropertyChanged(nameof(CanDelete));
    }

    [RelayCommand]
    private void MoveUp()
    {
        if (EditingProfile is not null)
        {
            _main.MoveProfile(EditingProfile, -1);
        }
    }

    [RelayCommand]
    private void MoveDown()
    {
        if (EditingProfile is not null)
        {
            _main.MoveProfile(EditingProfile, 1);
        }
    }

    [RelayCommand]
    private void UseNow()
    {
        if (EditingProfile is not null)
        {
            _main.SelectedProfile = EditingProfile;
        }
    }

    [RelayCommand]
    private void AddApp() => AddAppName(NewAppName);

    [RelayCommand]
    private void AddRunningApp() => AddAppName(SelectedRunningApp);

    [RelayCommand]
    private void RemoveApp(string app)
    {
        if (EditingProfile?.AutoSwitchApps.Remove(app) == true)
        {
            _main.NotifyProfilesEdited();
        }
    }

    [RelayCommand]
    private void RefreshRunningApps()
    {
        RunningApps.Clear();
        if (!ForegroundAppWatcher.IsSupported)
        {
            return;
        }

        foreach (var app in ForegroundAppWatcher.GetRunningApps())
        {
            RunningApps.Add(app);
        }
    }

    private void AddAppName(string? name)
    {
        var normalized = AutoProfileSelector.NormalizeRule(name);
        if (EditingProfile is null || normalized.Length == 0)
        {
            return;
        }

        if (!EditingProfile.AutoSwitchApps.Any(app => AutoProfileSelector.NormalizeRule(app) == normalized))
        {
            EditingProfile.AutoSwitchApps.Add(normalized);
            _main.NotifyProfilesEdited();
        }

        NewAppName = string.Empty;
    }

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentAppName):
                OnPropertyChanged(nameof(CurrentAppName));
                break;
            case nameof(MainViewModel.AutoSwitchEnabled):
                OnPropertyChanged(nameof(AutoSwitchEnabled));
                break;
            case nameof(MainViewModel.SelectedProfile):
                OnPropertyChanged(nameof(IsEditingActiveProfile));
                break;
            case nameof(MainViewModel.CanvasBackground):
            case nameof(MainViewModel.SelectedDevice):
            case nameof(MainViewModel.CanvasGeometry):
                // Every edit of a background reaches the host through the main view model (CanvasBackground), and so does the device.
                ProfilePreview.Invalidate();
                DefaultPreview.Invalidate();
                if (e.PropertyName == nameof(MainViewModel.SelectedDevice) && ImportPreview is { } preview && _main.SelectedDevice?.Id != preview.DeviceId)
                {
                    // Another device is edited now: show how the keys land there.
                    Import(preview.Path);
                }

                break;
        }
    }
}

/// <summary>One backup in the Profiles page.</summary>
public sealed class BackupItemViewModel(ProfileManagerViewModel owner, string path, string label)
{
    public string Label { get; } = label;

    public CommunityToolkit.Mvvm.Input.RelayCommand RestoreCommand { get; } = new(() => owner.Restore(path));
}
