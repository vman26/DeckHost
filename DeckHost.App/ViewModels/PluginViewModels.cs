using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Models;
using DeckHost.Core.Interfaces;
using DeckHost.Core.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DeckHost.App.ViewModels;

public class PluginActionGroupViewModel : ViewModelBase
{
    private bool _isExpanded;

    public PluginActionGroupViewModel(string pluginId, string pluginName, IEnumerable<ActionItemViewModel> actions, string? icon = null, bool isExpanded = false)
    {
        PluginId = pluginId;
        PluginName = pluginName;
        _isExpanded = isExpanded;
        foreach (var action in actions)
        {
            Actions.Add(action);
        }

        Icon = icon is null && Actions.Count > 0 ? Actions[0].Icon : ListIcon.From(icon, ListIcon.Neutral, Contracts.Icons.Apps);
    }

    /// <summary>The plugin's icon (its own, else its first action's).</summary>
    public ListIcon Icon { get; }

    public string PluginId { get; }

    public string PluginName { get; }

    public ObservableCollection<ActionItemViewModel> Actions { get; } = new();

    public string ActionCountLabel => Plural(Actions.Count, $"{Actions.Count} action", $"{Actions.Count} actions");

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }
}

/// <summary>
/// The Plugins page: the installed plugins as cards, the ones that come with DeckHost folded up below them, and
/// everything there is to do with a plugin (its page is <see cref="PluginPageViewModel"/>). <see cref="Store"/> is Discover.
/// It follows the catalog while a view shows it (<see cref="Attach"/>, <see cref="Detach"/>).
/// </summary>
public partial class PluginManagerViewModel : ViewModelBase
{
    private readonly PluginCatalog _catalog;
    private readonly IDeviceHostService _host;
    private string _statusMessage = string.Empty;
    private bool _statusIsError;

    private readonly DeviceSettingsService? _deviceSettings;
    private readonly MainViewModel? _main;
    private int _views;

    /// <summary>The list icon of a loaded plugin's first action that has one.</summary>
    internal string? FirstActionIcon(string pluginId) =>
        _catalog.EnabledApplicationPlugins.FirstOrDefault(plugin => string.Equals(plugin.Id, pluginId, StringComparison.OrdinalIgnoreCase))?
            .Actions.Select(static action => action.ListIcon).FirstOrDefault(static icon => !string.IsNullOrWhiteSpace(icon));

    public PluginManagerViewModel(PluginCatalog catalog, IDeviceHostService host, DeviceSettingsService? deviceSettings = null, PluginUpdatesViewModel? updates = null, MainViewModel? main = null, PluginStoreViewModel? store = null)
    {
        _catalog = catalog;
        _main = main;
        _host = host;
        _deviceSettings = deviceSettings;
        Updates = updates;
        Store = store ?? new PluginStoreViewModel(catalog);
        Store.StatusReported += ShowStatus;
        Refresh();
    }

    public PluginStoreViewModel Store { get; }

    /// <summary>Plugins that connect hardware (and the Web Deck): what DeckHost can talk to.</summary>
    public ObservableCollection<PluginEntryViewModel> DevicePlugins { get; } = [];

    /// <summary>Action plugins that ship with DeckHost.</summary>
    public ObservableCollection<PluginEntryViewModel> SystemPlugins { get; } = [];

    /// <summary>Action plugins the user installed (DeckHost, Stream Deck and OpenAction plugins).</summary>
    public ObservableCollection<PluginEntryViewModel> InstalledPlugins { get; } = [];

    /// <summary>The Devices page: the devices, their firmware and settings (they used to be listed here too).</summary>
    public DeviceManagerViewModel CreateDeviceManager() => new(_host, _deviceSettings);

    /// <summary>How many devices are listed, for the Devices… button.</summary>
    public string DevicesButtonLabel => _host.Devices.Count switch
    {
        0 => T("Devices…"),
        var count => Plural(count, $"{count} device…", $"{count} devices…"),
    };

    // ---------------------------------------------------------------- sections that fold up

