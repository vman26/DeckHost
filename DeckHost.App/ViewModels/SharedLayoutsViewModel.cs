using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Sharing;
using DeckHost.App.Views;
using DeckHost.Core.Plugins;
using DeckHost.Core.Sharing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The layouts other people shared: a list to search, and for the chosen one how it looks on this device, the plugins it needs and
/// everything its keys run. Nothing changes until it is added.
/// </summary>
public sealed partial class SharedLayoutsViewModel : ViewModelBase
{
    private static readonly Lazy<HttpClient> Http = new(PluginStore.CreateHttpClient);

    private readonly MainViewModel _main;
    private readonly Func<CancellationToken, Task<IReadOnlyList<SharedLayout>>> _load;
    private IReadOnlyList<SharedLayoutItemViewModel> _all = [];
    private bool _isLoaded;

    /// <param name="load">Reads the list; the one on GitHub when null.</param>
    /// <param name="missingPlugins">Finds plugins in the store; DeckHost's store when null.</param>
    public SharedLayoutsViewModel(MainViewModel main, Func<CancellationToken, Task<IReadOnlyList<SharedLayout>>>? load = null, MissingPluginsViewModel? missingPlugins = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        _main = main;
        _load = load ?? new SharedLayoutCatalog(Http.Value).LoadAsync;
        MissingPlugins = missingPlugins ?? new MissingPluginsViewModel(main.PluginCatalog);
    }

    /// <summary>It is on the device: the page can close.</summary>
    public event EventHandler? Added;

    public string SearchText
    {
        get;
        set
        {
            if (SetProperty(ref field, value ?? string.Empty))
            {
                Refresh();
            }
        }
    } = string.Empty;

    public IReadOnlyList<SharedLayoutItemViewModel> Items { get; private set => SetProperty(ref field, value); } = [];

