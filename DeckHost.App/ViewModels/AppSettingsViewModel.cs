using System;
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>The DeckHost settings window: start-up and tray behavior. Changes apply right away.</summary>
public sealed partial class AppSettingsViewModel : ViewModelBase
{
    private bool _startAtLogin;
    private bool _startMinimized;
    private bool _closeToTray;
    private bool _showDebugPanel;
    private bool _deviceSimulator;
    private bool _languageNeedsRestart;
    private string _status = string.Empty;

    private readonly SoundAppOptionsStore _soundApps;
    private readonly MainViewModel? _main;
    private readonly Core.State.VariableStore? _variables;
    private string _whenLocked;
    private string _lockBackgroundColor;
    private string _lockBackgroundImage;
    private IReadOnlyList<BackgroundLayer> _lockBackgroundLayers;
    private BackgroundPreviewViewModel? _lockPreview;

    /// <param name="main">For the lock background's preview: the device being edited (none in tests).</param>
    /// <param name="variables">For the preview's layers that follow a variable.</param>
    public AppSettingsViewModel(UpdateViewModel? updates = null, MainViewModel? main = null, Core.State.VariableStore? variables = null)
        : this(updates, main, variables, SoundAppOptionsStore.Shared)
    {
    }

    internal AppSettingsViewModel(UpdateViewModel? updates, MainViewModel? main, Core.State.VariableStore? variables, SoundAppOptionsStore soundApps)
    {
        _soundApps = soundApps;
        Updates = updates;
        _main = main;
        _variables = variables;
        var settings = AppSettings.Load();
        _whenLocked = settings.WhenLocked;
        _lockBackgroundColor = settings.LockBackground?.Color ?? string.Empty;
        _lockBackgroundImage = settings.LockBackground?.ImagePath ?? string.Empty;
        _lockBackgroundLayers = settings.LockBackground?.Layers ?? [];
        LockLayers = new BackgroundLayersViewModel(_lockBackgroundLayers, layers =>
        {
            _lockBackgroundLayers = layers;
            LockBackgroundChanged();
        });
        _startMinimized = settings.StartMinimized;
        _closeToTray = settings.KeepsRunningInTray;
        _startAtLogin = AppSettings.IsStartAtLoginEnabled();
        _showDebugPanel = settings.ShowDebugPanel;
        _deviceSimulator = settings.DeviceSimulator;
    }

    /// <summary>Update checks and the available update (null where there is no update service, e.g. in tests).</summary>
    public UpdateViewModel? Updates { get; }

    public bool HasUpdates => Updates is not null;

    /// <summary>Raised after a change, so the app can update its tray and close behavior.</summary>
    public static event Action<AppSettingsData>? Changed;

    /// <summary>Saves settings changed elsewhere (the welcome tour) and tells the app, as a change here would.</summary>
    internal static void SaveAndAnnounce(AppSettingsData settings)
    {
        AppSettings.Save(settings);
        Changed?.Invoke(settings);
    }

    public bool CanStartAtLogin => AppSettings.CanStartAtLogin;