    private const string SupportSection = "open:support";
    private const string MorePlacesSection = "open:more-places";

    // Both are closed until the user opens them; what they opened is remembered.
    private readonly HashSet<string> _opened = new(Platform.AppSettings.Load().CollapsedPluginSections ?? [], StringComparer.Ordinal);

    /// <summary>The plugins that come with DeckHost are shown; always while a search finds one of them.</summary>
    public bool SupportExpanded
    {
        get => _opened.Contains(SupportSection) || (IsSearching && SupportPlugins.Count > 0);
        set => SetOpened(SupportSection, value);
    }

    /// <summary>Discover's other ways to get plugins (GitHub, other stores, own sources) are shown.</summary>
    public bool MorePlacesExpanded
    {
        get => _opened.Contains(MorePlacesSection);
        set => SetOpened(MorePlacesSection, value);
    }

    public string SupportHeader => T($"Built in and device support ({SupportPlugins.Count})");

    private void SetOpened(string section, bool opened, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        // While searching the section is open for what was found; folding it then says nothing about the next time.
        if ((section == SupportSection && IsSearching) || !(opened ? _opened.Add(section) : _opened.Remove(section)))
        {
            return;
        }

        OnPropertyChanged(property);
        try
        {
            Platform.AppSettings.Save(Platform.AppSettings.Load() with { CollapsedPluginSections = [.. _opened.Order(StringComparer.Ordinal)] });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not remembered this time; the page still folds.
        }
    }

    // ---------------------------------------------------------------- Installed or Discover, and the search

    private bool _isDiscover;
    private string _searchText = string.Empty;

    /// <summary>Discover (the store) is shown instead of the installed plugins. Its catalogs are only read once it is.</summary>
    public bool IsDiscover
    {
        get => _isDiscover;
        set
        {
            if (SetProperty(ref _isDiscover, value))
            {
                OnPropertyChanged(nameof(IsInstalled));
                OnPropertyChanged(nameof(SearchPlaceholder));
                if (value)
                {
                    Store.SearchText = SearchText;
                    _ = Store.EnsureLoadedAsync();
                }
            }
        }
    }

    public bool IsInstalled
    {
        get => !IsDiscover;
        set => IsDiscover = !value;
    }

    /// <summary>One search for both: it stays when you go from Installed to Discover.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                if (IsDiscover)
                {
                    Store.SearchText = _searchText;
                }

