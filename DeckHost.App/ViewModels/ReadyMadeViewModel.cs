using System;
using System.Collections.Generic;
using System.Linq;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The Ready-made group on top of the action list: the starter layouts (<see cref="StarterLayouts"/>), each with
/// what it puts on the shown page, so they are there after the welcome guide too. One is open at a time.
/// </summary>
public sealed class ReadyMadeViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly IReadOnlyList<ReadyMadeItemViewModel> _all;
    private IReadOnlyList<ReadyMadeItemViewModel> _items = [];
    private bool _isExpanded;
    private bool _wasSearching;
    private bool _expandedBeforeSearch;

    public ReadyMadeViewModel(MainViewModel main)
    {
        ArgumentNullException.ThrowIfNull(main);
        _main = main;
        _all = [.. StarterLayouts.All.Concat(StarterLayouts.Apps).Select(starter => new ReadyMadeItemViewModel(this, main, starter.Id))];
        Refresh();
    }

    /// <summary>The ones that match the search and have something for this device.</summary>
    public IReadOnlyList<ReadyMadeItemViewModel> Items
    {
        get => _items;
        private set
        {
            if (!_items.SequenceEqual(value))
            {
                _items = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsShown));
            }
        }
    }

    /// <summary>The everyday ones that have something for the shown page, whatever is searched for: the buttons on an empty one.</summary>
    public IReadOnlyList<ReadyMadeItemViewModel> Fitting => [.. _all.Where(static item => item is { IsEveryday: true, HasAny: true, NeedsNewPage: false })];

    public bool HasFitting => Fitting.Count > 0;

    /// <summary>Not while an action is picked for a step: these fill a page, not a step.</summary>
    public bool IsShown => Items.Count > 0 && !_main.IsPicking;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>Looks again at what fits where, after the page, the device, the actions or the search changed.</summary>
    internal void Refresh()
    {
        foreach (var item in _all)
        {
            item.Refresh();
        }

        // Like the plugins' groups: a search opens what it found, and afterwards it is as it was.
        var search = _main.SearchText.Trim();
        var searching = search.Length > 0;
        if (searching && !_wasSearching)
        {
            _expandedBeforeSearch = IsExpanded;
        }

        var ownName = T("Ready-made").Contains(search, StringComparison.OrdinalIgnoreCase);
        Items = [.. _all.Where(item => item.HasAny && (ownName || item.Matches(search)))];
        if (searching || _wasSearching)
        {
            IsExpanded = searching || _expandedBeforeSearch;
        }

        _wasSearching = searching;
        OnPropertyChanged(nameof(Fitting));
        OnPropertyChanged(nameof(HasFitting));
        OnPropertyChanged(nameof(IsShown));
    }

    /// <summary>One is open at a time, so its button stays in view.</summary>
    internal void Opened(ReadyMadeItemViewModel opened)
    {
        foreach (var item in _all.Where(item => item != opened))
        {
            item.IsOpen = false;
        }
    }
}

/// <summary>One of the <see cref="ReadyMadeViewModel"/>: a starter layout, what it puts where and the button that does it.</summary>
public sealed class ReadyMadeItemViewModel : ViewModelBase
{
    private readonly ReadyMadeViewModel _owner;
    private readonly MainViewModel _main;
    private readonly string _id;
    private bool _isOpen;

    internal ReadyMadeItemViewModel(ReadyMadeViewModel owner, MainViewModel main, string id)
    {
        _owner = owner;
        _main = main;
        _id = id;
        IsEveryday = StarterLayouts.All.Any(starter => starter.Id == id);
        Icon = ListIcon.From(Starter.Icon ?? StarterIcon(id), ListIcon.Neutral, Contracts.Icons.Apps);
        PutCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(Put);
        MakeProfileCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(MakeProfile);
    }

    // Read each time: it follows the language.
    private StarterLayout Starter => StarterLayouts.All.Concat(StarterLayouts.Apps).First(starter => starter.Id == _id);

    /// <summary>Media, Streaming and Work: useful whatever apps someone has.</summary>
    internal bool IsEveryday { get; }

    /// <summary>By its name, or by the app it is for (OBS finds Streaming).</summary>
    internal bool Matches(string words) =>
        Starter.Name.Contains(words, StringComparison.OrdinalIgnoreCase) || words.Length > 0 && Starter.App?.Contains(words, StringComparison.OrdinalIgnoreCase) == true;

    public string Name => Starter.Name;

    public string Description => Starter.Description;

    public ListIcon Icon { get; }

    public CommunityToolkit.Mvvm.Input.IRelayCommand PutCommand { get; }

    /// <summary>Puts it on a new profile that comes up when its app is in front.</summary>
    public CommunityToolkit.Mvvm.Input.IRelayCommand MakeProfileCommand { get; }

    /// <summary>Shortcuts only work while their app is in front, so a profile that comes up with the app is often better than a page.</summary>
    public bool CanMakeProfile => Starter.App is not null && _main.AutoSwitchSupported;

    public string MakeProfileLabel => T($"New profile that opens with {Starter.App}");

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value)
            {
                _owner.Opened(this);
            }
        }
    }

    /// <summary>What goes on the shown page; on a new page when the shown one has no room (<see cref="NeedsNewPage"/>).</summary>
    public IReadOnlyList<StarterPreviewItem> Preview { get; private set; } = [];

    /// <summary>The shown page has no empty control for it, or has all of it already.</summary>
    public bool NeedsNewPage { get; private set; }

    /// <summary>There is something in it for this device.</summary>
    public bool HasAny => Preview.Count > 0;

    /// <summary>Why some of it is missing (OBS isn't installed), or empty.</summary>
    public string Note => Starter.RequiredPluginId is { } plugin && !_main.HasActionsOf(plugin) ? Starter.MissingNote ?? string.Empty : string.Empty;

    public bool HasNote => Note.Length > 0;

    public string Hint => NeedsNewPage
        ? T("Nothing more of it fits on this page, so it gets a page of its own.")
        : T("Controls that already have an action keep it.");

    public string PutLabel => NeedsNewPage ? T("Put these on a new page")
        : _main.IsInFolder ? T("Put these in this folder")
        : T("Put these on this page");

    internal void Refresh()
    {
        var preview = _main.PreviewStarterLayout(Starter);
        var needsNewPage = preview.Count == 0;
        if (needsNewPage)
        {
            preview = _main.PreviewStarterOnNewPage(Starter);
        }

        if (!Preview.SequenceEqual(preview))
        {
            Preview = preview;
            OnPropertyChanged(nameof(Preview));
        }

        NeedsNewPage = needsNewPage;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(PutLabel));
        OnPropertyChanged(nameof(MakeProfileLabel));
    }

    private void Put()
    {
        _main.PutReadyMade(Starter, NeedsNewPage);

        // Done: the list is back to the actions, to go on from there.
        IsOpen = false;
    }

    private void MakeProfile()
    {
        _main.MakeReadyMadeProfile(Starter);
        IsOpen = false;
    }

    private static string StarterIcon(string id) => id switch
    {
        "media" => Contracts.Icons.Music,
        "streaming" => Contracts.Icons.Microphone,
        _ => Contracts.Icons.Keyboard,
    };
}
