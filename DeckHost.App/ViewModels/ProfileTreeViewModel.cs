using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.Input;

namespace DeckHost.App.ViewModels;

/// <summary>What a row of the profile list stands for.</summary>
public enum ProfileTreeKind
{
    Profile,
    Page,
    Folder,

    /// <summary>The last row under a profile's pages: a click adds a page, and a control can be dropped on it.</summary>
    NewPage,
}

/// <summary>
/// The list on the left: each profile with its pages, and each page or folder with the folders whose
/// keys are on it. Every level collapses. The profile being edited starts open and the others closed; the levels above the
/// page or folder on the canvas open while it is shown (<see cref="FollowsShown"/>);
/// what the user changes by hand is kept in <see cref="Folded"/>, which the window remembers.
/// </summary>
public sealed partial class ProfileTreeViewModel : ViewModelBase, IDisposable
{
    private readonly MainViewModel _main;
    private readonly Dictionary<string, bool> _folded = new(StringComparer.Ordinal);
    private readonly HashSet<ProfileItemViewModel> _watched = [];

    public ProfileTreeViewModel(MainViewModel main)
    {
        ArgumentNullException.ThrowIfNull(main);
        _main = main;
        main.Profiles.CollectionChanged += OnProfilesChanged;
        main.PropertyChanged += OnMainChanged;
        Refresh();
    }

    /// <summary>The rows that show now, from top to bottom.</summary>
    public ObservableCollection<ProfileTreeRowViewModel> Rows { get; } = [];

    /// <summary>The levels the user collapsed (true) or expanded (false) by hand.</summary>
    public IReadOnlyDictionary<string, bool> Folded => _folded;

    /// <summary>Raised when the user collapses or expands something, so the window can remember it.</summary>
    public event EventHandler? FoldedChanged;

    /// <summary>Whether a profile is open, so "Collapse all" has something to do.</summary>
    public bool AnyExpanded => Rows.Any(static row => row is { Kind: ProfileTreeKind.Profile, IsExpanded: true });

    public string ToggleAllText => AnyExpanded ? T("Collapse all") : T("Expand all");

    /// <summary>Puts back what was collapsed in an earlier session.</summary>
    public void LoadFolded(IReadOnlyDictionary<string, bool>? folded)
    {
        _folded.Clear();
        foreach (var (key, value) in folded ?? new Dictionary<string, bool>())
        {
            _folded[key] = value;
        }

        Refresh();
    }