                ShowMatches();
            }
        }
    }

    private bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    public string SearchPlaceholder => IsDiscover ? T("Search all plugins") : T("Search your plugins");

    /// <summary>The installed plugins that match the search.</summary>
    public ObservableCollection<PluginEntryViewModel> ShownPlugins { get; } = [];

    /// <summary>What comes with DeckHost and matches the search: its own actions, then what connects devices.</summary>
    public ObservableCollection<PluginEntryViewModel> SupportPlugins { get; } = [];

    public bool HasShownPlugins => ShownPlugins.Count > 0;

    /// <summary>The search found nothing that is installed: Discover may have it.</summary>
    public bool HasNoMatches => IsSearching && ShownPlugins.Count == 0 && SupportPlugins.Count == 0;

    public string NoMatchesText => T($"None of your plugins match “{SearchText.Trim()}”.");

    [RelayCommand]
    private void Discover() => IsDiscover = true;

    private void ShowMatches()
    {
        Fill(ShownPlugins, InstalledPlugins);
        Fill(SupportPlugins, SystemPlugins.Concat(DevicePlugins));
        OnPropertyChanged(nameof(HasShownPlugins));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(NoMatchesText));
        OnPropertyChanged(nameof(SupportHeader));
        OnPropertyChanged(nameof(SupportExpanded));

        void Fill(ObservableCollection<PluginEntryViewModel> shown, IEnumerable<PluginEntryViewModel> plugins)
        {
            shown.Clear();
            foreach (var plugin in plugins.Where(plugin => plugin.Matches(SearchText)))
            {
                shown.Add(plugin);
            }
        }
    }

    /// <summary>The plugin with this id, as it is now.</summary>
    internal PluginEntryViewModel? Find(string id) =>
        InstalledPlugins.Concat(SystemPlugins).Concat(DevicePlugins).FirstOrDefault(plugin => string.Equals(plugin.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The page of a plugin, or null when no plugin with that id is known.</summary>
    internal PluginPageViewModel? CreatePage(string id) => Find(id) is null ? null : new PluginPageViewModel(this, id, CreateDocs);

    private PluginDocsViewModel? CreateDocs(string id) => new PluginDocsService(_catalog).Create(id);

    /// <summary>The lists were made again: something about a plugin changed.</summary>
    internal event Action? Refreshed;

    public bool HasInstalledPlugins => InstalledPlugins.Count > 0;

    public bool HasNoInstalledPlugins => InstalledPlugins.Count == 0;

    public string InstallDirectory => _catalog.InstallDirectory;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    public string StreamDeckDirectory => _catalog.StreamDeckDirectory;

    public string LogDirectory => Platform.Logging.LogDirectory;

    public async Task InstallAsync(string packagePath)
    {
        await RunBusyAsync(
            T($"Installing {Path.GetFileName(packagePath)}…"),
            progress => _catalog.Install(packagePath, progress: progress, origin: "File"),
            entry => entry.Error is null
                ? T($"Installed {entry.Name} {entry.Version}. Its actions are in the action list now.{PermissionNote(entry)}")
                : T($"Installed {entry.Name}, but it can't run: {entry.Error}"));
    }

    /// <summary>What an installed DeckHost plugin declared it may do (Stream Deck plugins declare nothing).</summary>
    internal static string PermissionNote(PluginEntry entry) =>
        entry.Source == PluginCatalog.DeckHostSource && entry.Permissions is { Count: > 0 } ? " " + PluginPermissions.Describe(entry.Permissions) : string.Empty;

    internal async Task SetRunInOwnProcessAsync(PluginEntryViewModel plugin, bool ownProcess)
    {
        var ok = await RunBusyAsync<object?>(
            ownProcess ? T($"Moving {plugin.Name} to its own process…") : T($"Moving {plugin.Name} inside DeckHost…"),
            progress =>
            {
                _catalog.SetRunInOwnProcess(plugin.Id, ownProcess, progress);
                return null;
            },
            _ => ownProcess
                ? T($"{plugin.Name} runs in its own process again.")
                : T($"{plugin.Name} runs inside DeckHost now. Move it back if DeckHost becomes slow or unstable."),
            plugin);
        if (!ok)
        {
            Refresh();
        }
    }

    internal async Task RestartStoppedAsync(PluginEntryViewModel plugin) =>
        await RunBusyAsync<object?>(
            T($"Restarting {plugin.Name}…"),
            _ =>
            {
                _catalog.RestartStopped(plugin.Id);
                return null;
            },
            _ => T($"Restarted {plugin.Name}. Its keys come back by themselves."),
            plugin);

    internal async Task UseOfferedNodeAsync(PluginEntryViewModel plugin) =>
        await RunBusyAsync<object?>(
            T($"Restarting {plugin.Name}…"),
            _ =>
            {
                _catalog.UseOfferedNode(plugin.Id);
                return null;
            },
            _ => T($"{plugin.Name} now runs on Node.js {plugin.Entry.OfferedNode}. If it has to be downloaded first, that takes a moment."),
            plugin);

    internal async Task RollBackAsync(PluginEntryViewModel plugin)
    {
        await RunBusyAsync(
            T($"Going back to {plugin.Name} {plugin.Entry.PreviousVersion}…"),
            progress => _catalog.RollBack(plugin.Id, progress),
            entry => entry.Error is null
                ? T($"{entry.Name} is back at {entry.Version}. Use the same button to return to {entry.PreviousVersion}.")
                : T($"{entry.Name} {entry.Version} is back, but it can't run: {entry.Error}"),
            plugin);
    }

    /// <summary>Plugin updates (check, update one or all, automatic); null in tests.</summary>
    public PluginUpdatesViewModel? Updates { get; }

    public bool HasUpdatesPanel => Updates is not null;

    private void OnUpdatesChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>A view shows this: follow the catalog. Each call needs a <see cref="Detach"/>.</summary>
    public void Attach()
    {
        if (_views++ > 0)
        {
            return;
        }

        if (Updates is not null)
        {
            Updates.Changed += OnUpdatesChanged;
        }

        _catalog.Changed += OnCatalogChanged;
        _host.DevicesChanged += OnDevicesChanged;
        if (_main is not null)
        {
            _main.LayoutsChanged += OnLayoutsChanged;
        }

        Refresh();
        Store.RefreshInstalledState();
    }

    public void Detach()
    {
        if (_views == 0 || --_views > 0)
        {
            return;
        }

        if (_main is not null)
        {
            _main.LayoutsChanged -= OnLayoutsChanged;
        }

        if (Updates is not null)
        {
            Updates.Changed -= OnUpdatesChanged;
        }

        _catalog.Changed -= OnCatalogChanged;
        _host.DevicesChanged -= OnDevicesChanged;
    }

    [RelayCommand]
    private void OpenPluginFolder() => OpenFolder(Path.GetDirectoryName(_catalog.InstallDirectory)!);

    [RelayCommand]
    private void OpenStreamDeckFolder() => OpenFolder(StreamDeckDirectory);

    [RelayCommand]
    private void OpenLogFolder() => OpenFolder(LogDirectory);

    internal async Task SetEnabledAsync(PluginEntryViewModel plugin, bool enabled)
    {
        plugin.BusyText = enabled ? T("Enabling…") : T("Disabling…");
        var ok = await RunBusyAsync<object?>(
            plugin.BusyText,
            progress =>
            {
                _catalog.SetEnabled(plugin.Id, enabled, progress);
                return null;
            },
            _ => enabled ? T($"Enabled {plugin.Name}.") : T($"Disabled {plugin.Name}. Controls using it keep their mapping but do nothing until you enable it again."),
            plugin);
        if (!ok)
        {
            Refresh();
        }
    }

    internal async Task UninstallAsync(PluginEntryViewModel plugin)
    {
        await RunBusyAsync<object?>(
            T($"Uninstalling {plugin.Name}…"),
            progress =>
            {
                _catalog.Uninstall(plugin.Id, progress);
                return null;
            },
            _ => T($"Uninstalled {plugin.Name}. Controls that used it keep their mapping as unavailable."),
            plugin);
    }

    /// <summary>
    /// Runs slow catalog work on a background thread (so the window keeps responding) while the
    /// status line shows each step, e.g. "Stopping Discord…", "Removing files…".
    /// </summary>
    private async Task<bool> RunBusyAsync<T>(string startText, Func<IProgress<string>, T> work, Func<T, string> doneText, PluginEntryViewModel? plugin = null)
    {
        IsBusy = true;
        ShowStatus(startText, isError: false);
        if (plugin is not null)
        {
            plugin.BusyText = startText;
        }

        var progress = new Progress<string>(step =>
        {
            ShowStatus(step, isError: false);
            if (plugin is not null)
            {
                plugin.BusyText = step;
            }
        });

        try
        {
            var result = await Task.Run(() => work(progress));
            ShowStatus(doneText(result), isError: false);
            return true;
        }
        catch (PluginException ex)
        {
            ShowStatus(ex.Message, isError: true);
            return false;
        }
        finally
        {
            IsBusy = false;
            if (plugin is not null)
            {
                plugin.BusyText = string.Empty;
            }
        }
    }

    private bool _isBusy;

    /// <summary>True while an install, uninstall or enable/disable is running.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    }

    [RelayCommand]
    private void DismissStatus() => ShowStatus(string.Empty, isError: false);

    private void ShowStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }

    // The catalog raises Changed on whatever thread did the work.
    private void OnCatalogChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        Refresh();
        Store.RefreshInstalledState();
    });

    private void OnLayoutsChanged()
    {
        _uses = _main?.PluginUses();
        foreach (var plugin in InstalledPlugins.Concat(SystemPlugins))
        {
            plugin.UsesChanged();
        }
    }

    private IReadOnlyDictionary<string, int>? _uses;

    /// <summary>On how many controls (of every device, page and folder) a plugin's actions are; null when that isn't known.</summary>
    internal int? UsesOf(string pluginId) => _uses is null ? null : _uses.GetValueOrDefault(pluginId);

    private void OnDevicesChanged() => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(DevicesButtonLabel)));

    private void Refresh()
    {
        DevicePlugins.Clear();
        SystemPlugins.Clear();
        InstalledPlugins.Clear();
        _uses = _main?.PluginUses();
        var entries = _catalog.Entries;
        Store.RememberInstalledPlatforms(entries);
        foreach (var entry in entries)
        {
            if (entry.Kind == PluginKind.Device && entry.IsSystem)
            {
                // A part of DeckHost, not a plugin of its own: the OpenAction bridge (part of the Stream Deck plugin support)
                // shows the devices of the OpenAction device plugins, which are listed here themselves.
                continue;
            }

            (entry.Kind == PluginKind.Device ? DevicePlugins : entry.IsSystem ? SystemPlugins : InstalledPlugins).Add(new PluginEntryViewModel(this, entry));
        }

        OnPropertyChanged(nameof(HasInstalledPlugins));
        OnPropertyChanged(nameof(HasNoInstalledPlugins));
        ShowMatches();
        OnPropertyChanged(nameof(DevicesButtonLabel));
        Refreshed?.Invoke();
    }
}

