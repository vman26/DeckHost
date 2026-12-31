using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Interfaces;

namespace DeckHost.App.ViewModels;

/// <summary>What the welcome guide is at.</summary>
public enum GuideStep
{
    /// <summary>The device: found, or help when it isn't.</summary>
    Device,

    /// <summary>The programs the user uses most, on its keys.</summary>
    Programs,

    /// <summary>Something useful on it (Ready-made, or a Stream Deck profile).</summary>
    Start,

    /// <summary>Where the actions are, and the ways to put one on the device.</summary>
    Actions,

    /// <summary>Changing one key.</summary>
    Key,

    /// <summary>Ask DeckHost, for who wants an AI to do it.</summary>
    Ask,

    /// <summary>Starting with the computer, the tray, updates and the look.</summary>
    Preferences,
}

/// <summary>
/// The welcome guide, shown on the first start (and from More → Show tips) as a card over the real window: the device,
/// the programs the user uses, something useful on it, the actions, changing one key, Ask DeckHost, and a few preferences. What it points at is the real thing, so what the user
/// does there stays. The main window lights up the part each step is about (<c>MainWindow.Guide.cs</c>).
/// </summary>
public sealed partial class WelcomeViewModel : ViewModelBase
{
    public const int StepCount = 7;

    /// <summary>The MiraBox plugin always lists its N4 Pro (so profiles can be made for it), even when none was ever plugged in.</summary>
    internal const string AlwaysListedDeviceId = "mirabox.n4pro";

    internal const string WebDeckId = "web.deck";
    private const string WebSharing = "sharing";
    private const string WebSharingNetwork = "network";
    private const string WebQrCode = "qr-code";

    private readonly MainViewModel? _main;
    private readonly IDeviceHostService? _host;
    private readonly UpdateViewModel? _updates;
    private readonly DeviceSettingsService? _deviceSettings;
    private readonly HashSet<string> _connectedHardware = new(StringComparer.OrdinalIgnoreCase);
    private GuideStep _step;
    private bool _watching;
    private bool _firstRefresh = true;
    private string _foundMessage = string.Empty;
    private string _noDeviceStatus = string.Empty;
    private string _preferencesStatus = string.Empty;
    private string _commandsStatus = string.Empty;
    private bool _startAtLogin;
    private bool _offerCrashReports;
    private bool _keepRunningInTray;
    private DeviceSetupAdvice _advice;

    public WelcomeViewModel(MainViewModel? main = null, IDeviceHostService? host = null, UpdateViewModel? updates = null, DeviceSettingsService? deviceSettings = null)
        : this(main, host, updates, deviceSettings, UsedPrograms.Find)
    {
    }

    /// <param name="findPrograms">Finds the programs the user uses most; called on a background thread.</param>
    internal WelcomeViewModel(MainViewModel? main, IDeviceHostService? host, UpdateViewModel? updates, DeviceSettingsService? deviceSettings, Func<IReadOnlyList<UsedProgram>> findPrograms)
    {
        _findPrograms = findPrograms;
        _main = main;
        _host = host;
        _updates = updates;
        _deviceSettings = deviceSettings;
        var settings = AppSettings.Load();
        _startAtLogin = AppSettings.CanStartAtLogin && AppSettings.IsStartAtLoginEnabled();
        _offerCrashReports = settings.OfferCrashReports;
        _keepRunningInTray = settings.KeepsRunningInTray;
        _advice = DeviceSetupHelp.Advise(new DeviceSetupFacts(ThisSystem));
        RefreshDevices();
    }

    /// <summary>Raised when the guide is finished or skipped.</summary>
    public event EventHandler? Finished;

    /// <summary>Raised for Add a USB device: the main window opens the device creator.</summary>
    public event EventHandler? DeviceCreatorRequested;

    /// <summary>Raised for Open a deck on this screen: the main window shows the desktop deck.</summary>
    public event EventHandler? DesktopDeckRequested;

    /// <summary>Raised for Try the simulator (after it was allowed in the settings): the main window starts a simulator window.</summary>
    public event EventHandler? SimulatorRequested;