    public SharedLayoutItemViewModel? Selected
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                Detail = value is null ? null : new SharedLayoutDetailViewModel(_main, value.Layout);
                OnPropertyChanged(nameof(Detail));
                OnPropertyChanged(nameof(HasDetail));
                AddAsProfileCommand.NotifyCanExecuteChanged();
                AddAsPageCommand.NotifyCanExecuteChanged();
                _ = MissingPlugins.ShowAsync(Detail?.Contents.MissingPlugins ?? []);
            }
        }
    }

    public SharedLayoutDetailViewModel? Detail { get; private set; }

    public bool HasDetail => Detail is not null;

    /// <summary>The chosen layout's plugins that aren't installed, with the store's download.</summary>
    public MissingPluginsViewModel MissingPlugins { get; }

    public bool IsLoading { get; private set => SetProperty(ref field, value); }

    /// <summary>Why the list is empty; empty when it isn't.</summary>
    public string Message
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    } = string.Empty;

    public bool HasMessage => Message.Length > 0;

    public bool HasFailed { get; private set => SetProperty(ref field, value); }

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        HasFailed = false;
        Message = T("Getting the list…");
        try
        {
            var layouts = await Task.Run(() => _load(CancellationToken.None));
            _all = [.. layouts.OrderBy(static layout => layout.Name, StringComparer.CurrentCultureIgnoreCase).Select(static layout => new SharedLayoutItemViewModel(layout))];
            _isLoaded = true;
            Refresh();
            Selected = Items.Count > 0 ? Items[0] : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.IO.IOException or SharedLayoutException)
        {
            HasFailed = true;
            Message = T($"The list of shared layouts couldn't be read: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void Refresh()
    {
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Items = [.. _all.Where(item => words.All(item.Matches))];
        if (_isLoaded)
        {
            Message = _all.Count == 0 ? T("Nobody has shared a layout yet. Share one of yours: right-click a page or profile in the list on the left, then Share.")
                : Items.Count == 0 ? T("No layout matches your search.")
                : string.Empty;
        }
    }

    private bool CanAdd() => Detail is { HasKeys: true };

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void AddAsProfile() => Add(asPage: false);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void AddAsPage() => Add(asPage: true);

    private void Add(bool asPage)
    {
        if (Detail is { } detail)
        {
            _main.AddSharedLayout(detail.Layout, asPage);
            Added?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>A shared layout in the list.</summary>
public sealed class SharedLayoutItemViewModel(SharedLayout layout) : ViewModelBase
{
    public SharedLayout Layout { get; } = layout;

    public string Name => Layout.Name;

    public string By => Layout.Author.Length > 0 ? T($"by {Layout.Author}") : string.Empty;

    /// <summary>By its name, maker, description, or a plugin it uses.</summary>
    internal bool Matches(string word) =>
        new[] { Layout.Name, Layout.Author, Layout.Description }
            .Concat(Layout.Bindings.Select(static binding => binding.Action.PluginName))
            .Any(text => text.Contains(word, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>What there is to know about a shared layout before adding it.</summary>
public sealed class SharedLayoutDetailViewModel : ViewModelBase
{
    private SharedPreviewPage? _selectedPage;

    internal SharedLayoutDetailViewModel(MainViewModel main, SharedLayout layout)
    {
        Layout = layout;
        var mapped = main.MapSharedLayout(layout);
        Contents = main.ContentsOf(layout, mapped.Layouts);
        HasKeys = mapped.Placed + mapped.MovedToNewPages > 0;
        if (main.SelectedDevice is { } device)
        {
            Geometry = DeviceGeometry.Of(device);
            Pages = SharedLayoutPreview.Of(mapped.Layouts, layout.Icons ?? new Dictionary<string, string>(), device, Geometry, main);
            _selectedPage = Pages[0];
        }

        Fit = mapped.Dropped + mapped.MovedToNewPages > 0 || !HasKeys ? T($"On your device: {mapped.Summary}.") : string.Empty;
        Apps = layout.Layouts[0].AutoSwitchApps is { Count: > 0 } apps ? string.Join(", ", apps) : string.Empty;
        Keyboard = !MainViewModel.NeedsOtherModifiers(layout) || Contents.Shortcuts.Count == 0 ? string.Empty
            : OperatingSystem.IsMacOS() ? T("Made on Windows or Linux: Ctrl in its shortcuts is Cmd here.")
            : T("Made on a Mac: Cmd in its shortcuts is Ctrl here.");
    }

    public SharedLayout Layout { get; }

    internal LayoutContents Contents { get; }

    /// <summary>Whether anything of it fits this device.</summary>
    public bool HasKeys { get; }

    public string Name => Layout.Name;

    public string By => string.Join(" · ", new[]
    {
        Layout.Author.Length > 0 ? T($"by {Layout.Author}") : null,
        string.IsNullOrWhiteSpace(Layout.Device) ? null : T($"made on {Layout.Device}"),
    }.OfType<string>());

    public string Description => Layout.Description;

    public bool HasDescription => Description.Length > 0;

    public DeviceGeometry? Geometry { get; }

    public IReadOnlyList<SharedPreviewPage> Pages { get; } = [];

    public bool HasSeveralPages => Pages.Count > 1;

    public SharedPreviewPage? SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (value is not null)
            {
                SetProperty(ref _selectedPage, value);
            }
        }
    }

    /// <summary>What doesn't fit the device; empty when all of it does.</summary>
    public string Fit { get; }

    public bool HasFit => Fit.Length > 0;

    public string Keyboard { get; }

    public bool HasKeyboard => Keyboard.Length > 0;

    public IReadOnlyList<SharedPluginUse> Plugins => Contents.Plugins;

    public bool HasPlugins => Plugins.Count > 0;

    /// <summary>Everything its keys start, open, send or type.</summary>
    public IReadOnlyList<SharedCommand> Commands => Contents.Commands;

    public bool HasCommands => Commands.Count > 0;

    public string Shortcuts => string.Join(", ", Contents.Shortcuts);

    public bool HasShortcuts => Contents.Shortcuts.Count > 0;

    public IReadOnlyList<SharedCommand> SelfStarting => Contents.SelfStarting;

    public bool HasSelfStarting => SelfStarting.Count > 0;

    /// <summary>The apps that bring it up as a profile.</summary>
    public string Apps { get; }

    public bool HasApps => Apps.Length > 0;
}