public partial class PluginEntryViewModel : ViewModelBase
{
    private readonly PluginManagerViewModel _owner;
    private bool _isEnabled;

    public PluginEntryViewModel(PluginManagerViewModel owner, PluginEntry entry)
    {
        _owner = owner;
        Entry = entry;
        _isEnabled = entry.IsEnabled;
        _runsInOwnProcess = entry.RunsInOwnProcess ?? false;
    }

    public PluginEntry Entry { get; }

    public string Id => Entry.Id;

    /// <summary>
    /// The plugin's picture, as in the store: its own icon (Stream Deck manifest, plugin.json), the
    /// icon of a DeckHost system plugin or of its first action; null shows <see cref="Initials"/>.
    /// </summary>
    public ListIcon? Icon => _icon ??= IconSource() is { } source ? ListIcon.From(source, ListIcon.Neutral, Contracts.Icons.Apps) : null;

    private ListIcon? _icon;

    public bool HasIcon => Icon is not null;

    public string Initials => string.Concat(Entry.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(static word => char.ToUpperInvariant(word[0])));

    private string? IconSource() => Entry.IconPath ?? (Entry.Kind == PluginKind.Device ? Contracts.Icons.Chip : Entry.Id switch
    {
        SystemPlugins.SystemPluginSet.BuiltInPluginId => Contracts.Icons.Apps,
        SystemPlugins.SystemPluginSet.MediaPluginId => Contracts.Icons.PlayPause,
        SystemPlugins.SystemPluginSet.SystemControlsPluginId => Contracts.Icons.Keyboard,
        _ => _owner.FirstActionIcon(Entry.Id),
    });

