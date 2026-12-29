using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Profiles;
using DeckHost.Core.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.ViewModels;

/// <summary>Whether DeckHost can install a missing plugin, and if not, why.</summary>
public enum MissingPluginState
{
    /// <summary>The store is being read.</summary>
    Checking,

    /// <summary>The store has a download that may run here.</summary>
    Installable,

    Installed,

    /// <summary>Paid: the user buys it and installs the file.</summary>
    Paid,

    /// <summary>Made for other systems only.</summary>
    OtherSystem,

    /// <summary>The store lists it, but without a file to download.</summary>
    NoDownload,

    /// <summary>The whole store was read and doesn't list it.</summary>
    NotInStore,

    /// <summary>The store, or a part of it, couldn't be read.</summary>
    Unchecked,

    /// <summary>The store has it, but this run installs no plugins (safe mode).</summary>
    InstallsOff,
}

/// <summary>
/// After a Stream Deck profile import: the plugins it uses that aren't installed, each with its store entry (by plugin
/// UUID, which is the Elgato archive's and OpenAction's id) and an Install button, or "Not in the store" with a search
/// link. Without the store (offline) the plugins are still listed, by the name or id the profile gives.
/// </summary>
public partial class MissingPluginsViewModel : ViewModelBase
{
    private const string MarketplaceSearchUrl = "https://marketplace.elgato.com/stream-deck/plugins?search=";
    private static readonly Lazy<HttpClient> Http = new(PluginStore.CreateHttpClient);

    private readonly PluginCatalog? _catalog;
    private readonly Func<CancellationToken, Task<(IReadOnlyList<StoreEntry> Entries, IReadOnlyList<string> Errors)>> _loadStore;
    private readonly Func<StoreEntry, IProgress<double>, Task<string>> _download;
    private string _storeStatus = string.Empty;
    private bool _isLoadingStore;
    private int _generation;
    private bool _isInstallingAll;
    private string _installSummary = string.Empty;

    /// <param name="catalog">Where plugins are installed; null lists the plugins without installing (tests, previews).</param>
    /// <param name="loadStore">Reads the store catalogs; DeckHost's store sources when null.</param>
    /// <param name="download">Downloads an entry's package and returns its path; the store's download when null.</param>
    public MissingPluginsViewModel(
        PluginCatalog? catalog,
        Func<CancellationToken, Task<(IReadOnlyList<StoreEntry> Entries, IReadOnlyList<string> Errors)>>? loadStore = null,
        Func<StoreEntry, IProgress<double>, Task<string>>? download = null)
    {
        _catalog = catalog;
        _loadStore = loadStore ?? (token => CreateStore().LoadAsync(token));
        _download = download ?? ((entry, progress) => CreateStore().DownloadAsync(entry, Path.Combine(Path.GetTempPath(), "DeckHost", "downloads"), progress, CancellationToken.None));
    }

    public ObservableCollection<MissingPluginItemViewModel> Items { get; } = [];

    public bool HasItems => Items.Count > 0;

    public string Title => Items.Count == 1
        ? T("This profile uses 1 plugin you don't have")
        : T($"This profile uses {Items.Count} plugins you don't have");

