using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>What happens when a result of the search is chosen.</summary>
public enum SearchResultKind
{
    /// <summary>The action goes on the selected control.</summary>
    Action,

    /// <summary>Nothing is selected: the action is shown in the list, to drag it.</summary>
    FindAction,

    /// <summary>A control that is in use is shown, on its own layout and device, with its Setup.</summary>
    Key,

    /// <summary>A profile, page or folder is shown.</summary>
    Layout,

    /// <summary>One of DeckHost's own pages opens.</summary>
    Page,

    /// <summary>The words go to Ask DeckHost.</summary>
    Ask,

    /// <summary>The words are searched in the plugin store.</summary>
    Store,

    /// <summary>The list of all actions.</summary>
    AllActions,
}

/// <summary>A page of DeckHost the search can open.</summary>
/// <param name="Title">Its name, as in the window.</param>
/// <param name="Details">What is on it; searched too.</param>
/// <param name="Icon">Path data on the 24×24 grid.</param>
/// <param name="Open">Opens it.</param>
public sealed record SearchPage(string Title, string Details, string Icon, Action Open);

public sealed class SearchResultViewModel(SearchResultKind kind, string title, string? details, ListIcon icon, object? target = null) : ViewModelBase
{
    private bool _isCurrent;

    public SearchResultKind Kind { get; } = kind;

    public string Title { get; } = title;

    public string? Details { get; } = details;

    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

    public ListIcon Icon { get; } = icon;

    /// <summary>The <see cref="ActionItemViewModel"/>, <see cref="PlacedKey"/>, <see cref="ProfileItemViewModel"/> or <see cref="SearchPage"/>.</summary>
    public object? Target { get; } = target;

    /// <summary>The title of its group, on the first result of each.</summary>
    public string? Header { get; internal set; }

    public bool HasHeader => Header is not null;

    /// <summary>The one Enter chooses.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }
}

/// <summary>
/// The search over the window (Ctrl+K): actions for the selected control, the controls in use on every
/// profile, page and folder, those layouts themselves, DeckHost's own pages, and with the same words the plugin store and Ask DeckHost.
/// </summary>
public sealed class SearchViewModel : ViewModelBase
{
    /// <summary>More than this doesn't help: the words can be made longer.</summary>
    internal const int ActionLimit = 8;

    /// <summary>Fewer actions while there are keys to show below them, so those are in sight.</summary>
    internal const int ActionLimitWithKeys = 4;
    internal const int KeyLimit = 6;
    internal const int LayoutLimit = 5;
    internal const int PageLimit = 4;

    private const uint IconColor = 0xFF94A3B8;
    private const string PageIcon = "M6 3h12v18H6Z M8 5v14h8V5Z";

    private readonly MainViewModel _main;
    private readonly IReadOnlyList<SearchPage> _pages;
    private string _text = string.Empty;

    /// <summary>Collected at the first word: the search is only open for a moment.</summary>
    private IReadOnlyList<PlacedKey>? _keys;

    public SearchViewModel(MainViewModel main, IReadOnlyList<SearchPage> pages)
    {
        ArgumentNullException.ThrowIfNull(main);
        _main = main;
        _pages = pages;
        Refresh();
    }

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    /// <summary>What to type: an action for a control, or anything.</summary>
    public string Prompt => _main.IsPicking
        ? _main.PickText
        : _main.SelectedControl is { } control && !_main.HasMultiSelection ? T($"What should {control.DisplayName} do?") : T("Search or ask for anything");

    public ObservableCollection<SearchResultViewModel> Results { get; } = [];

    public SearchResultViewModel? Current => Results.FirstOrDefault(static result => result.IsCurrent);

    /// <summary>Goes to the next result, or the one before; around at the ends.</summary>
    public void Move(int step)
    {
        if (Results.Count == 0)
        {
            return;
        }

        var index = Current is { } current ? Results.IndexOf(current) : -1;
        MakeCurrent(Results[(((index + step) % Results.Count) + Results.Count) % Results.Count]);
    }

    private void MakeCurrent(SearchResultViewModel result)
    {
        foreach (var other in Results)
        {
            other.IsCurrent = other == result;
        }

        OnPropertyChanged(nameof(Current));
    }