    /// <summary>A page (Settings, Plugins) takes the place of the layout: then no row is what is being edited.</summary>
    public bool IsLayoutHidden
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Refresh();
            }
        }
    }

    /// <summary>The levels above the page or folder on the canvas are open while it is shown, also when they were collapsed.</summary>
    public bool FollowsShown
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Refresh();
            }
        }
    } = true;

    /// <summary>Raised when another page or folder is on the canvas and the list follows it, so its row can be scrolled into view.</summary>
    public event EventHandler? ShownMoved;

    /// <summary>The row of the page or folder on the canvas, or the collapsed one around it.</summary>
    public ProfileTreeRowViewModel? ShownRow => Rows.LastOrDefault(static row => row.IsCurrent || row.ContainsCurrent);

    // The levels above what is shown, and those of them that the user collapsed since it was opened.
    private readonly HashSet<string> _above = new(StringComparer.Ordinal);
    private readonly HashSet<string> _closedHere = new(StringComparer.Ordinal);
    private ProfileItemViewModel? _followed;

    /// <summary>Opens the way to the shown layout. What was only open for the one before closes again, since nothing of it is kept.</summary>
    private bool Follow()
    {
        var shown = _main.SelectedProfile;
        _above.Clear();
        if (FollowsShown && shown is not null)
        {
            _above.Add(KeyOf(ProfileTreeKind.Profile, shown.RootProfile));
            var layout = shown;
            for (var depth = 0; depth < 64 && layout is { IsFolder: true }; depth++)
            {
                layout = layout.ParentLayout;
                if (layout is not null)
                {
                    _above.Add(KeyOf(ProfileTreeKind.Page, layout));
                }
            }
        }

        if (_followed == shown)
        {
            return false;
        }

        _followed = shown;
        _closedHere.Clear();
        return FollowsShown && shown is not null;
    }

    public void SetExpanded(ProfileTreeRowViewModel row, bool expanded)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.HasChildren && row.IsExpanded != expanded)
        {
            _folded[row.Key] = !expanded;
            if (expanded)
            {
                _closedHere.Remove(row.Key);
            }
            else
            {
                _closedHere.Add(row.Key);
            }

            Refresh();
            FoldedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The row of a page or folder, when the levels above it are open.</summary>
    public ProfileTreeRowViewModel? RowOf(ProfileItemViewModel layout) => Rows.FirstOrDefault(row => (row.IsPage || row.IsFolder) && row.Layout == layout);

    /// <summary>A page or folder as a row of its own, also when the levels above it are collapsed: for what the list can do with it.</summary>
    internal ProfileTreeRowViewModel RowFor(ProfileItemViewModel layout) =>
        RowOf(layout) ?? new ProfileTreeRowViewModel(this, _main, layout.IsFolder ? ProfileTreeKind.Folder : ProfileTreeKind.Page, layout, KeyOf(ProfileTreeKind.Page, layout));

    public void Toggle(ProfileTreeRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        SetExpanded(row, !row.IsExpanded);
    }

    /// <summary>Collapses everything, or expands it when all profiles are collapsed.</summary>
    [RelayCommand]
    public void ToggleAll() => SetAll(!AnyExpanded);

    [RelayCommand]
    public void CollapseAll() => SetAll(false);

    [RelayCommand]
    public void ExpandAll() => SetAll(true);

    private void SetAll(bool expanded)
    {
        Follow();
        _closedHere.Clear();
        if (!expanded)
        {
            _closedHere.UnionWith(_above);
        }

        foreach (var profile in _main.Profiles)
        {
            _folded[KeyOf(ProfileTreeKind.Profile, profile)] = !expanded;
            foreach (var layout in profile.AllLayouts)
            {
                _folded[KeyOf(layout.IsFolder ? ProfileTreeKind.Folder : ProfileTreeKind.Page, layout)] = !expanded;
            }
        }

        Refresh();
        FoldedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Builds the rows again; rows that stay keep their view model, so focus and renaming survive.</summary>
    public void Refresh()
    {
        Watch();
        var moved = Follow();
        var known = Rows.ToDictionary(static row => row.Key, StringComparer.Ordinal);
        var wanted = new List<ProfileTreeRowViewModel>();
        foreach (var profile in _main.Profiles)
        {
            var row = Row(known, ProfileTreeKind.Profile, profile, 0, number: 0, hasChildren: true);
            wanted.Add(row);
            if (row.IsExpanded)
            {
                var number = 1;
                foreach (var page in profile.PageLayouts)
                {
                    AddLayout(known, wanted, page, ProfileTreeKind.Page, 1, number++);
                }

                wanted.Add(Row(known, ProfileTreeKind.NewPage, profile, 1, number, hasChildren: false));
            }
        }

        for (var index = 0; index < wanted.Count; index++)
        {
            var current = Rows.IndexOf(wanted[index]);
            if (current < 0)
            {
                Rows.Insert(index, wanted[index]);
            }
            else if (current != index)
            {
                Rows.Move(current, index);
            }
        }

        while (Rows.Count > wanted.Count)
        {
            Rows[^1].Detach();
            Rows.RemoveAt(Rows.Count - 1);
        }

        OnPropertyChanged(nameof(AnyExpanded));
        OnPropertyChanged(nameof(ToggleAllText));
        if (moved)
        {
            ShownMoved?.Invoke(this, EventArgs.Empty);
        }
    }

    private void AddLayout(Dictionary<string, ProfileTreeRowViewModel> known, List<ProfileTreeRowViewModel> rows, ProfileItemViewModel layout, ProfileTreeKind kind, int level, int number)
    {
        const int DeepestLevel = 32;
        var folders = level > DeepestLevel ? [] : layout.RootProfile.Layouts.Where(folder => folder.IsFolder && folder.ParentId == layout.Id).ToList();
        var row = Row(known, kind, layout, level, number, folders.Count > 0);
        rows.Add(row);
        if (row.IsExpanded)
        {
            foreach (var folder in folders)
            {
                AddLayout(known, rows, folder, ProfileTreeKind.Folder, level + 1, 0);
            }
        }
    }

    private ProfileTreeRowViewModel Row(Dictionary<string, ProfileTreeRowViewModel> known, ProfileTreeKind kind, ProfileItemViewModel layout, int level, int number, bool hasChildren)
    {
        var key = KeyOf(kind, layout);
        if (!known.TryGetValue(key, out var row) || row.Layout != layout)
        {
            row = new ProfileTreeRowViewModel(this, _main, kind, layout, key);
        }

        var shown = _main.SelectedProfile;
        var isFolded = _folded.TryGetValue(key, out var folded) ? folded : kind == ProfileTreeKind.Profile && shown?.RootProfile != layout;
        var expanded = hasChildren && (!isFolded || (_above.Contains(key) && !_closedHere.Contains(key)));
        var isShown = kind switch
        {
            ProfileTreeKind.Profile => shown?.RootProfile == layout,
            ProfileTreeKind.NewPage => false,
            _ => shown == layout,
        };

        // Setup shows either the profile or a control on the page: that row is filled, and the shown page keeps its color.
        var isCurrent = isShown && (kind == ProfileTreeKind.Profile) == _main.ShowsProfile;
        var inside = kind switch
        {
            ProfileTreeKind.Profile => isShown && !expanded,
            ProfileTreeKind.NewPage => false,
            _ => (isShown && !isCurrent) || (!isShown && !expanded && IsInside(shown, layout)),
        };
        row.Update(level, number, hasChildren, expanded, isCurrent && !IsLayoutHidden, containsCurrent: inside && !isCurrent && !IsLayoutHidden, isShownProfile: kind == ProfileTreeKind.Profile && isShown);
        return row;
    }

    private static bool IsInside(ProfileItemViewModel? layout, ProfileItemViewModel ancestor)
    {
        for (var depth = 0; depth < 64 && layout is { IsFolder: true }; depth++)
        {
            layout = layout.ParentLayout;
            if (layout == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    private static string KeyOf(ProfileTreeKind kind, ProfileItemViewModel layout) => kind switch
    {
        ProfileTreeKind.Profile => "profile:",
        ProfileTreeKind.NewPage => "new-page:",
        _ => "layout:",
    } + layout.Id;

    private void Watch()
    {
        var now = _main.Profiles.ToHashSet();
        foreach (var gone in _watched.Where(profile => !now.Contains(profile)).ToList())
        {
            gone.Layouts.CollectionChanged -= OnProfilesChanged;
            _watched.Remove(gone);
        }

        foreach (var added in now.Where(_watched.Add))
        {
            added.Layouts.CollectionChanged += OnProfilesChanged;
        }
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        // ShownLayoutPath is raised whenever the pages are read again (another layout, a moved folder).
        if (e.PropertyName is nameof(MainViewModel.SelectedProfile) or nameof(MainViewModel.ShownLayoutPath) or nameof(MainViewModel.ShowsProfile))
        {
            Refresh();
        }
    }

    public void Dispose()
    {
        _main.Profiles.CollectionChanged -= OnProfilesChanged;
        _main.PropertyChanged -= OnMainChanged;
        foreach (var profile in _watched)
        {
            profile.Layouts.CollectionChanged -= OnProfilesChanged;
        }

        _watched.Clear();
        foreach (var row in Rows)
        {
            row.Detach();
        }
    }
}

/// <summary>One profile, page or folder in the list on the left.</summary>
public sealed partial class ProfileTreeRowViewModel : ViewModelBase
{
    /// <summary>How far each level is moved in, in pixels.</summary>
    public const double Indent = 16;

    private readonly ProfileTreeViewModel _tree;
    private readonly MainViewModel _main;

    internal ProfileTreeRowViewModel(ProfileTreeViewModel tree, MainViewModel main, ProfileTreeKind kind, ProfileItemViewModel layout, string key)
    {
        _tree = tree;
        _main = main;
        Kind = kind;
        Layout = layout;
        Key = key;
        layout.PropertyChanged += OnLayoutChanged;
        layout.AutoSwitchApps.CollectionChanged += OnAppsChanged;
    }

    public ProfileTreeKind Kind { get; }

    public ProfileItemViewModel Layout { get; }

    public string Key { get; }

    public bool IsProfile => Kind == ProfileTreeKind.Profile;

    public bool IsPage => Kind == ProfileTreeKind.Page;

    public bool IsFolder => Kind == ProfileTreeKind.Folder;

    public bool IsNewPage => Kind == ProfileTreeKind.NewPage;

    /// <summary>A profile, page or folder: what can be renamed, moved and deleted.</summary>
    public bool IsLayout => !IsNewPage;

    public string Name => IsPage ? Layout.PageTitle
        : !IsNewPage ? Layout.Name
        : IsDropTarget ? T("To a new page") : T("New page");

    /// <summary>A dragged control is over the row for a new page: a drop makes one and puts the control on it.</summary>
    public bool IsDropTarget
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(Name));
            }
        }
    }

    public int Level { get; private set; }

    public Avalonia.Thickness LevelMargin => new(Level * Indent, 0, 0, 0);

    /// <summary>A page's number, as the device counts them.</summary>
    public int Number { get; private set; }

    public bool HasChildren { get; private set; }

    public bool IsExpanded { get; private set; }

    /// <summary>What Setup is about: the page or folder on the canvas, or the profile while its own settings show.</summary>
    public bool IsCurrent { get; private set; }

    /// <summary>The page or folder on the canvas while the profile's settings show, or a collapsed row around it.</summary>
    public bool ContainsCurrent { get; private set; }

    /// <summary>The profile the device shows.</summary>
    public bool IsShownProfile { get; private set; }

    /// <summary>Next to a profile: that it's on the device, or that apps switch to it.</summary>
    public string Note => !IsProfile ? string.Empty
        : IsShownProfile ? T("On device")
        : Layout.AutoSwitchApps.Count > 0 ? Plural(Layout.AutoSwitchApps.Count, $"{Layout.AutoSwitchApps.Count} app", $"{Layout.AutoSwitchApps.Count} apps")
        : string.Empty;

    public string FoldText => IsExpanded ? T("Collapse") : T("Expand");

    public string KindText => Kind switch
    {
        ProfileTreeKind.Profile => T("Profile"),
        ProfileTreeKind.Page => T($"Page {Number}"),
        ProfileTreeKind.NewPage => T("New page"),
        _ => T("Folder"),
    };

    /// <summary>What a screen reader says: the kind and the name, and whether it's the one shown.</summary>
    public string AccessibleName => IsNewPage ? T($"New page in {Layout.Name}") : IsCurrent ? T($"{KindText}, {Name}, shown") : T($"{KindText}, {Name}");

    public bool CanDelete => Kind switch
    {
        ProfileTreeKind.Profile => _main.Profiles.Count > 1,
        ProfileTreeKind.Page => !Layout.IsRoot,
        ProfileTreeKind.NewPage => false,
        _ => true,
    };

    public bool CanDuplicate => IsProfile || IsPage;

    public bool CanMoveUp => CanMove(-1);

    public bool CanMoveDown => CanMove(1);

    public bool IsRenaming
    {
        get;
        private set => SetProperty(ref field, value);
    }

    /// <summary>The name in the text box while it's renamed.</summary>
    public string NewName
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    private bool CanMove(int offset) => Kind switch
    {
        ProfileTreeKind.Profile => _main.Profiles.IndexOf(Layout) + offset is var place && place >= 0 && place < _main.Profiles.Count,
        // The first page is the profile itself, so it stays first.
        ProfileTreeKind.Page => !Layout.IsRoot && Layout.PageNumber + offset is var number && number >= 2 && number <= Layout.PageLayouts.Count,
        _ => false,
    };

    /// <summary>Shows it on the canvas and on the device.</summary>
    [RelayCommand]
    public void Open()
    {
        if (IsNewPage)
        {
            AddPage();
            return;
        }

        if (!IsProfile || _main.SelectedProfile?.RootProfile != Layout)
        {
            _main.SelectedProfile = Layout;
        }
    }

    /// <summary>Adds a page to the profile, shows it, and lets its name be typed right away.</summary>
    [RelayCommand]
    public void AddPage()
    {
        if (_main.AddPage(Layout) is { } page)
        {
            _tree.RowOf(page)?.StartRename();
        }
    }

    [RelayCommand]
    public void ToggleFold() => _tree.Toggle(this);

    public void SetExpanded(bool expanded) => _tree.SetExpanded(this, expanded);

    [RelayCommand]
    public void CollapseAll() => _tree.CollapseAll();

    [RelayCommand]
    public void ExpandAll() => _tree.ExpandAll();

    [RelayCommand]
    public void StartRename()
    {
        if (IsNewPage)
        {
            return;
        }

        NewName = Name;
        IsRenaming = true;
    }

    /// <summary>Ends renaming; <paramref name="keep"/> is false for Esc.</summary>
    public void EndRename(bool keep)
    {
        if (!IsRenaming)
        {
            return;
        }

        IsRenaming = false;
        if (keep && NewName.Trim() != Name)
        {
            _main.RenameLayout(Layout, NewName, isPage: IsPage);
        }
    }

    [RelayCommand]
    public void Duplicate()
    {
        if (IsProfile)
        {
            _main.SelectedProfile = _main.CreateProfile(Layout.Name, Layout);
        }
        else if (IsPage)
        {
            _main.DuplicatePage(Layout);
        }
    }

    [RelayCommand]
    public void MoveUp() => _main.MoveLayout(Layout, isPage: IsPage, -1);

    [RelayCommand]
    public void MoveDown() => _main.MoveLayout(Layout, isPage: IsPage, 1);

    [RelayCommand]
    public void Delete()
    {
        if (!CanDelete)
        {
            return;
        }

        switch (Kind)
        {
            case ProfileTreeKind.Profile:
                _main.DeleteProfile(Layout);
                break;
            case ProfileTreeKind.Page:
                _main.DeletePage(Layout);
                break;
            default:
                _main.DeleteFolder(Layout);
                break;
        }
    }

    internal void Update(int level, int number, bool hasChildren, bool isExpanded, bool isCurrent, bool containsCurrent, bool isShownProfile)
    {
        (Level, Number, HasChildren, IsExpanded, IsCurrent, ContainsCurrent, IsShownProfile) = (level, number, hasChildren, isExpanded, isCurrent, containsCurrent, isShownProfile);
        OnPropertyChanged(string.Empty);
    }

    internal void Detach()
    {
        Layout.PropertyChanged -= OnLayoutChanged;
        Layout.AutoSwitchApps.CollectionChanged -= OnAppsChanged;
    }

    private void OnAppsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(Note));

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProfileItemViewModel.Name) or nameof(ProfileItemViewModel.PageName))
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }
}