    /// <summary>"DeckHost can install 2 of these 4. 1 is paid, 1 isn't in the store."; empty while the store is read.</summary>
    public string Summary
    {
        get
        {
            if (Items.Count == 0 || Items.Any(static item => item.State == MissingPluginState.Checking))
            {
                return string.Empty;
            }

            var installed = Count(MissingPluginState.Installed);
            var installable = Count(MissingPluginState.Installable);
            var open = Items.Count - installed;
            if (open == 0)
            {
                return Items.Count == 1 ? "It's installed." : $"All {Items.Count} are installed.";
            }

            string[] others =
            [
                .. Part(MissingPluginState.Paid, "is paid", "are paid"),
                .. Part(MissingPluginState.OtherSystem, $"doesn't run on {ThisSystem}", $"don't run on {ThisSystem}"),
                .. Part(MissingPluginState.NoDownload, "has no download", "have no download"),
                .. Part(MissingPluginState.NotInStore, "isn't in the store", "aren't in the store"),
                .. Part(MissingPluginState.Unchecked, "couldn't be checked", "couldn't be checked"),
                .. Part(MissingPluginState.InstallsOff, "can't be installed in safe mode", "can't be installed in safe mode"),
            ];
            return (installed > 0 ? $"{installed} installed. " : string.Empty)
                + (installable == 0 ? "DeckHost can't install " + (open == 1 ? installed > 0 ? "the other one" : "this one" : installed > 0 ? "any of the others" : "any of these")
                    : installable == open ? open == 1 ? "DeckHost can install the plugin" : $"DeckHost can install all {open}"
                    : $"DeckHost can install {installable} of {(installed > 0 ? "the other" : "these")} {open}")
                + (others.Length > 0 ? $": {string.Join(", ", others)}." : ".");

            int Count(MissingPluginState state) => Items.Count(item => item.State == state);

            IEnumerable<string> Part(MissingPluginState state, string one, string many) =>
                Count(state) is var count and > 0 ? [$"{count} {(count == 1 ? one : many)}"] : [];
        }
    }

    public bool HasSummary => Summary.Length > 0;

    internal static string ThisSystem => PluginPlatforms.DisplayName(PluginPlatforms.Current);

    /// <summary>What <b>Install all</b> did, or is doing.</summary>
    public string InstallSummary
    {
        get => _installSummary;
        private set
        {
            if (SetProperty(ref _installSummary, value))
            {
                OnPropertyChanged(nameof(HasInstallSummary));
            }
        }
    }

    public bool HasInstallSummary => InstallSummary.Length > 0;

    private int InstallableCount => Items.Count(static item => item.State == MissingPluginState.Installable);

    /// <summary>With one plugin its own Install button is enough.</summary>
    public bool ShowInstallAll => _isInstallingAll || InstallableCount > 1;

    /// <summary>Says how many it installs when that isn't the whole list.</summary>
    public string InstallAllLabel => InstallableCount == Items.Count ? "Install all" : $"Install all {InstallableCount} available";

    private bool CanInstallAll() => !_isInstallingAll && InstallableCount > 0 && !Items.Any(static item => item.IsInstalling);

    /// <summary>Installs every plugin DeckHost can install, one after the other; one that fails doesn't stop the rest.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallAll))]
    private async Task InstallAllAsync()
    {
        var generation = _generation;
        var items = Items.Where(static item => item.State == MissingPluginState.Installable).ToList();
        var failed = new List<string>();
        _isInstallingAll = true;
        OnItemsChanged();
        try
        {
            for (var index = 0; index < items.Count && generation == _generation; index++)
            {
                // An earlier download may have brought this one along (the same plugin under another id).
                if (items[index].State != MissingPluginState.Installable)
                {
                    continue;
                }

                InstallSummary = $"Installing {index + 1} of {items.Count}: {items[index].Name}…";
                if (!await InstallAsync(items[index]))
                {
                    failed.Add(items[index].Name);
                }
            }
        }
        finally
        {
            _isInstallingAll = false;
            if (generation == _generation)
            {
                InstallSummary = failed.Count == 0 ? string.Empty : $"These need another look, the reason is below: {string.Join(", ", failed)}.";
            }

            OnItemsChanged();
        }
    }