    private void Refresh()
    {
        Results.Clear();
        var words = _text.Trim();
        var keys = words.Length > 0 && !_main.IsPicking ? FindKeys(_keys ??= _main.PlacedKeys(), words) : [];
        var keysFirst = keys.Count > 0 && AreMeant(keys, words);
        if (keysFirst)
        {
            AddKeys(keys, words);
        }

        AddActions(words, keys.Count > 0 ? ActionLimitWithKeys : ActionLimit);
        if (!keysFirst)
        {
            AddKeys(keys, words);
        }

        if (words.Length > 0 && !_main.IsPicking)
        {
            Add(T("Profiles, pages and folders"), Best(_main.LayoutsToSearch(), words, LayoutLimit, static layout => (NameOf(layout), null, null))
                .Select(layout => new SearchResultViewModel(SearchResultKind.Layout, NameOf(layout), PlaceOf(layout),
                    ListIcon.From(layout.IsFolder ? Icons.Folder : PageIcon, IconColor, PageIcon), layout)));
            Add("DeckHost", Best(_pages, words, PageLimit, static page => (page.Title, null, page.Details))
                .Select(static page => new SearchResultViewModel(SearchResultKind.Page, page.Title, page.Details, ListIcon.From(page.Icon, IconColor, PageIcon), page)));
        }

        var other = new List<SearchResultViewModel>();
        if (words.Length > 0)
        {
            if (!_main.IsPicking)
            {
                other.Add(new SearchResultViewModel(SearchResultKind.Ask, T($"Ask DeckHost: “{words}”"), T("Let the assistant set it up"), ListIcon.From(Icons.Bolt, IconColor, PageIcon)));
            }

            other.Add(new SearchResultViewModel(SearchResultKind.Store, T($"Find “{words}” in the plugin store"), T("Plugins that add more actions"), ListIcon.From(Icons.Apps, IconColor, PageIcon)));
        }

        other.Add(new SearchResultViewModel(SearchResultKind.AllActions, T("Show all actions"), T("The whole list, by plugin: click one or drag it onto a key"), ListIcon.From(Icons.Stack, IconColor, PageIcon)));
        Add(Results.Count > 0 ? T("Or") : null, other);
        MakeCurrent(Results[0]);
    }

    /// <summary>
    /// Whether Enter should go to a key instead of putting an action on the selected control: nothing is selected,
    /// or the words are how a key's name starts and no action's.
    /// </summary>
    private bool AreMeant(IReadOnlyList<PlacedKey> keys, string words) =>
        _main.SelectedControl is null || _main.HasMultiSelection ||
        (keys[0].Name.StartsWith(words, StringComparison.CurrentCultureIgnoreCase) &&
         !_main.ListedActions.Any(action => action.IsCompatible && action.Name.StartsWith(words, StringComparison.CurrentCultureIgnoreCase)));

    private void AddKeys(IReadOnlyList<PlacedKey> keys, string words) =>
        Add(T("Keys and knobs you set up"), keys.Select(key => new SearchResultViewModel(SearchResultKind.Key, key.Name, Describe(key, words), key.Icon ?? ListIcon.From(Icons.Apps, IconColor, PageIcon), key)));

    private void AddActions(string words, int limit)
    {
        var control = _main.HasMultiSelection ? null : _main.SelectedControl;
        var fitting = _main.ListedActions.Where(action => _main.IsPicking
            ? _main.Editor?.CanInsertStep(action.Action) == true
            : control is null || action.IsCompatible).ToList();
        if (words.Length == 0)
        {
            if (control is not null)
            {
                Add(T("Often used"), Suggest(fitting, control.Control).Select(ToResult));
            }

            return;
        }

        var title = control switch
        {
            null => T("Actions"),
            _ when _main.IsPicking => _main.PickText,
            { AssignedBinding: { IsDisplayContentOnly: false } now } => T($"Put on {control.DisplayName}, in place of {now.DisplayName}"),
            _ => T($"Put on {control.DisplayName}"),
        };
        Add(title, Best(fitting, words, limit, static action => (action.Name, action.PluginName, action.Description)).Select(ToResult));

        SearchResultViewModel ToResult(ActionItemViewModel action) => new(control is null ? SearchResultKind.FindAction : SearchResultKind.Action, action.Name,
            string.IsNullOrWhiteSpace(action.Description) ? action.PluginName : $"{action.PluginName} · {action.Description}", action.Icon, action);
    }

    private void Add(string? header, IEnumerable<SearchResultViewModel> results)
    {
        foreach (var result in results)
        {
            result.Header = header;
            header = null;
            Results.Add(result);
        }
    }

    /// <summary>The profile a page or folder is in, and the device when it isn't the shown one.</summary>
    private string? PlaceOf(ProfileItemViewModel layout)
    {
        var device = layout.DeviceId == _main.SelectedDevice?.Id ? null : _main.DeviceOf(layout.DeviceId)?.Name;
        return layout.IsRoot ? device : device is null ? layout.RootProfile.Name : $"{layout.RootProfile.Name} · {device}";
    }