    public string Name => T(Entry.Name);

    public string Version => $"v{Entry.Version}";

    /// <summary>A newer version in the store, found by the last update check.</summary>
    public PluginUpdate? Update => _owner.Updates?.For(Entry.Id);

    public bool HasUpdate => Update is not null;

    public string UpdateLabel => Update is { } update ? T($"Update to v{update.ToVersion}") : string.Empty;

    // ---------------------------------------------------------------- its card

    /// <summary>What there is to know at a glance: a problem first, then an update, then how much it is used.</summary>
    public string CardStatus =>
        IsBusy ? BusyText
        : !IsEnabled ? T("Turned off")
        : HasError ? T("Can't run")
        : Entry.LacksNode ? T("Node.js is missing")
        : HasStopped ? T("Stopped after a crash")
        : Entry.IsGettingNode ? T("Getting Node.js…")
        : Update is { } update ? T($"Update to {update.ToVersion} ready")
        : HasWarnings ? T("Needs a look")
        : IsDevicePlugin ? Version
        : _owner.UsesOf(Id) switch
        {
            null => Version,
            0 => T("Not used yet"),
            var uses => Plural(uses.Value, $"Used {uses.Value} time", $"Used {uses.Value} times"),
        };

    /// <summary>The status is about something to do (shown in the color of a warning).</summary>
    public bool NeedsAttention => IsIdle && IsEnabled && (HasError || HasStopped || HasUpdate || HasWarnings);

