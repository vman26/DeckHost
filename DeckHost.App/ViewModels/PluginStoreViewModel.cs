using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Core.Plugins;
using DeckHost.Core.Rendering;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.ViewModels;

/// <summary>
/// One overview of DeckHost plugins (catalogs, installed packages, system plugins), the OpenAction
/// catalog and the community archive of Elgato plugins, with filters. Downloads and installs run
/// in the background and report progress per plugin.
/// </summary>
public partial class PluginStoreViewModel : ViewModelBase
{
    public const string AllSources = "All sources";
    public const string AllCategories = "All categories";
    public const string AllStatuses = "All";
    public const string InstalledStatus = "Installed";
    public const string NotInstalledStatus = "Not installed";
    public const string Uncategorized = "Uncategorized";

    /// <summary>Every plugin, whatever systems it is made for.</summary>
    public const string AnySystem = "Any system";

    /// <summary>Plugins made for this system, and the ones whose systems nobody listed (the default).</summary>
    public static string WorksHereSystem { get; } = T($"Works on {PluginPlatforms.DisplayName(PluginPlatforms.Current)}");

    /// <summary>Only the plugins known to be made for this system.</summary>
    public static string ListedHereSystem { get; } = T($"Made for {PluginPlatforms.DisplayName(PluginPlatforms.Current)}");