    private static string NameOf(ProfileItemViewModel layout) =>
        layout.IsRoot && layout.PageName is null ? layout.Name : layout.IsRoot ? $"{layout.Name}: {layout.PageTitle}" : layout.IsFolder ? layout.Name : layout.PageTitle;

    // ---------------------------------------------------------------- pure

    private static readonly string[] OftenOnKeys = ["system.mic-mute", "system.launch", "system.hotkey", "system.open", "builtin.timer", "builtin.folder"];
    private static readonly string[] OftenOnKnobs = ["media.volume-knob", "media.app-volume", "builtin.page", "builtin.switch-profile", "builtin.counter", "system.mic-mute"];
    private static readonly string[] OftenOnScreens = ["builtin.clock", "system.info", "media.playpause", "media.next", "builtin.show-variable", "builtin.timer"];
    private static readonly string[] OftenOnSwipes = ["media.track-swipe", "builtin.page", "builtin.switch-profile"];

    /// <summary>The actions most people put on a control like this one.</summary>
    internal static IReadOnlyList<ActionItemViewModel> Suggest(IEnumerable<ActionItemViewModel> actions, PhysicalControl control)
    {
        var ids = control.Inputs.HasFlag(InputCapabilities.Rotate) ? OftenOnKnobs
            : control.Inputs.HasFlag(InputCapabilities.Swipe) ? OftenOnSwipes
            : control.Type == ControlType.TouchSurface ? OftenOnScreens
            : OftenOnKeys;
        return [.. actions.Where(action => ids.Contains(action.Id) && action.FitsControl(control)).OrderBy(action => Array.IndexOf(ids, action.Id))];
    }

    private static IEnumerable<T> Best<T>(IEnumerable<T> items, string words, int limit, Func<T, (string Name, string? Group, string? Details)> texts) => items
        .Select(item => (Item: item, Rank: Rank(words, texts(item))))
        .Where(static match => match.Rank is not null)
        .OrderBy(static match => match.Rank)
        .Take(limit)
        .Select(static match => match.Item);

    /// <summary>
    /// The controls the words fit. Words can also say where it is ("mute streaming"), but never only that:
    /// a profile's name would find everything on it.
    /// </summary>
    internal static IReadOnlyList<PlacedKey> FindKeys(IReadOnlyList<PlacedKey> keys, string words) =>
        [.. keys.Select(key => (Key: key, Rank: RankKey(key, words))).Where(static match => match.Rank is not null).OrderBy(static match => match.Rank).Take(KeyLimit).Select(static match => match.Key)];

    private static int? RankKey(PlacedKey key, string words)
    {
        (string, string?, string?) texts = (key.Name, key.Does, string.Join('\n', key.Values));
        if (Rank(words, texts) is { } rank)
        {
            return rank;
        }

        var all = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var others = all.Where(word => Rank(word, texts) is null).ToList();
        return others.Count < all.Length && others.TrueForAll(word => StartsAWord(key.Where, word)) ? 5 : null;
    }

    /// <summary>Where the control is, then what it does and the value that was found, when its name doesn't say so.</summary>
    internal static string Describe(PlacedKey key, string words)
    {
        List<string> parts = [key.Where];
        if (key.Does != key.Name)
        {
            parts.Add(key.Does);
        }

        var unseen = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => Rank(word, (key.Name, key.Does, null)) is null).ToList();
        if (key.Values.FirstOrDefault(value => unseen.Exists(word => StartsAWord(value, word))) is { } found)
        {
            parts.Add(found);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// How well something fits the words: every word must be in it. The name counts most, from its start,
    /// then from the start of a word in it, then what it belongs to, then its description. Null when it doesn't fit.
    /// </summary>
    internal static int? Rank(string words, (string Name, string? Group, string? Details) texts)
    {
        if (texts.Name.StartsWith(words, StringComparison.CurrentCultureIgnoreCase))
        {
            return 0;
        }

        var worst = 0;
        foreach (var word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var rank = StartsAWord(texts.Name, word) ? 1
                : texts.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) ? 2
                : texts.Group?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true ? 3
                : texts.Details is { } details && StartsAWord(details, word) ? 4
                : 5;
            if (rank == 5)
            {
                return null;
            }

            worst = Math.Max(worst, rank);
        }

        return worst;
    }

    private static bool StartsAWord(string text, string word)
    {
        for (var at = text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.CurrentCultureIgnoreCase))
        {
            if (at == 0 || !char.IsLetterOrDigit(text[at - 1]))
            {
                return true;
            }

            if (at + 1 >= text.Length)
            {
                break;
            }
        }

        return false;
    }
}