    public bool IsFine => !NeedsAttention;

    public bool OffersRestart => HasStopped;

    public bool OffersUpdate => HasUpdate && !HasStopped;

    /// <summary>Nothing more pressing: the card's button opens the plugin's page.</summary>
    public bool OffersOpen => !OffersRestart && !OffersUpdate;

    internal void UsesChanged() => OnPropertyChanged(nameof(CardStatus));

    /// <summary>Every word of the search is in its name, description, author or category.</summary>
    internal bool Matches(string? search) =>
        (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            new[] { Name, Description, Entry.Author, Entry.Id, Details }.Any(text => text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true));

    /// <summary>Connects devices (a device plugin) rather than adding actions.</summary>
    public bool IsDevicePlugin => Entry.Kind == PluginKind.Device;

    public string Details => string.Join(" · ", new[]
    {
        Entry.Kind == PluginKind.Device ? T("Device plugin") : Entry.Source == PluginCatalog.StreamDeckSource ? T("Stream Deck plugin") : T("Action plugin"),
        Entry.Author is null ? null : T($"by {Entry.Author}"),
        Entry.ActionCount is { } count ? Plural(count, $"{count} action", $"{count} actions") : null,
        Entry.Kind == PluginKind.Device ? null : T(PluginCategories.Resolve(Entry.Category, Entry.Name, Entry.Description, Entry.Id)),
        Entry.IsSystem ? null : SystemsText,
    }.Where(static part => part is not null));

    /// <summary>"for Windows · macOS" from its manifest; "systems not listed" for a Stream Deck plugin whose manifest names none.</summary>
    public string? SystemsText => Entry.Platforms is { } platforms
        ? T($"for {PluginPlatforms.Describe(platforms)}")
        : Entry.Source == PluginCatalog.StreamDeckSource ? T("systems not listed") : null;

    /// <summary>Where it came from: a store source, "File" or "Built into DeckHost".</summary>
    public string Origin => Entry.Kind == PluginKind.Device && Entry.IsSystem ? "Built into DeckHost" : Entry.Origin ?? "File";

    public string? InstallDirectory => Entry.InstallDirectory;

    public bool HasInstallDirectory => Entry.InstallDirectory is not null;

    private string _busyText = string.Empty;

    /// <summary>Current step while this plugin is being enabled, disabled or uninstalled.</summary>
    public string BusyText
    {
        get => _busyText;
        set
        {
            if (SetProperty(ref _busyText, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(CardStatus));
                OnPropertyChanged(nameof(NeedsAttention));
                OnPropertyChanged(nameof(IsFine));
            }
        }
    }

    public bool IsBusy => BusyText.Length > 0;

    public bool IsIdle => !IsBusy;