    private static readonly HttpClient Http = PluginStore.CreateHttpClient();
    private static readonly HttpClient MediaHttp = CreateMediaClient();
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "store.json");

    private readonly PluginCatalog _catalog;
    private readonly PluginStore _store = new(Http);
    /// <summary>Icons and READMEs, shared with the plugin documentation pages (one cache).</summary>
    internal static StoreMedia SharedMedia { get; } = new(MediaHttp);

    private readonly StoreMedia _media = SharedMedia;
    private readonly List<StoreItemViewModel> _all = [];
    private string _searchText = string.Empty;
    private string _selectedSource = AllSources;
    private string _selectedCategory = AllCategories;
    private string _selectedStatus = AllStatuses;
    private string _selectedSystem = WorksHereSystem;
    private bool _isLoading;
    private bool _loaded;
    private string _summary = string.Empty;
    private string _catalogUrlsText;

    private readonly LearnedPlatforms _learned;

    /// <param name="learned">What installed plugins' manifests said about their systems; DeckHost's file when null.</param>
    public PluginStoreViewModel(PluginCatalog catalog, LearnedPlatforms? learned = null)
    {
        _catalog = catalog;
        _learned = learned ?? new LearnedPlatforms(LearnedPlatforms.DefaultPath);
        _store.DeckHostCatalogUrls = LoadCatalogUrls();
        _catalogUrlsText = string.Join(Environment.NewLine, _store.DeckHostCatalogUrls);
    }

    /// <summary>
    /// The plugin stores of the ecosystems DeckHost runs plugins from, to browse in the browser:
    /// a plugin downloaded there installs with From a file.
    /// </summary>
    public IReadOnlyList<PluginDocsLink> OtherStores { get; } =
    [
        new("Elgato Marketplace", "https://marketplace.elgato.com/stream-deck/plugins"),
        new("MiraBox Space", "https://space.mirabox.net/"),
        new("OpenAction", "https://openactionapi.github.io/plugins/"),
    ];

    private string _gitHubUrl = string.Empty;
    private bool _isInstallingFromGitHub;

    /// <summary>A GitHub repository to install a plugin from (its newest release's plugin file).</summary>
    public string GitHubUrl
    {
        get => _gitHubUrl;
        set
        {
            if (SetProperty(ref _gitHubUrl, value))
            {
                InstallFromGitHubCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsInstallingFromGitHub
    {
        get => _isInstallingFromGitHub;
        private set
        {
            if (SetProperty(ref _isInstallingFromGitHub, value))
            {
                InstallFromGitHubCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool CanInstallFromGitHub() => !IsInstallingFromGitHub && GitHubLocation.Parse(GitHubUrl) is not null;

    /// <summary>Installs the plugin file of a GitHub repository's newest release (checked against GitHub's sha256).</summary>
    [RelayCommand(CanExecute = nameof(CanInstallFromGitHub))]
    private async Task InstallFromGitHubAsync()
    {
        IsInstallingFromGitHub = true;
        string? package = null;
        try
        {
            StatusReported?.Invoke(T("Looking for the newest release on GitHub…"), false);
            var entry = await Task.Run(() => _store.FromGitHubAsync(GitHubUrl));
            StatusReported?.Invoke(T($"Downloading {entry.Name} {entry.Version}…"), false);
            package = await Task.Run(() => _store.DownloadAsync(entry, Path.Combine(Path.GetTempPath(), "DeckHost", "downloads"), null, CancellationToken.None));
            var installed = await Task.Run(() => _catalog.Install(package, entry.Id, null, PluginStore.GitHubSource));
            StatusReported?.Invoke(
                installed.Error is null
                    ? T($"Installed {installed.Name} {installed.Version} from GitHub. Its actions are in the action list now.")
                    : T($"Installed {installed.Name}, but it can't run: {installed.Error}"),
                installed.Error is not null);
            GitHubUrl = string.Empty;
        }
        catch (Exception ex) when (ex is PluginException or HttpRequestException or IOException or TaskCanceledException or InvalidDataException)
        {
            StatusReported?.Invoke(T($"Could not install from GitHub: {ex.Message}"), true);
        }
        finally
        {
            IsInstallingFromGitHub = false;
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

    [RelayCommand]
    private static void OpenStore(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https")
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    /// <summary>Icons and READMEs of the listed plugins.</summary>
    internal StoreMedia Media => _media;

    /// <summary>Reports install results to the Plugins page's status line.</summary>
    public event Action<string, bool>? StatusReported;

    /// <summary>The plugins shown: the first <see cref="Shown"/> matches.</summary>
    public BulkObservableCollection<StoreItemViewModel> Items { get; } = [];

    /// <summary>How many cards a page of results has; <see cref="ShowMore"/> adds another page.</summary>
    internal const int PageSize = 40;

    private int _limit = PageSize;
    private int _matchCount;
    private System.Threading.CancellationTokenSource? _filterDelay;

    /// <summary>How long typing has to pause before the list is filtered (zero: at once, for tests).</summary>
    internal TimeSpan SearchDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>What the catalogs say, instead of asking them (for tests).</summary>
    internal Func<Task<(IReadOnlyList<StoreEntry> Entries, IReadOnlyList<string> Errors)>>? LoadCatalogs { get; set; }

    /// <summary>How many plugins match the search and filters.</summary>
    public int MatchCount
    {
        get => _matchCount;
        private set
        {
            if (SetProperty(ref _matchCount, value))
            {
                OnPropertyChanged(nameof(HasMore));
                OnPropertyChanged(nameof(ShowMoreLabel));
                OnPropertyChanged(nameof(MatchText));
            }
        }
    }

    public bool HasMore => MatchCount > Items.Count;

    public string MatchText => Plural(MatchCount, $"{MatchCount} matching", $"{MatchCount} matching");

    public string ShowMoreLabel => T($"Show more ({MatchCount - Items.Count} more)");

    [RelayCommand]
    private void ShowMore()
    {
        _limit += PageSize;
        ApplyFilter(keepLimit: true);
    }

    public IReadOnlyList<string> Sources { get; } =
        [AllSources, PluginStore.DeckHostSource, PluginStore.OpenActionSource, PluginStore.ElgatoArchiveSource];

    public ObservableCollection<string> Categories { get; } = [AllCategories];

    public IReadOnlyList<string> Statuses { get; } = [AllStatuses, InstalledStatus, NotInstalledStatus];

    /// <summary>Which systems' plugins to show: those that work here (made for it, or not listed), only those made for it, or all.</summary>
    public IReadOnlyList<string> Systems { get; } = [WorksHereSystem, ListedHereSystem, AnySystem];

    public string SelectedSystem
    {
        get => _selectedSystem;
        set
        {
            if (SetProperty(ref _selectedSystem, value ?? WorksHereSystem))
            {
                ApplyFilter();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ScheduleFilter();
            }
        }
    }

    public string SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (SetProperty(ref _selectedSource, value ?? AllSources))
            {
                ApplyFilter();
            }
        }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            // The list of choices is being made again: the box has nothing selected for a moment.
            if (value is not null && SetProperty(ref _selectedCategory, value))
            {
                ApplyFilter();
            }
        }
    }

    public string SelectedStatus
    {
        get => _selectedStatus;
        set
        {
            if (SetProperty(ref _selectedStatus, value ?? AllStatuses))
            {
                ApplyFilter();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>DeckHost catalog URLs, one per line.</summary>
    public string CatalogUrlsText
    {
        get => _catalogUrlsText;
        set => SetProperty(ref _catalogUrlsText, value);
    }

    public async Task EnsureLoadedAsync()
    {
        if (!_loaded)
        {
            await RefreshAsync();
        }
    }

    /// <summary>Updates the Installed badges after something was installed or removed elsewhere.</summary>
    public void RefreshInstalledState()
    {
        if (!_loaded)
        {
            return;
        }

        foreach (var item in _all)
        {
            item.IsInstalled = _catalog.IsInstalled(item.Entry.Id);
        }

        MergeInstalledPlugins();
        RefreshCategories();
        ApplyFilter();
    }

    [RelayCommand]
    private async Task SaveCatalogUrlsAsync()
    {
        var urls = CatalogUrlsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static url => url.Trim('"'))
            .Where(static url => (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file") || Path.IsPathFullyQualified(url))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _store.DeckHostCatalogUrls = urls;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            await File.WriteAllTextAsync(SettingsPath, JsonSerializer.Serialize(new StoreSettings(urls), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException ex)
        {
            StatusReported?.Invoke(T($"Could not save the catalog list: {ex.Message}"), true);
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        Summary = T("Loading the plugin catalogs…");
        try
        {
            var (entries, errors) = await Task.Run(() => LoadCatalogs is null ? _store.LoadAsync(CancellationToken.None) : LoadCatalogs());
            _all.Clear();
            foreach (var entry in entries.OrderBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                _all.Add(new StoreItemViewModel(this, entry, _catalog.IsInstalled(entry.Id)) { LearnedPlatforms = _learned.For(entry.Id) });
            }

            // Plugins installed before DeckHost recorded where they came from get their store source.
            var origins = _all
                .Where(static item => item.Entry.Source is PluginStore.OpenActionSource or PluginStore.ElgatoArchiveSource)
                .Select(static item => (item.Entry.Id, item.Entry.Source))
                .ToList();
            await Task.Run(() => _catalog.RecordUnknownOrigins(origins));

            MergeInstalledPlugins();
            RefreshCategories();
            _loaded = true;
            ApplyFilter();

            var deckHostCount = _all.Count(static item => item.Entry.Source.StartsWith(PluginStore.DeckHostSource, StringComparison.Ordinal));
            Summary = T($"{_all.Count} plugins ({deckHostCount} DeckHost).")
                + (errors.Count == 0 ? string.Empty : T($" Could not load: {string.Join("; ", errors)}"));
        }
        finally
        {
            IsLoading = false;
        }
    }

    internal async Task InstallAsync(StoreItemViewModel item)
    {
        item.IsInstalling = true;
        item.Progress = T("Downloading…");
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "DeckHost", "downloads");
        string? package = null;

        // Progress callbacks arrive on background threads; marshal them to the UI.
        var downloadProgress = new Progress<double>(fraction => item.Progress = fraction < 0 ? T("Downloading…") : T($"Downloading {fraction:P0}"));
        var stepProgress = new Progress<string>(step => item.Progress = step);
        try
        {
            package = await Task.Run(() => _store.DownloadAsync(item.Entry, downloadDirectory, downloadProgress, CancellationToken.None));
            var installed = await Task.Run(() => _catalog.Install(package, item.Entry.Id, stepProgress, item.Entry.Source));
            item.IsInstalled = true;
            item.CanUninstall = installed.CanUninstall;
            Learn(item, installed.Platforms);
            StatusReported?.Invoke(
                installed.Error is null
                    ? T($"Installed {installed.Name}. Its actions are in the action list now.")
                    : T($"Installed {installed.Name}, but it can't run: {installed.Error}"),
                installed.Error is not null);
        }
        catch (Exception ex) when (ex is PluginException or HttpRequestException or IOException or TaskCanceledException or InvalidDataException)
        {
            StatusReported?.Invoke(T($"Could not install {item.Entry.Name}: {ex.Message}"), true);
        }
        finally
        {
            item.IsInstalling = false;
            item.Progress = string.Empty;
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

    internal static List<string> LoadCatalogUrls()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<StoreSettings>(File.ReadAllText(SettingsPath))?.CatalogUrls?.ToList() ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Installed plugins that no catalog lists (DeckHost packages, files) are added; for the ones a catalog
    /// lists, what the installed manifest knows (category, icon, systems) and whether it can be uninstalled here.
    /// </summary>
    private void MergeInstalledPlugins()
    {
        var entries = _catalog.Entries;
        foreach (var item in _all)
        {
            item.CanUninstall = entries.Any(entry => entry.CanUninstall && string.Equals(entry.Id, item.Entry.Id, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var installed in entries)
        {
            var existing = _all.FirstOrDefault(item => string.Equals(item.Entry.Id, installed.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                // The installed manifest knows the category, the icon and the systems even when the catalog doesn't.
                existing.InstalledCategory = installed.Category;
                existing.InstalledIconPath = installed.IconPath;
                Learn(existing, installed.Platforms);
                continue;
            }

            // What comes with DeckHost is under Installed; there is nothing to discover about it.
            if (installed.Kind != PluginKind.Application || installed.IsSystem)
            {
                continue;
            }

            var source = installed.Source == PluginCatalog.StreamDeckSource ? $"Stream Deck ({installed.Origin})" : PluginStore.DeckHostSource;
            _all.Add(new StoreItemViewModel(
                this,
                new StoreEntry(installed.Id, installed.Name, installed.Author, installed.Description, source, installed.Version, installed.IconPath, null, null,
                    PluginCategories.Resolve(installed.Category, installed.Name, installed.Description, installed.Id))
                {
                    Platforms = installed.Platforms,
                },
                isInstalled: true)
            {
                CanUninstall = installed.CanUninstall,
            });
        }
    }

    /// <summary>
    /// Keeps what the installed plugins' manifests say about their systems (also for plugins installed from a file), so the
    /// store shows them for entries whose catalog doesn't say, now and after they are uninstalled.
    /// </summary>
    public void RememberInstalledPlatforms(IEnumerable<PluginEntry> installed)
    {
        foreach (var entry in installed)
        {
            if (!entry.IsSystem && entry.Platforms is { } platforms && _learned.Learn(entry.Id, platforms))
            {
                if (_all.FirstOrDefault(item => string.Equals(item.Entry.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) is { } item)
                {
                    item.LearnedPlatforms = _learned.For(entry.Id);
                }
            }
        }
    }

    /// <summary>Keeps what an installed plugin's manifest says about its systems, for when its catalog doesn't say.</summary>
    private void Learn(StoreItemViewModel item, IReadOnlyList<string>? platforms)
    {
        if (platforms is null)
        {
            return;
        }

        _learned.Learn(item.Entry.Id, platforms);
        item.LearnedPlatforms = _learned.For(item.Entry.Id);
    }

    /// <summary>Uninstalls a plugin from the store (after the item asked); its mappings stay, as from the Installed tab.</summary>
    internal async Task UninstallAsync(StoreItemViewModel item)
    {
        item.IsInstalling = true;
        item.Progress = T("Uninstalling…");
        var stepProgress = new Progress<string>(step => item.Progress = step);
        try
        {
            await Task.Run(() => _catalog.Uninstall(item.Entry.Id, stepProgress));
            item.IsInstalled = false;
            item.CanUninstall = false;
            StatusReported?.Invoke(T($"Uninstalled {item.Entry.Name}. Controls that used it keep their mapping as unavailable."), false);
        }
        catch (PluginException ex)
        {
            StatusReported?.Invoke(T($"Could not uninstall {item.Entry.Name}: {ex.Message}"), true);
        }
        finally
        {
            item.IsInstalling = false;
            item.Progress = string.Empty;
        }
    }

    private void RefreshCategories()
    {
        var categories = _all.Select(static item => item.Category).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

        // Changed in place: emptying the list makes the box that shows it lose its choice.
        for (var index = Categories.Count - 1; index > 0; index--)
        {
            if (!categories.Contains(Categories[index]))
            {
                Categories.RemoveAt(index);
            }
        }

        for (var index = 0; index < categories.Count; index++)
        {
            if (Categories.Count <= index + 1 || Categories[index + 1] != categories[index])
            {
                Categories.Insert(index + 1, categories[index]);
            }
        }

        if (!Categories.Contains(SelectedCategory))
        {
            _selectedCategory = AllCategories;
        }

        OnPropertyChanged(nameof(SelectedCategory));
    }

    /// <summary>Filters after typing has paused, so each keystroke doesn't rebuild the list.</summary>
    private void ScheduleFilter()
    {
        _filterDelay?.Cancel();
        if (SearchDelay <= TimeSpan.Zero)
        {
            ApplyFilter();
            return;
        }

        var delay = _filterDelay = new System.Threading.CancellationTokenSource();
        _ = Task.Delay(SearchDelay, delay.Token).ContinueWith(
            task =>
            {
                if (!task.IsCanceled)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyFilter());
                }
            },
            TaskScheduler.Default);
    }

    private void ApplyFilter(bool keepLimit = false)
    {
        _filterDelay?.Cancel();
        if (!keepLimit)
        {
            _limit = PageSize;
        }

        var matches = Filter(_all, SearchText, SelectedSource, SelectedCategory, SelectedStatus, SelectedSystem);
        MatchCount = matches.Count;
        Items.ReplaceAll(matches.Take(_limit));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(ShowMoreLabel));
    }

    /// <summary>
    /// The plugins matching the source, category, status, systems and search: every word of the search must
    /// be in the name, author, description or id (ordinal, ignoring case, on a key built once per plugin).
    /// An installed plugin is always shown under its status, so it can be found whatever it was made for.
    /// </summary>
    internal static List<StoreItemViewModel> Filter(IEnumerable<StoreItemViewModel> items, string search, string source, string category, string status, string system = AnySystem)
    {
        var terms = (search ?? string.Empty).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(static term => term.ToLowerInvariant()).ToArray();
        var matches = new List<StoreItemViewModel>();
        foreach (var item in items)
        {
            if ((source == AllSources || item.Entry.Source.StartsWith(source, StringComparison.Ordinal)) &&
                (category == AllCategories || string.Equals(item.Category, category, StringComparison.CurrentCultureIgnoreCase)) &&
                (status == AllStatuses || (status == InstalledStatus) == item.IsInstalled) &&
                MatchesSystem(item, system) &&
                terms.All(term => item.SearchKey.Contains(term, StringComparison.Ordinal)))
            {
                matches.Add(item);
            }
        }

        return matches;
    }

    private static bool MatchesSystem(StoreItemViewModel item, string system) =>
        system == AnySystem || item.IsInstalled || item.RunsHere is true || (system == WorksHereSystem && item.RunsHere is null);

    private static HttpClient CreateMediaClient()
    {
        var client = PluginStore.CreateHttpClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }

    private sealed record StoreSettings(IReadOnlyList<string>? CatalogUrls);
}

public partial class StoreItemViewModel : ViewModelBase
{
    private readonly PluginStoreViewModel _owner;
    private bool _isInstalled;
    private bool _isInstalling;
    private string _progress = string.Empty;
    private string? _installedCategory;
    private string? _installedIconPath;
    private Bitmap? _icon;
    private bool _iconRequested;
    private bool _readmeRequested;
    private bool _isLoadingReadme;
    private StoreReadme? _readme;
    private string _readmeStatus = string.Empty;

    public StoreItemViewModel(PluginStoreViewModel owner, StoreEntry entry, bool isInstalled)
    {
        _owner = owner;
        Entry = entry;
        _isInstalled = isInstalled;
    }

    public StoreEntry Entry { get; }

    private string? _searchKey;

    /// <summary>Name, author, description and id in lower case, built once, for the search.</summary>
    internal string SearchKey => _searchKey ??= string.Join('\n', Entry.Name, Entry.Author, Entry.Description, Entry.Id).ToLowerInvariant();

    public string Name => Entry.Name;

    public string Initials => string.Concat(Entry.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(static word => char.ToUpperInvariant(word[0])));

    /// <summary>The installed plugin's own category (its manifest) wins over the one derived for the store.</summary>
    public string Category => _installedCategory ?? Entry.Category ?? PluginCategories.Other;

    public string? InstalledCategory
    {
        get => _installedCategory;
        set
        {
            _installedCategory = value;
            OnPropertyChanged(nameof(Category));
        }
    }

    /// <summary>The installed plugin's own icon, for when the catalog has none.</summary>
    public string? InstalledIconPath
    {
        get => _installedIconPath;
        set => _installedIconPath = value;
    }

    /// <summary>The plugin's icon, downloaded (and cached) the first time the list shows it.</summary>
    public Bitmap? Icon
    {
        get
        {
            if (!_iconRequested)
            {
                _iconRequested = true;
                _ = LoadIconAsync();
            }

            return _icon;
        }
    }

    public bool HasIcon => _icon is not null;

    /// <summary>Loads images for the README.</summary>
    public Func<string, Task<byte[]?>> ImageLoader => url => _owner.Media.GetImageAsync(url);

    /// <summary>Its page is shown: gets the README, the first time.</summary>
    public void ShowDetails()
    {
        if (!_readmeRequested)
        {
            _readmeRequested = true;
            _ = LoadReadmeAsync();
        }
    }

    public bool IsLoadingReadme
    {
        get => _isLoadingReadme;
        private set => SetProperty(ref _isLoadingReadme, value);
    }

    public string? ReadmeMarkdown => _readme?.Markdown;

    public Uri? ReadmeImageBase => _readme?.ImageBase;

    public Uri? ReadmeLinkBase => _readme?.LinkBase;

    public bool HasReadme => _readme is not null;

    /// <summary>"Loading the README…", or why there is none.</summary>
    public string ReadmeStatus
    {
        get => _readmeStatus;
        private set
        {
            if (SetProperty(ref _readmeStatus, value))
            {
                OnPropertyChanged(nameof(HasReadmeStatus));
            }
        }
    }

    public bool HasReadmeStatus => ReadmeStatus.Length > 0;

    public string Details => string.Join(" · ", new[]
    {
        Entry.Author is null ? null : T($"by {Entry.Author}"),
        Entry.Version is null ? null : $"v{Entry.Version}",
        T(Category),
        IsPaid ? Entry.Price ?? T("paid") : null,
        Entry.Id,
    }.Where(static part => part is not null));

    /// <summary>"It can use the network." for catalog entries that list permissions.</summary>
    public string PermissionsText => Entry.Permissions is { Count: > 0 } permissions ? PluginPermissions.Describe(permissions) : string.Empty;

    public bool HasPermissions => PermissionsText.Length > 0;

    /// <summary>A paid plugin: Buy opens its page; the file you get is installed with From a file.</summary>
    public bool IsPaid => Entry.PurchaseUrl is not null && Entry.DownloadUrl is null;

    public bool CanBuy => IsPaid && !IsInstalled;

    public bool ShowInstall => !IsInstalled && !IsPaid;

    [RelayCommand]
    private void Buy()
    {
        if (Uri.TryCreate(Entry.PurchaseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "https")
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    public string Description => Entry.Description ?? string.Empty;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Entry.Description);

    public string Source => Entry.Source;

    /// <summary>On its card: installed, what it costs, or that it can't run here; nothing when there is nothing to say.</summary>
    public string CardStatus =>
        HasProgress ? Progress
        : IsInstalled ? T("Installed")
        : RunsHere is false ? T($"Not for {PluginPlatforms.DisplayName(PluginPlatforms.Current)}")
        : IsPaid ? Entry.Price ?? T("paid")
        : RunsHere is null ? T("Systems not listed")
        : string.Empty;

    /// <summary>The card's button when there is nothing to install or buy (any more): opens the plugin's page.</summary>
    public bool OffersOpen => !CanInstall && !CanBuy;

    public bool HasPage => Entry.StorePageUrl is not null;

    public string PageToolTip => Entry.StorePageUrl ?? string.Empty;

    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (SetProperty(ref _isInstalled, value))
            {
                OnPropertyChanged(nameof(CanInstall));
                OnPropertyChanged(nameof(OffersOpen));
                OnPropertyChanged(nameof(CardStatus));
                OnPropertyChanged(nameof(CanBuy));
                OnPropertyChanged(nameof(ShowInstall));
                OnPropertyChanged(nameof(ShowUninstall));
            }
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        set
        {
            if (SetProperty(ref _isInstalling, value))
            {
                OnPropertyChanged(nameof(CanInstall));
                OnPropertyChanged(nameof(OffersOpen));
                OnPropertyChanged(nameof(CardStatus));
                OnPropertyChanged(nameof(ShowUninstall));
            }
        }
    }

    /// <summary>"Downloading 42%", "Unpacking…", "Starting …" while installing.</summary>
    public string Progress
    {
        get => _progress;
        set
        {
            if (SetProperty(ref _progress, value))
            {
                OnPropertyChanged(nameof(HasProgress));
                OnPropertyChanged(nameof(CardStatus));
            }
        }
    }

    public bool HasProgress => Progress.Length > 0;

    public bool CanInstall => !IsInstalled && !IsInstalling && !IsPaid && RunsHere is not false && (Entry.DownloadUrl is not null || Entry.RepositoryUrl is not null);

    private IReadOnlyList<string>? _learnedPlatforms;

    /// <summary>What its manifest said about its systems when it was installed here (kept after it is uninstalled).</summary>
    public IReadOnlyList<string>? LearnedPlatforms
    {
        get => _learnedPlatforms;
        set
        {
            _learnedPlatforms = value;
            foreach (var property in (string[])[nameof(Platforms), nameof(RunsHere), nameof(CanInstall), nameof(OffersOpen), nameof(CardStatus), nameof(SystemsText), nameof(SystemsToolTip),
                         nameof(IsMadeForThisSystem), nameof(IsNotMadeForThisSystem), nameof(HasUnknownSystems), nameof(NotForThisSystemText)])
            {
                OnPropertyChanged(property);
            }
        }
    }

    /// <summary>The systems it runs on: its catalog's, else what DeckHost learned when it was installed; null when nobody knows.</summary>
    public IReadOnlyList<string>? Platforms => Entry.Platforms ?? _learnedPlatforms;

    /// <summary>Made for this system (true), not (false), or nobody listed its systems (null).</summary>
    public bool? RunsHere => PluginPlatforms.RunsOn(Platforms, PluginPlatforms.Current);

    /// <summary>"Windows · macOS", or "Systems not listed".</summary>
    public string SystemsText => Platforms is { } platforms ? PluginPlatforms.Describe(platforms) : T("Systems not listed");

    private string LearnedNote => Entry.Platforms is null && _learnedPlatforms is not null ? T(" (Read from its manifest when it was installed.)") : string.Empty;

    public string SystemsToolTip => RunsHere switch
    {
        true => T($"Made for {PluginPlatforms.List(Platforms!)}, so it runs here.{LearnedNote}"),
        false => T($"Made for {PluginPlatforms.List(Platforms!)} only: it can't run on {PluginPlatforms.DisplayName(PluginPlatforms.Current)}.{LearnedNote}"),
        null => T("Its catalog doesn't say which systems it runs on: it may not run here. Stream Deck plugins are often made for Windows and macOS only."),
    };

    public bool IsMadeForThisSystem => RunsHere is true;

    public bool IsNotMadeForThisSystem => RunsHere is false;

    public bool HasUnknownSystems => RunsHere is null;

    /// <summary>Shown instead of Install: "Made for Windows and macOS only: it can't run on Linux."</summary>
    public string NotForThisSystemText => RunsHere is false ? SystemsToolTip : string.Empty;

    // ---------------------------------------------------------------- uninstall, after asking

    private bool _canUninstall;
    private bool _confirmingUninstall;

    /// <summary>Installed and removable (not a system or bundled plugin).</summary>
    public bool CanUninstall
    {
        get => _canUninstall;
        set
        {
            if (SetProperty(ref _canUninstall, value))
            {
                OnPropertyChanged(nameof(ShowUninstall));
            }
        }
    }

    public bool ShowUninstall => IsInstalled && CanUninstall && !IsInstalling && !ConfirmingUninstall;

    /// <summary>Uninstall was pressed: the question shows with Uninstall and Cancel.</summary>
    public bool ConfirmingUninstall
    {
        get => _confirmingUninstall;
        private set
        {
            if (SetProperty(ref _confirmingUninstall, value))
            {
                OnPropertyChanged(nameof(ShowUninstall));
            }
        }
    }

    public string UninstallQuestion => T($"Uninstall {Name}? Controls that use it keep their mapping, but do nothing until you install it again.");

    [RelayCommand]
    private void AskUninstall() => ConfirmingUninstall = true;

    [RelayCommand]
    private void CancelUninstall() => ConfirmingUninstall = false;

    [RelayCommand]
    private Task ConfirmUninstall()
    {
        ConfirmingUninstall = false;
        return _owner.UninstallAsync(this);
    }

    [RelayCommand]
    private Task Install() => _owner.InstallAsync(this);

    private async Task LoadIconAsync()
    {
        var bytes = await _owner.Media.GetImageAsync(Entry.IconUrl).ConfigureAwait(false)
                    ?? await _owner.Media.GetImageAsync(_installedIconPath).ConfigureAwait(false);
        var bitmap = bytes is null ? null : await Task.Run(() => DecodeIcon(bytes)).ConfigureAwait(false);
        if (bitmap is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _icon = bitmap;
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(HasIcon));
        });
    }

    /// <summary>A small bitmap (icons are shown at 44 px; 96 keeps them sharp at 200 %).</summary>
    private static Bitmap? DecodeIcon(byte[] bytes)
    {
        try
        {
            if (SvgRasterizer.IsSvg(bytes))
            {
                bytes = SvgRasterizer.ToPng(bytes, 96) ?? [];
            }

            using var stream = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(stream, 96);
        }
        catch (Exception)
        {
            // Not an image Avalonia can decode: the initials stay.
            return null;
        }
    }

    private async Task LoadReadmeAsync()
    {
        if (StoreMedia.FindRepository(Entry) is null)
        {
            ReadmeStatus = HasDescription
                ? T("This plugin has no GitHub repository with a README; the page may have more.")
                : T("No description or README for this plugin; the page may have more.");
            return;
        }

        IsLoadingReadme = true;
        ReadmeStatus = T("Loading the README…");
        try
        {
            var readme = await Task.Run(() => _owner.Media.GetReadmeAsync(Entry));
            _readme = readme;
            ReadmeStatus = readme is null ? T("The plugin's repository has no README.") : string.Empty;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            ReadmeStatus = T($"Could not load the README: {ex.Message}");
            _readmeRequested = false;
        }
        finally
        {
            IsLoadingReadme = false;
            OnPropertyChanged(nameof(ReadmeMarkdown));
            OnPropertyChanged(nameof(ReadmeImageBase));
            OnPropertyChanged(nameof(ReadmeLinkBase));
            OnPropertyChanged(nameof(HasReadme));
        }
    }

    [RelayCommand]
    private void OpenPage()
    {
        if (Uri.TryCreate(Entry.StorePageUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }
}