    /// <summary>Raised for Import from the Stream Deck or StreamDock app: the main window asks for the file and shows what is in it.</summary>
    public event EventHandler? ImportRequested;

    [RelayCommand]
    private void Import() => ImportRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void AddUsbDevice() => DeviceCreatorRequested?.Invoke(this, EventArgs.Empty);

    public GuideStep Step
    {
        get => _step;
        private set
        {
            if (SetProperty(ref _step, value))
            {
                foreach (var name in new[] { nameof(IsDeviceStep), nameof(IsProgramsStep), nameof(IsStartStep), nameof(IsActionsStep), nameof(IsKeyStep), nameof(IsAskStep), nameof(IsPreferencesStep), nameof(CanGoBack), nameof(NextLabel), nameof(StepText), nameof(Title), nameof(Text) })
                {
                    OnPropertyChanged(name);
                }

                if (IsProgramsStep)
                {
                    LookForPrograms();
                }
            }
        }
    }

    public bool IsDeviceStep => Step == GuideStep.Device;

    public bool IsProgramsStep => Step == GuideStep.Programs;

    public bool IsStartStep => Step == GuideStep.Start;

    public bool IsActionsStep => Step == GuideStep.Actions;

    public bool IsKeyStep => Step == GuideStep.Key;

    public bool IsAskStep => Step == GuideStep.Ask;

    public bool IsPreferencesStep => Step == GuideStep.Preferences;

    public bool CanGoBack => Step > GuideStep.Device;

    public string NextLabel => IsPreferencesStep ? T("Done") : T("Next");

    public string StepText => T($"{(int)Step + 1} of {StepCount}");

    public string Title => Step switch
    {
        GuideStep.Device => T("Welcome to DeckHost"),
        GuideStep.Programs => T("Put your programs on it"),
        GuideStep.Start => T("Start with something useful"),
        GuideStep.Actions => T("Put an action on a key"),
        GuideStep.Key => HasSelectedControl ? T("This is its Setup") : T("Click a key"),
        GuideStep.Ask => T("Or just ask (optional)"),
        _ => T("The last few things"),
    };

    /// <summary>What to do in this step, in a line or two.</summary>
    public string Text => Step switch
    {
        GuideStep.Device => HasConnectedDevice ? T("Your device is ready. Everything you set up here works on it right away.")
            : T("Plug your device in and it shows up here. You can set everything up without it too."),
        GuideStep.Programs => T("Each program you tick gets a key that starts it. These are the ones you use most."),
        GuideStep.Start => T("Click Media, Streaming or Work on the device, or look on the right what is in them. Not what you want? Undo, or pick another."),
        GuideStep.Actions => T("Everything a key or knob can do is under Actions, next to Setup. Open a group and pick one:"),
        GuideStep.Key => HasSelectedControl
            ? T("What it does and how it looks: each change shows on the device right away. Press twice and Hold can each do something else, in one step or several.")
            : T("Try it on the device here. Its settings then open on the right."),
        GuideStep.Ask => T("Say what you want in your own words, such as \"Put media controls on the empty keys\", and an AI sets it up while you watch."),
        _ => T("Everything else is in Settings, and Show tips under More brings this guide back."),
    };

    private bool HasSelectedControl => _main?.HasEditor == true;