    [RelayCommand]
    private void OpenFolder()
    {
        if (Entry.InstallDirectory is { } directory && System.IO.Directory.Exists(directory))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
        }
    }

    public string Description => T(Entry.Description) ?? string.Empty;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Entry.Description);

    public string? Error => Entry.Error;

    public bool HasError => Entry.Error is not null;

    public bool IsSystem => Entry.IsSystem;

    public bool CanToggle => Entry.CanDisable;

    public bool IsLocked => !Entry.CanDisable;

    public string LockedReason => Entry.Kind == PluginKind.Device && Entry.IsSystem ? T("Always on") : T("Required");

    public bool CanUninstall => Entry.CanUninstall;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                OnPropertyChanged(nameof(ToggleLabel));
                _ = _owner.SetEnabledAsync(this, value);
            }
        }
    }

    public string ToggleLabel => IsEnabled ? T("Turn off") : T("Turn on");

    [RelayCommand]
    private void Toggle() => IsEnabled = !IsEnabled;

    /// <summary>Installs the update from the store.</summary>
    [RelayCommand]
    private void InstallUpdate()
    {
        if (Update is { } update)
        {
            _owner.Updates?.UpdateCommand.Execute(update);
        }
    }

    [RelayCommand]
    private Task Uninstall() => _owner.UninstallAsync(this);

    /// <summary>"It can use the network." for DeckHost plugins that declare permissions.</summary>
    public string PermissionsText => Entry.Source == PluginCatalog.DeckHostSource && !Entry.IsSystem && Entry.Kind != PluginKind.Device
        ? PluginPermissions.Describe(Entry.Permissions)
        : Entry.Source == PluginCatalog.StreamDeckSource ? T("Runs as its own program with your user's rights.") : string.Empty;

    public bool HasPermissionsText => PermissionsText.Length > 0;

    public string WarningsText => string.Join("\n", (Entry.Warnings ?? []).Select(static warning => "⚠ " + warning));

    public bool HasWarnings => Entry.Warnings is { Count: > 0 };

    public bool CanRollBack => Entry.PreviousVersion is not null;

    // ---------------------------------------------------------------- own process

    private bool _runsInOwnProcess;
    private bool _confirmingInProcess;

    /// <summary>A DeckHost plugin package: it can run in its own process or inside DeckHost.</summary>
    public bool CanChooseProcess => Entry.RunsInOwnProcess is not null && IsEnabled;

    /// <summary>
    /// Run in its own process (the default). Turning it off asks first (<see cref="ConfirmingInProcess"/>):
    /// inside DeckHost a plugin that crashes or hangs takes DeckHost and the devices with it.
    /// </summary>
    public bool RunsInOwnProcess
    {
        get => _runsInOwnProcess;
        set
        {
            if (value == _runsInOwnProcess)
            {
                return;
            }

            if (value)
            {
                ConfirmingInProcess = false;
                _runsInOwnProcess = true;
                OnPropertyChanged();
                _ = _owner.SetRunInOwnProcessAsync(this, ownProcess: true);
                return;
            }

            // Not yet: show the warning, keep the box ticked until confirmed.
            ConfirmingInProcess = true;
            OnPropertyChanged();
        }
    }

    public bool ConfirmingInProcess
    {
        get => _confirmingInProcess;
        private set => SetProperty(ref _confirmingInProcess, value);
    }

    public string InProcessWarning =>
        T($"Inside DeckHost, {Name} starts and draws a little faster, but if it crashes or hangs it takes DeckHost and your devices with it, " +
        $"and it can do everything DeckHost can. Only do this for a plugin you trust, or when its author asks you to.");

    public string ProcessStatus => Entry.ProcessStatus ?? string.Empty;

    public bool HasProcessStatus => ProcessStatus.Length > 0;

    /// <summary>A Stream Deck / OpenAction plugin: always its own process, so only the status is shown.</summary>
    public bool ShowsOnlyStatus => HasProcessStatus && !CanChooseProcess;

    [RelayCommand]
    private void ConfirmInProcess()
    {
        ConfirmingInProcess = false;
        _runsInOwnProcess = false;
        OnPropertyChanged(nameof(RunsInOwnProcess));
        _ = _owner.SetRunInOwnProcessAsync(this, ownProcess: false);
    }

    [RelayCommand]
    private void CancelInProcess()
    {
        ConfirmingInProcess = false;
        OnPropertyChanged(nameof(RunsInOwnProcess));
    }

    public string RollBackLabel => T($"Back to v{Entry.PreviousVersion}");

    /// <summary>Its process crashed so often that DeckHost stopped restarting it.</summary>
    /// <summary>It may need the older Node.js it was made for.</summary>
    public bool OffersNode => HasStopped && Entry.OfferedNode is not null;

    public string OfferedNodeLabel => StoppedPluginViewModel.NodeLabel(Entry.OfferedNode);

    public string OfferedNodeText => StoppedPluginViewModel.NodeText(Entry.OfferedNode);

    [RelayCommand]
    private Task UseOfferedNode() => _owner.UseOfferedNodeAsync(this);

    /// <summary>Why it stopped, for its page (<see cref="ProcessStatus"/>, further down, has the details).</summary>
    public string StoppedText => Entry.LacksNode
        ? T("It runs on Node.js, which DeckHost couldn't download.")
        : T("It crashed several times in a row, so DeckHost stopped restarting it. Its log may say why.");

    public bool HasStopped => Entry is { HasStopped: true, IsEnabled: true };

    [RelayCommand]
    private Task RestartStopped() => _owner.RestartStoppedAsync(this);

    [RelayCommand]
    private Task RollBack() => _owner.RollBackAsync(this);
}