    /// <summary>A plugin's state changed: what the list says as a whole follows.</summary>
    internal void OnItemsChanged()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(ShowInstallAll));
        OnPropertyChanged(nameof(InstallAllLabel));
        InstallAllCommand.NotifyCanExecuteChanged();
        foreach (var item in Items)
        {
            item.InstallCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>While Install all runs, the single Install buttons wait.</summary>
    internal bool IsInstallingAll => _isInstallingAll;

    /// <summary>The ones DeckHost can install first, each group under its heading.</summary>
    private void GroupItems()
    {
        MissingPluginItemViewModel[] ordered = [.. Items.OrderBy(static item => item.State is MissingPluginState.Installable or MissingPluginState.Installed ? 0 : 1)];
        for (var index = 0; index < ordered.Length; index++)
        {
            Items.Move(Items.IndexOf(ordered[index]), index);
        }

        string? previous = null;
        foreach (var item in Items)
        {
            var heading = item.State switch
            {
                MissingPluginState.Installable or MissingPluginState.Installed => "DeckHost can install",
                MissingPluginState.Unchecked => "Not checked yet",
                _ => "DeckHost can't install",
            };
            item.Heading = heading == previous || Items.Count == 1 ? string.Empty : heading;
            previous = heading;
        }
    }

    /// <summary>Loading the store, or why it couldn't be read.</summary>
    public string StoreStatus
    {
        get => _storeStatus;
        private set
        {
            if (SetProperty(ref _storeStatus, value))
            {
                OnPropertyChanged(nameof(HasStoreStatus));
            }
        }
    }

    public bool HasStoreStatus => StoreStatus.Length > 0;

    public bool IsLoadingStore
    {
        get => _isLoadingStore;
        private set
        {
            if (SetProperty(ref _isLoadingStore, value))
            {
                RetryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>The ids of the installed plugins (none without a catalog).</summary>
    public IEnumerable<string> InstalledPluginIds => _catalog?.Entries.Select(static entry => entry.Id) ?? [];

    /// <summary>Lists <paramref name="plugins"/> (replacing what was shown) and looks them up in the store.</summary>
    public Task ShowAsync(IReadOnlyList<MissingPlugin> plugins)
    {
        _generation++;
        Items.Clear();
        foreach (var plugin in plugins)
        {
            Items.Add(new MissingPluginItemViewModel(this, plugin));
        }

        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(Title));
        StoreStatus = string.Empty;
        InstallSummary = string.Empty;
        OnItemsChanged();
        return Items.Count > 0 ? LookUpAsync() : Task.CompletedTask;
    }

    [RelayCommand]
    private void Dismiss()
    {
        _generation++;
        Items.Clear();
        StoreStatus = string.Empty;
        InstallSummary = string.Empty;
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(Title));
        OnItemsChanged();
    }

    private bool CanRetry() => !IsLoadingStore;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => LookUpAsync();

    private async Task LookUpAsync()
    {
        var generation = _generation;
        IsLoadingStore = true;
        StoreStatus = T("Looking for them in the plugin store…");
        try
        {
            var (entries, errors) = await Task.Run(() => _loadStore(CancellationToken.None));
            if (generation != _generation)
            {
                return;
            }

            foreach (var item in Items)
            {
                item.SetStoreEntry(FindInStore(item.Plugin, entries), wholeStoreRead: errors.Count == 0);
            }

            GroupItems();
            OnItemsChanged();
            StoreStatus = errors.Count == 0 ? string.Empty
                : entries.Count == 0 ? T($"The plugin store couldn't be reached ({errors[0]}). Try again when you're online.")
                : Items.Any(static item => item.State == MissingPluginState.Unchecked) ? T($"A part of the plugin store couldn't be reached ({errors[0]}).")
                : string.Empty;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            if (generation == _generation)
            {
                foreach (var item in Items)
                {
                    item.SetStoreEntry(item.Entry, wholeStoreRead: false);
                }

                GroupItems();
                OnItemsChanged();
                StoreStatus = T($"The plugin store couldn't be reached ({ex.Message}). Try again when you're online.");
            }
        }
        finally
        {
            IsLoadingStore = false;
        }
    }

    /// <summary>
    /// The store's entry for a missing plugin: the one with its id, else the one whose id is the longest prefix of one of its
    /// action UUIDs (<c>com.elgato.discord</c> for <c>com.elgato.discord.voice.mute</c>). One that can be downloaded wins a tie.
    /// </summary>
    internal static StoreEntry? FindInStore(MissingPlugin plugin, IEnumerable<StoreEntry> entries) =>
        entries
            .Where(entry => entry.Id.Length > 0 &&
                            (entry.Id.Equals(plugin.Id, StringComparison.OrdinalIgnoreCase) ||
                             plugin.ActionUuids.Any(action => action.StartsWith(entry.Id + ".", StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(entry => entry.Id.Equals(plugin.Id, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(static entry => entry.Id.Length)
            .ThenByDescending(static entry => entry.DownloadUrl is not null)
            .FirstOrDefault();

    /// <summary>Downloads and installs one plugin; false when it failed or can't run (the item says why).</summary>
    internal async Task<bool> InstallAsync(MissingPluginItemViewModel item)
    {
        if (item.Entry is not { } entry || _catalog is null)
        {
            return false;
        }

        item.IsInstalling = true;
        OnItemsChanged();
        item.Progress = T("Downloading…");
        string? package = null;
        try
        {
            var progress = new Progress<double>(fraction => item.Progress = fraction < 0 ? T("Downloading…") : T($"Downloading {fraction:P0}"));
            package = await Task.Run(() => _download(entry, progress));
            item.Progress = T("Installing…");
            var installed = await Task.Run(() => _catalog.Install(package, entry.Id, null, entry.Source));
            var message = installed.Error is null
                ? T("Installed. Its keys work again by themselves; you may have to sign in to its account.")
                : T($"Installed, but it can't run: {installed.Error}");
            foreach (var same in Items.Where(other => other.Entry?.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase) == true).Append(item).Distinct().ToList())
            {
                same.MarkInstalled(message);
            }

            return installed.Error is null;
        }
        catch (Exception ex) when (ex is PluginException or HttpRequestException or IOException or TaskCanceledException or InvalidDataException or InvalidOperationException)
        {
            item.Progress = T($"Could not install: {ex.Message}");
            return false;
        }
        finally
        {
            item.IsInstalling = false;
            OnItemsChanged();
            if (package is not null)
            {
                try
                {
                    File.Delete(package);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>Off without a catalog (tests, previews) and in safe mode.</summary>
    internal bool CanInstallPlugins => _catalog is { LoadsExtraPlugins: true };

    internal static void OpenUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https")
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }
    }

    internal static string SearchUrl(string text) => MarketplaceSearchUrl + Uri.EscapeDataString(text);

    private static PluginStore CreateStore() => new(Http.Value) { DeckHostCatalogUrls = PluginStoreViewModel.LoadCatalogUrls() };
}

/// <summary>One plugin an imported profile needs.</summary>
public partial class MissingPluginItemViewModel : ViewModelBase
{
    private readonly MissingPluginsViewModel _owner;
    private StoreEntry? _entry;
    private bool _looked;
    private bool _wholeStoreRead;
    private string _heading = string.Empty;
    private bool _isInstalling;
    private bool _isInstalled;
    private string _progress = string.Empty;

    public MissingPluginItemViewModel(MissingPluginsViewModel owner, MissingPlugin plugin)
    {
        _owner = owner;
        Plugin = plugin;
    }

    public MissingPlugin Plugin { get; }

    /// <summary>The store's entry, once the store was read and lists it.</summary>
    public StoreEntry? Entry => _entry;

    /// <summary>The store's name, else the profile's, else the plugin id.</summary>
    public string Name => _entry?.Name ?? Plugin.Name ?? Plugin.Id;

    public string Id => Plugin.Id;

    public string Details => (Plural(Plugin.ActionUuids.Count, $"{Plugin.ActionUuids.Count} action", $"{Plugin.ActionUuids.Count} actions"))
        + (_entry is { } entry ? $" · {entry.Source}" + (entry.Author is { Length: > 0 } author ? T($" · by {author}") : string.Empty) : string.Empty);

    public bool IsInStore => _entry is not null;

    public MissingPluginState State =>
        IsInstalled ? MissingPluginState.Installed
        : !_looked ? MissingPluginState.Checking
        : _entry is not { } entry ? _wholeStoreRead ? MissingPluginState.NotInStore : MissingPluginState.Unchecked
        : RunsElsewhere ? MissingPluginState.OtherSystem
        : IsPaid ? MissingPluginState.Paid
        : entry.DownloadUrl is null && entry.RepositoryUrl is null ? MissingPluginState.NoDownload
        : !_owner.CanInstallPlugins ? MissingPluginState.InstallsOff
        : MissingPluginState.Installable;

    /// <summary>Whether DeckHost can install it, and what to do when it can't; empty while the store is read.</summary>
    public string StatusText => State switch
    {
        MissingPluginState.Installable when _entry?.Platforms is null => T($"In the store, which doesn't say whether it runs on {MissingPluginsViewModel.ThisSystem}."),
        MissingPluginState.Installable => T($"In the store, runs on {MissingPluginsViewModel.ThisSystem}."),
        MissingPluginState.Paid => _entry?.Price is { Length: > 0 } price ? T($"Paid ({price}): buy it from its maker, then {InstallTheFile}") : T($"Paid: buy it from its maker, then {InstallTheFile}"),
        MissingPluginState.OtherSystem => T($"Made for {PluginPlatforms.List(_entry!.Platforms!)} only: it doesn't run on this computer."),
        MissingPluginState.NoDownload => T($"The store lists it without a download. If you get the file from its maker, {InstallTheFile}"),
        MissingPluginState.NotInStore => T($"Not in the store. Look for “{Plugin.Name ?? Plugin.Id}” on the Elgato Marketplace. If you get a file there, {InstallTheFile}. If that file is locked to Elgato's app, use the author's own download."),
        MissingPluginState.Unchecked => T("Not checked: the store couldn't be read completely."),
        MissingPluginState.InstallsOff => T("In the store, but DeckHost is in safe mode and installs no plugins. Restart it normally first."),
        _ => string.Empty,
    };

    private static string InstallTheFile => T("install it with Plugins → Install plugin…");

    public bool HasStatusText => StatusText.Length > 0;

    /// <summary>Above the first plugin of a group: what DeckHost can install, or can't.</summary>
    public string Heading
    {
        get => _heading;
        internal set
        {
            if (SetProperty(ref _heading, value))
            {
                OnPropertyChanged(nameof(HasHeading));
            }
        }
    }

    public bool HasHeading => Heading.Length > 0;

    /// <summary>Search… looks for it on the Marketplace.</summary>
    public bool ShowSearch => State is MissingPluginState.NotInStore or MissingPluginState.NoDownload;

    /// <summary>A paid plugin: Buy opens its page.</summary>
    public bool IsPaid => _entry is { PurchaseUrl: not null, DownloadUrl: null };

    /// <summary>Made for other systems only (when the store knows).</summary>
    public bool RunsElsewhere => PluginPlatforms.RunsOn(_entry?.Platforms, PluginPlatforms.Current) == false;

    public bool ShowInstall => State == MissingPluginState.Installable;

    public bool ShowBuy => State == MissingPluginState.Paid;

    public bool IsInstalling
    {
        get => _isInstalling;
        internal set
        {
            if (SetProperty(ref _isInstalling, value))
            {
                InstallCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsInstalled
    {
        get => _isInstalled;
        private set
        {
            if (SetProperty(ref _isInstalled, value))
            {
                OnPropertyChanged(string.Empty);
            }
        }
    }

    public string Progress
    {
        get => _progress;
        internal set
        {
            if (SetProperty(ref _progress, value))
            {
                OnPropertyChanged(nameof(HasProgress));
            }
        }
    }

    public bool HasProgress => Progress.Length > 0;

    internal void SetStoreEntry(StoreEntry? entry, bool wholeStoreRead)
    {
        _wholeStoreRead = wholeStoreRead;
        _entry = entry;
        _looked = true;
        OnPropertyChanged(string.Empty);
        InstallCommand.NotifyCanExecuteChanged();
    }

    internal void MarkInstalled(string message)
    {
        IsInstalled = true;
        Progress = message;
    }

    private bool CanInstall() => ShowInstall && !IsInstalling && !_owner.IsInstallingAll;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task InstallAsync() => _owner.InstallAsync(this);

    [RelayCommand]
    private void Buy() => MissingPluginsViewModel.OpenUrl(_entry?.PurchaseUrl ?? _entry?.StorePageUrl);

    [RelayCommand]
    private void Search() => MissingPluginsViewModel.OpenUrl(MissingPluginsViewModel.SearchUrl(Plugin.Name ?? Plugin.Id));
}