    private void OnMainChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HasEditor) && IsKeyStep)
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Text));
        }
    }

    // ---------------------------------------------------------------- devices

    public IReadOnlyList<WelcomeDevice> Devices { get; private set; } = [];

    public bool HasDevices => Devices.Count > 0;

    public bool HasConnectedDevice => Devices.Any(static device => device.IsConnected && !device.IsVirtual);

    public bool ShowNoDeviceHelp => !HasConnectedDevice;

    /// <summary>"Found your …" once a device was plugged in while the guide is open.</summary>
    public string FoundMessage
    {
        get => _foundMessage;
        private set
        {
            if (SetProperty(ref _foundMessage, value))
            {
                OnPropertyChanged(nameof(HasFoundMessage));
            }
        }
    }

    public bool HasFoundMessage => FoundMessage.Length > 0;

    /// <summary>What to do when the device isn't found, for this system (what DeckHost found out).</summary>
    public string DeviceHelp => _advice.Text;

    /// <summary>Whether the help names something that keeps the device from working (shown more prominently).</summary>
    public bool DeviceHelpIsProblem => _advice.IsProblem;

    /// <summary>Terminal commands for the help (Linux), or empty.</summary>
    public string HelpCommands => _advice.Commands ?? string.Empty;

    public bool HasHelpCommands => _advice.Commands is not null;

    public bool HasHelpDocs => _advice.DocsPath is not null;

    /// <summary>After Copy: whether the commands went to the clipboard.</summary>
    public string CommandsStatus
    {
        get => _commandsStatus;
        private set
        {
            if (SetProperty(ref _commandsStatus, value))
            {
                OnPropertyChanged(nameof(HasCommandsStatus));
            }
        }
    }

    public bool HasCommandsStatus => CommandsStatus.Length > 0;

    /// <summary>What happened after a no-device button (Use my phone, Try the simulator).</summary>
    public string NoDeviceStatus
    {
        get => _noDeviceStatus;
        private set
        {
            if (SetProperty(ref _noDeviceStatus, value))
            {
                OnPropertyChanged(nameof(HasNoDeviceStatus));
            }
        }
    }

    public bool HasNoDeviceStatus => NoDeviceStatus.Length > 0;

    /// <summary>The view copied the commands (or couldn't).</summary>
    public void CommandsCopied(bool copied) =>
        CommandsStatus = copied ? T("Copied. Paste them into a terminal.") : T("Couldn't copy: select the commands and copy them by hand.");

    [RelayCommand]
    private void OpenHelpDocs() => OpenUrl(SupportViewModel.DocumentationUrl + (_advice.DocsPath ?? string.Empty));

    /// <summary>Starts following the device list and what is selected (while the guide is shown).</summary>
    public void StartWatching()
    {
        if (_watching)
        {
            return;
        }

        _watching = true;
        if (_main is not null)
        {
            _main.PropertyChanged += OnMainChanged;
            _main.LayoutsChanged += RefreshPrograms;
        }

        if (_host is not null)
        {
            _host.DevicesChanged += OnDevicesChanged;
            RefreshDevices();
        }
    }

    /// <summary>Stops following them (the guide ended).</summary>
    public void StopWatching()
    {
        if (!_watching)
        {
            return;
        }

        _watching = false;
        if (_main is not null)
        {
            _main.PropertyChanged -= OnMainChanged;
            _main.LayoutsChanged -= RefreshPrograms;
        }

        if (_host is not null)
        {
            _host.DevicesChanged -= OnDevicesChanged;
        }
    }

    // Raised on a host thread.
    private void OnDevicesChanged() => Dispatcher.UIThread.Post(RefreshDevices);

    [RelayCommand]
    private void RefreshDevices()
    {
        var all = (_host?.Devices ?? []).ToList();
        Devices = [.. VisibleDevices(all, id => _main?.HasBindingsFor(id) == true).Select(static device => new WelcomeDevice(
            device.Id,
            device.Name,
            device.IsConnected,
            IsVirtual(device.Id)))];
        var found = NewlyConnected(_connectedHardware, all);
        _connectedHardware.Clear();
        _connectedHardware.UnionWith(all.Where(static device => device.IsConnected && !IsVirtual(device.Id)).Select(static device => device.Id));
        if (found is not null && !_firstRefresh)
        {
            FoundMessage = T($"Found your {found.Name}.");
        }

        _firstRefresh = false;
        OnPropertyChanged(nameof(Devices));
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasConnectedDevice));
        OnPropertyChanged(nameof(ShowNoDeviceHelp));
        OnPropertyChanged(nameof(Text));
        if (ShowNoDeviceHelp)
        {
            _ = RefreshAdviceAsync();
        }
    }

    private async Task RefreshAdviceAsync()
    {
        DeviceSetupFacts facts;
        try
        {
            facts = await Task.Run(DeviceSetupHelp.Gather);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
        }

        _advice = DeviceSetupHelp.Advise(facts);
        foreach (var name in new[] { nameof(DeviceHelp), nameof(DeviceHelpIsProblem), nameof(HelpCommands), nameof(HasHelpCommands), nameof(HasHelpDocs) })
        {
            OnPropertyChanged(name);
        }
    }

    private static HelpSystem ThisSystem => OperatingSystem.IsLinux() ? HelpSystem.Linux : OperatingSystem.IsMacOS() ? HelpSystem.MacOS : HelpSystem.Windows;

    /// <summary>A device on screen only (the Web Deck, a simulator window), not hardware.</summary>
    internal static bool IsVirtual(string deviceId) =>
        deviceId.StartsWith("web.", StringComparison.OrdinalIgnoreCase) || deviceId.StartsWith("simulator.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The devices the guide lists (pure): all but the always-listed N4 Pro while it isn't plugged in
    /// and nothing was ever set up for it (no one has one, as far as DeckHost knows).
    /// </summary>
    internal static IReadOnlyList<DeviceDefinition> VisibleDevices(IEnumerable<DeviceDefinition> devices, Func<string, bool> hasBindings) =>
        [.. devices.Where(device => device.IsConnected
            || !string.Equals(device.Id, AlwaysListedDeviceId, StringComparison.OrdinalIgnoreCase)
            || hasBindings(device.Id))];

    /// <summary>The first hardware device that is connected now but wasn't among <paramref name="connectedBefore"/> (pure).</summary>
    internal static DeviceDefinition? NewlyConnected(IReadOnlySet<string> connectedBefore, IEnumerable<DeviceDefinition> devices) =>
        devices.FirstOrDefault(device => device.IsConnected && !IsVirtual(device.Id) && !connectedBefore.Contains(device.Id));

    /// <summary>
    /// The device the guide fills (pure): the edited one when it is plugged-in hardware, else
    /// the first plugged-in hardware device; null when there is none (the edited device stays).
    /// </summary>
    internal static DeviceDefinition? PickStarterTarget(IEnumerable<DeviceDefinition> devices, string? editedDeviceId)
    {
        var hardware = devices.Where(static device => device.IsConnected && !IsVirtual(device.Id)).ToList();
        return hardware.FirstOrDefault(device => string.Equals(device.Id, editedDeviceId, StringComparison.OrdinalIgnoreCase)) ?? hardware.FirstOrDefault();
    }

    [RelayCommand]
    private void OpenDesktopDeck() => DesktopDeckRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Use my phone: turns on the Web Deck's sharing with phones and opens its QR code.</summary>
    [RelayCommand]
    private async Task UsePhoneAsync()
    {
        if (_deviceSettings?.SettingsPlugin(WebDeckId) is not { } plugin)
        {
            NoDeviceStatus = T("Open Settings, choose the Web Deck and turn on sharing with phones. Its QR code opens the deck on your phone.");
            return;
        }

        NoDeviceStatus = T("Turning on the Web Deck for phones…");
        try
        {
            NoDeviceStatus = await Task.Run(() =>
            {
                var settings = plugin.GetDeviceSettings(WebDeckId);
                if (settings.Get(WebSharing) != WebSharingNetwork && plugin.ApplyDeviceSettings(WebDeckId, settings.With(WebSharing, WebSharingNetwork)) is { } error)
                {
                    return error;
                }

                var opened = plugin is IDeviceSettingActions actions ? actions.RunSettingAction(WebDeckId, WebQrCode) : T("The Web Deck is shared now: its address is in its Device settings.");
                return T($"The Web Deck is shared with phones on this network. {opened} Scan it with your phone's camera.");
            });
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            NoDeviceStatus = T($"Couldn't turn on the Web Deck: {ex.Message}");
        }
    }

    /// <summary>Try the simulator: allows simulator windows (DeckHost settings → Developer) and starts one.</summary>
    [RelayCommand]
    private void TrySimulator()
    {
        var settings = AppSettings.Load();
        if (!settings.DeviceSimulator)
        {
            try
            {
                AppSettingsViewModel.SaveAndAnnounce(settings with { DeviceSimulator = true });
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                NoDeviceStatus = T($"Couldn't turn on the simulator: {ex.Message}");
                return;
            }
        }

        SimulatorRequested?.Invoke(this, EventArgs.Empty);
        NoDeviceStatus = T("A simulator window opens: pick a model there, and it shows up here as a device. (DeckHost settings → Developer turns it off.)");
    }

    /// <summary>The device the guide goes on with: plugged-in hardware first.</summary>
    private DeviceDefinition? Target => PickStarterTarget(_host?.Devices ?? [], _main?.SelectedDevice?.Id);

    // ---------------------------------------------------------------- preferences

    /// <summary>What went wrong with one of these settings, or empty.</summary>
    public string PreferencesStatus
    {
        get => _preferencesStatus;
        private set
        {
            if (SetProperty(ref _preferencesStatus, value))
            {
                OnPropertyChanged(nameof(HasPreferencesStatus));
            }
        }
    }

    public bool HasPreferencesStatus => PreferencesStatus.Length > 0;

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
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                PreferencesStatus = T($"Could not change the start-up entry: {ex.Message}");
            }
        }
    }

    /// <summary>Closing the window keeps DeckHost running in the tray (DeckHost settings has the same switch).</summary>
    public bool KeepRunningInTray
    {
        get => _keepRunningInTray;
        set
        {
            if (!SetProperty(ref _keepRunningInTray, value))
            {
                return;
            }

            try
            {
                AppSettingsViewModel.SaveAndAnnounce(AppSettings.Load() with { CloseToTray = value });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException)
            {
                PreferencesStatus = T($"Could not save the setting: {ex.Message}");
            }
        }
    }

    /// <summary>The hint under the tray switch (Linux desktops may have no tray).</summary>
    public string TrayHint => OperatingSystem.IsLinux()
        ? T("Your device keeps working without the window; the tray icon brings it back. Some Linux desktops (plain GNOME) have no tray: leave this off there.")
        : OperatingSystem.IsMacOS()
            ? T("Your device keeps working without the window; the menu bar icon brings it back or quits DeckHost.")
            : T("Your device keeps working without the window; the tray icon brings it back or quits DeckHost.");

    public bool HasUpdates => _updates is not null;

    public bool CheckForUpdates
    {
        get => _updates?.CheckAutomatically ?? AppSettings.Load().CheckForUpdates;
        set
        {
            if (_updates is not null)
            {
                _updates.CheckAutomatically = value;
            }
            else
            {
                AppSettings.Save(AppSettings.Load() with { CheckForUpdates = value });
            }

            OnPropertyChanged();
        }
    }

    /// <summary>The look, as in DeckHost settings (applies at once).</summary>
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

    public bool OfferCrashReports
    {
        get => _offerCrashReports;
        set
        {
            if (SetProperty(ref _offerCrashReports, value))
            {
                AppSettings.Save(AppSettings.Load() with { OfferCrashReports = value });
            }
        }
    }

    [RelayCommand]
    private void OpenDocumentation() => OpenUrl(SupportViewModel.DocumentationUrl);

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            CommandsStatus = T($"Couldn't open the browser; the page is {url}.");
        }
    }

    // ---------------------------------------------------------------- navigation

    [RelayCommand]
    private void Next()
    {
        if (IsPreferencesStep)
        {
            Finish();
            return;
        }

        if (IsDeviceStep)
        {
            RefreshDevices();
            _main?.SwitchToDeviceForStarter(Target);
        }

        Step++;
    }

    [RelayCommand]
    private void Back()
    {
        if (CanGoBack)
        {
            Step--;
        }
    }

    [RelayCommand]
    private void Finish()
    {
        StopWatching();
        AppSettings.Save(AppSettings.Load() with { WelcomeShown = true });
        Finished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether the guide should open by itself (the first start).</summary>
    public static bool ShouldShow() => !AppSettings.Load().WelcomeShown;
}

/// <summary>A device in the welcome guide.</summary>
public sealed record WelcomeDevice(string Id, string Name, bool IsConnected, bool IsVirtual)
{
    public string State => IsVirtual ? (IsConnected ? T("on") : Id.StartsWith("web.", StringComparison.OrdinalIgnoreCase) ? T("off: turn it on in Device settings") : T("off")) : IsConnected ? T("connected") : T("not connected");

    public string Dot => IsConnected ? "●" : "○";

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => $"{Name}, {State}";
}