public sealed class DeviceInfoViewModel(DeviceDefinition device, string? status, bool hasSettings = false, bool hasFirmware = false, DeviceFirmwareInfo? firmware = null)
{
    public DeviceDefinition Device => device;

    /// <summary>The device plugin offers settings (vibration, brightness, idle screen, ...).</summary>
    public bool HasSettings => hasSettings;

    public string Id => device.Id;

    public string Name => device.Name;

    public string State => device.IsConnected ? T("Connected") : T("Not connected");

    public bool IsConnected => device.IsConnected;

    public string Detail => T(device.Detail) ?? T(status) ?? (hasFirmware
        ? T("Plug in the device to read its serial number and firmware version.")
        : device.IsConnected ? T("Connected.") : T("Not connected."));

    /// <summary>
    /// What the device's own plugin says about its firmware (the version, and why it can't be
    /// updated here, or that Settings… can); empty for devices without firmware, like the Web Deck.
    /// </summary>
    public string FirmwareText => firmware is null
        ? string.Empty
        : T($"Firmware {firmware.Version}. ") + (firmware.CanUpdate ? T("Updates: Settings… → Firmware.") : firmware.Detail ?? T("DeckHost can't update it."));

    public bool HasFirmwareText => FirmwareText.Length > 0;

    /// <summary>Maker and model from the device's descriptor: "MiraBox StreamDock N4 Pro · USB".</summary>
    public string IdentityText => device.Identity is { } identity
        ? string.Join(" · ", new[] { string.Join(' ', new[] { identity.Manufacturer, identity.Model }.Where(static part => !string.IsNullOrWhiteSpace(part))), T(identity.Connection) }
            .Where(static part => !string.IsNullOrWhiteSpace(part)))
        : string.Empty;

    public bool HasIdentityText => IdentityText.Length > 0;

    /// <summary>What the device can do, from its descriptor: "Screens · Touch · RGB lights".</summary>
    public string CapabilitiesText => DescribeCapabilities(device.Capabilities);

    public bool HasCapabilitiesText => CapabilitiesText.Length > 0;

    internal static string DescribeCapabilities(DeviceCapabilities capabilities) => string.Join(" · ", new (DeviceCapabilities Flag, string Text)[]
    {
        (DeviceCapabilities.Images, T("Screens")),
        (DeviceCapabilities.AnimatedImages, T("Animations on the device")),
        (DeviceCapabilities.Touch, T("Touch")),
        (DeviceCapabilities.MultiTouch, T("Multi-touch")),
        (DeviceCapabilities.Brightness, T("Brightness")),
        (DeviceCapabilities.RgbLights, T("RGB lights")),
        (DeviceCapabilities.Haptics, T("Vibration")),
        (DeviceCapabilities.Backdrop, T("Screen background")),
        (DeviceCapabilities.Firmware, T("Firmware info")),
    }.Where(item => capabilities.HasFlag(item.Flag)).Select(static item => item.Text));
}