    public bool StartAtLogin
    {
        get => _startAtLogin;
        set
        {
            if (!SetProperty(ref _startAtLogin, value))
            {
                return;
            }

            try
            {
                AppSettings.SetStartAtLogin(value);
                Status = value ? T("DeckHost starts when you sign in.") : T("DeckHost no longer starts when you sign in.");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Status = T($"Could not change the start-up entry: {ex.Message}");
            }
        }
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (SetProperty(ref _startMinimized, value))
            {
                Save();
            }
        }
    }

    public bool CloseToTray
    {
        get => _closeToTray;
        set
        {
            if (SetProperty(ref _closeToTray, value))
            {
                Save();
            }
        }
    }

    /// <summary>The look: Dark, Light or Same as the system (applies at once).</summary>
    public IReadOnlyList<string> Themes { get; } = [T("Dark"), T("Light"), T("Same as the system")];

    public string Theme
    {
        get => AppSettings.Load().Theme switch
        {
            AppTheme.Light => Themes[1],
            AppTheme.System => Themes[2],
            _ => Themes[0],
        };
        set
        {
            var theme = value == Themes[1] ? AppTheme.Light : value == Themes[2] ? AppTheme.System : AppTheme.Dark;
            AppSettings.Save(AppSettings.Load() with { Theme = theme });
            App.ApplyTheme(theme);
            OnPropertyChanged();
        }
    }

    /// <summary>The languages to choose from: the system's first, then each by its own name.</summary>
    public IReadOnlyList<Localization.LanguageChoice> AvailableLanguages { get; } =
        [new(Localization.Languages.System, T("Same as the system")), .. Localization.Languages.All()];

    /// <summary>The language DeckHost is shown in, from the next start on.</summary>
    public Localization.LanguageChoice Language
    {
        get
        {
            var code = AppSettings.Load().Language;
            return AvailableLanguages.FirstOrDefault(language => string.Equals(language.Code, code, StringComparison.OrdinalIgnoreCase)) ?? AvailableLanguages[0];
        }

        set
        {
            if (value is null || value == Language)
            {
                return;
            }

            AppSettings.Save(AppSettings.Load() with { Language = value.Code });
            OnPropertyChanged();
            LanguageNeedsRestart = true;
        }
    }

    /// <summary>Another language was chosen: texts are made once, so it shows after a restart.</summary>
    public bool LanguageNeedsRestart
    {
        get => _languageNeedsRestart;
        private set => SetProperty(ref _languageNeedsRestart, value);
    }

    /// <summary>Raised by <b>Restart now</b>: the app closes the normal way and starts again.</summary>
    public static event Action? RestartRequested;

    [RelayCommand]
    private static void RestartForLanguage() => RestartRequested?.Invoke();

    /// <summary>How to translate DeckHost, for someone whose language is missing or incomplete.</summary>
    [RelayCommand]
    private void OpenTranslationGuide()
    {
        var page = SupportViewModel.DocumentationUrl + "translating/";
        try
        {
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status = T($"Couldn't open the browser; the page is {page}.");
        }
    }

    // ---------------------------------------------------------------- when the computer locks

    /// <summary>What the devices do while the computer is locked, in the order of <see cref="LockedModes"/>.</summary>
    public IReadOnlyList<string> WhenLockedOptions { get; } = [T("Turn off"), T("Show a lock background"), T("Keep on")];

    private static readonly string[] LockedModes = [LockedDeckModes.Off, LockedDeckModes.Background, LockedDeckModes.KeepOn];

    public string WhenLocked
    {
        get => WhenLockedOptions[Math.Max(0, Array.IndexOf(LockedModes, _whenLocked))];
        set
        {
            var index = Math.Max(0, WhenLockedOptions.ToList().IndexOf(value));
            if (LockedModes[index] == _whenLocked)
            {
                return;
            }

            _whenLocked = LockedModes[index];
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowsLockBackground));
            OnPropertyChanged(nameof(WhenLockedHint));
            OnPropertyChanged(nameof(LockPreview));
            Save();
        }
    }

    public string WhenLockedHint => _whenLocked switch
    {
        LockedDeckModes.Background => T("The background covers all keys while the PC is locked. The keys and knobs do nothing until you sign in again."),
        LockedDeckModes.KeepOn => T("The device stays as it is, and its keys keep working: anyone near it can use them while the PC is locked."),
        _ => T("The keys and lights go dark while the PC is locked, and the keys and knobs do nothing until you sign in again."),
    } + (OperatingSystem.IsLinux() ? T(" On Linux this follows the lock screens that tell the system about it (GNOME and KDE do).") : string.Empty);

    public bool ShowsLockBackground => _whenLocked == LockedDeckModes.Background;

    /// <summary>More layers over the lock background's color and image (as in the Background Studio).</summary>
    public BackgroundLayersViewModel LockLayers { get; }

    /// <summary>The lock background on the device being edited; only while it is chosen.</summary>
    public BackgroundPreviewViewModel? LockPreview => ShowsLockBackground
        ? _lockPreview ??= new BackgroundPreviewViewModel(_variables, () => _main?.SelectedDevice, () => LockBackground)
        : null;

    public string LockBackgroundColor
    {
        get => _lockBackgroundColor;
        set
        {
            if (SetProperty(ref _lockBackgroundColor, value ?? string.Empty))
            {
                LockBackgroundChanged();
            }
        }
    }

    public string LockBackgroundImage
    {
        get => _lockBackgroundImage;
        set
        {
            if (SetProperty(ref _lockBackgroundImage, value ?? string.Empty))
            {
                LockBackgroundChanged();
            }
        }
    }

    [RelayCommand]
    private void ClearLockBackground()
    {
        LockBackgroundColor = string.Empty;
        LockBackgroundImage = string.Empty;
    }

    /// <summary>The lock background as set here; null when nothing is.</summary>
    internal ProfileBackground? LockBackground
    {
        get
        {
            var color = System.Text.RegularExpressions.Regex.IsMatch(_lockBackgroundColor.Trim(), "^#?[0-9A-Fa-f]{6}$") ? _lockBackgroundColor.Trim() : null;
            var image = string.IsNullOrWhiteSpace(_lockBackgroundImage) ? null : _lockBackgroundImage.Trim();
            return color is null && image is null && _lockBackgroundLayers.Count == 0
                ? null
                : new ProfileBackground(color, image) { Layers = _lockBackgroundLayers.Count == 0 ? null : [.. _lockBackgroundLayers] };
        }
    }

    private void LockBackgroundChanged()
    {
        Save();
        _lockPreview?.Invalidate();
    }

    /// <summary>The page closed: the preview stops following variables.</summary>
    public void Detach()
    {
        _lockPreview?.Dispose();
        _lockPreview = null;
    }

    /// <summary>
    /// Seconds a dragged control rests on a page button, Folder key, Back or + before it opens
    /// (<see cref="HoverToOpen"/>; used from the next drag).
    /// </summary>
    public double HoverOpenSeconds
    {
        get => HoverToOpen.FromSeconds(AppSettings.Load().HoverOpenSeconds).TotalSeconds;
        set
        {
            var seconds = Math.Round(HoverToOpen.FromSeconds(value).TotalSeconds * 2) / 2;
            if (seconds == HoverOpenSeconds)
            {
                return;
            }

            AppSettings.Save(AppSettings.Load() with { HoverOpenSeconds = seconds });
            OnPropertyChanged();
            OnPropertyChanged(nameof(HoverOpenText));
        }
    }

    /// <summary><see cref="HoverOpenSeconds"/> as shown next to the slider.</summary>
    public string HoverOpenText => HoverOpenSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";

    public double HoverOpenMinimum => HoverToOpen.MinimumDelay.TotalSeconds;

    public double HoverOpenMaximum => HoverToOpen.MaximumDelay.TotalSeconds;

    /// <summary>Developer option: the device simulator (☰ → Device simulator; DeckHost listens for simulator windows).</summary>
    public bool DeviceSimulator
    {
        get => _deviceSimulator;
        set
        {
            if (SetProperty(ref _deviceSimulator, value))
            {
                Save();
            }
        }
    }

    /// <summary>The debug panel next to the editor: the selected control's capabilities, the runtime connection and log.</summary>
    public bool ShowDebugPanel
    {
        get => _showDebugPanel;
        set
        {
            if (SetProperty(ref _showDebugPanel, value))
            {
                Save();
            }
        }
    }

    // ---------------------------------------------------------------- sound apps

    public bool HasSoundApps => AppVolume.IsSupported;

    /// <summary>Picking an app turns the Sound App keys next to it into volume keys.</summary>
    public bool SoundControlsOnNearbyKeys
    {
        get => _soundApps.Current.ControlsOnNearbyKeys;
        set
        {
            _soundApps.Update(options => options with { ControlsOnNearbyKeys = value });
            OnPropertyChanged();
        }
    }

    public double SoundLetGoMaximum => SoundAppOptions.MaximumLetGoSeconds;

    public double SoundLetGoSeconds
    {
        get => _soundApps.Current.LetGoSeconds;
        set
        {
            _soundApps.Update(options => options with { LetGoSeconds = (int)Math.Clamp(Math.Round(value), 0, SoundAppOptions.MaximumLetGoSeconds) });
            OnPropertyChanged();
            OnPropertyChanged(nameof(SoundLetGoText));
        }
    }

    public string SoundLetGoText => _soundApps.Current.LetGoSeconds == 0 ? T("Never") : $"{_soundApps.Current.LetGoSeconds} s";

    public double SoundStepMaximum => SoundAppOptions.MaximumStep;

    public double SoundStep
    {
        get => _soundApps.Current.Step;
        set
        {
            _soundApps.Update(options => options with { Step = (int)Math.Clamp(Math.Round(value), 1, SoundAppOptions.MaximumStep) });
            OnPropertyChanged();
            OnPropertyChanged(nameof(SoundStepText));
        }
    }

    public string SoundStepText => $"{_soundApps.Current.Step} %";

    /// <summary>The apps hidden by holding their key.</summary>
    public IReadOnlyList<string> HiddenSoundApps => _soundApps.Current.Hidden ?? [];

    public bool HasHiddenSoundApps => HiddenSoundApps.Count > 0;

    [RelayCommand]
    private void ShowSoundApp(string app)
    {
        _soundApps.Show(app);
        OnPropertyChanged(nameof(HiddenSoundApps));
        OnPropertyChanged(nameof(HasHiddenSoundApps));
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => Status.Length > 0;

    public string VersionText { get; } = T($"DeckHost {AppInfo.Version} on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");

    public string DataDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost");

    public string LogDirectory => Logging.LogDirectory;

    /// <summary>The developer's Buy Me a Coffee page.</summary>
    public const string DonateUrl = "https://buymeacoffee.com/Vman26";

    [RelayCommand]
    private void OpenDonate()
    {
        try
        {
            Process.Start(new ProcessStartInfo(DonateUrl) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status = T($"Couldn't open the browser; the page is {DonateUrl}.");
        }
    }

    [RelayCommand]
    private void OpenDataFolder() => Open(DataDirectory);

    [RelayCommand]
    private void OpenLogFolder() => Open(LogDirectory);

    private static void Open(string directory)
    {
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
    }

    private void Save()
    {
        // The update fields are the update view model's; keep what's stored.
        var settings = AppSettings.Load() with { StartMinimized = StartMinimized, CloseToTray = CloseToTray, ShowDebugPanel = ShowDebugPanel, DeviceSimulator = DeviceSimulator, WhenLocked = _whenLocked, LockBackground = LockBackground };
        try
        {
            AppSettings.Save(settings);
            Status = "Saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = T($"Could not save the settings: {ex.Message}");
        }

        Changed?.Invoke(settings);
    }
}
