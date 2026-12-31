using DeckHost.App.Sharing;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;
using DeckHost.Core.Profiles;
using DeckHost.Core.Sharing;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Sharing a page or profile: what goes out and what stays behind, key by key, and the form on GitHub with it filled in. DeckHost
/// itself sends nothing: the user sees the form in the browser and submits it.
/// </summary>
public sealed class ShareLayoutViewModel : ViewModelBase
{
    /// <summary>GitHub takes 65,536 characters in a report, with the other fields in it.</summary>
    internal const int LongestCode = 60_000;

    private const int LongestName = 60;
    private const int LongestDescription = 500;

    private readonly MainViewModel _main;
    private readonly ProfileItemViewModel _layout;
    private readonly PrivateText _privateText;
    private readonly HashSet<(string Layout, string Control)> _leftBehind = [];
    private CleanedLayout _cleaned = new([], [], new Dictionary<string, string>(), []);
    private string _name;
    private bool _wholeProfile;

    internal ShareLayoutViewModel(MainViewModel main, ProfileItemViewModel layout, bool wholeProfile, PrivateText? privateText = null)
    {
        _main = main;
        _layout = layout;
        _privateText = privateText ?? PrivateText.Here;
        _wholeProfile = wholeProfile || !HasChoice;
        _name = SuggestedName;
        Refresh();
    }

    /// <summary>Whether there is a page to choose instead of the profile.</summary>
    public bool HasChoice => _layout.PageLayouts.Count > 1;

    public string PageChoice => _layout.PageLayout.PageTitle;

    public string ProfileChoice => T($"All of {_layout.RootProfile.Name}");

    public bool WholeProfile
    {
        get => _wholeProfile;
        set
        {
            var suggested = _name == SuggestedName;
            if (SetProperty(ref _wholeProfile, value))
            {
                OnPropertyChanged(nameof(OnlyPage));
                if (suggested)
                {
                    Name = SuggestedName;
                }

                Refresh();
            }
        }
    }

    public bool OnlyPage
    {
        get => !WholeProfile;
        set => WholeProfile = !value;
    }

    private string SuggestedName => (WholeProfile ? _layout.RootProfile.Name : _layout.PageLayout.PageName ?? _layout.RootProfile.Name) is { } name && !_privateText.IsIn(name) ? name : string.Empty;

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                RefreshState();
            }
        }
    }

    /// <summary>The name shown with it. Not filled in: the name on the computer isn't one to publish.</summary>
    public string Author { get; set => SetProperty(ref field, value ?? string.Empty); } = string.Empty;

    public string Description { get; set => SetProperty(ref field, value ?? string.Empty); } = string.Empty;

    public static int NameLength => LongestName;

    public static int DescriptionLength => LongestDescription;

    /// <summary>Every control that goes along, with what it does and what stays behind.</summary>
    public IReadOnlyList<ShareKeyViewModel> Keys { get; private set => SetProperty(ref field, value); } = [];

    /// <summary>What was taken out of the pages themselves (a picture behind them, a name).</summary>
    public IReadOnlyList<string> LeftOutOfPages { get; private set => SetProperty(ref field, value); } = [];

    public bool HasLeftOutOfPages => LeftOutOfPages.Count > 0;

    /// <summary>"8 keys go along. Something was taken out of 2 of them."</summary>
    public string Summary { get; private set => SetProperty(ref field, value); } = string.Empty;

    /// <summary>Why it can't be shared yet; empty when it can.</summary>
    public string Problem { get; private set => SetProperty(ref field, value); } = string.Empty;

    public bool HasProblem => Problem.Length > 0;

    public bool CanShare => Problem.Length == 0;

    /// <summary>What happened after Share on GitHub.</summary>
    public string Result
    {
        get;
        internal set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(HasResult));
            }
        }
    } = string.Empty;

    public bool HasResult => Result.Length > 0;

    /// <summary>The layout as it goes out.</summary>
    internal SharedLayout ToShare() => new()
    {
        Name = Name.Trim(),
        Author = Author.Trim(),
        Description = Description.Trim(),
        MadeOn = PluginPlatforms.Current,
        Device = _main.SelectedDevice?.Identity?.Model ?? _main.SelectedDevice?.Name,
        Columns = LayoutMapper.ColumnsOf(_main.SelectedDevice?.Controls ?? []) is > 0 and var columns ? columns : null,
        Layouts = [.. _cleaned.Layouts.Select((layout, index) => index == 0 ? layout with { Name = Name.Trim() } : layout)],
        SharedWorkflows = _cleaned.SharedWorkflows.Count > 0 ? _cleaned.SharedWorkflows : null,
        Icons = _cleaned.Icons.Count > 0 ? _cleaned.Icons : null,
    };

    internal void SetShared(ShareKeyViewModel key, bool isShared)
    {
        if (isShared ? _leftBehind.Remove(key.Id) : _leftBehind.Add(key.Id))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        // All keys are listed, also those left behind; only the others are cleaned and counted.
        var (every, _) = _main.LayoutsToShare(_layout, WholeProfile, static (_, _) => false);
        var (layouts, workflows) = _main.LayoutsToShare(_layout, WholeProfile, (layout, control) => _leftBehind.Contains((layout, control)));
        _cleaned = _main.CleanToShare(layouts, workflows, _privateText);
        var clean = layouts.Zip(_cleaned.Layouts).ToDictionary(static pair => pair.First.Id, static pair => pair.Second, StringComparer.Ordinal);
        var order = (_main.SelectedDevice?.Controls ?? []).Select(static (control, index) => (control.Id, index)).ToDictionary(static pair => pair.Id, static pair => pair.index, StringComparer.OrdinalIgnoreCase);

        // A folder's keys go when the key that opens it does. Rows stay the same ones, so the focus stays on the box just ticked.
        var known = Keys.ToDictionary(static key => key.Id);
        List<ShareKeyViewModel> keys = [];
        foreach (var layout in every.Where(layout => clean.ContainsKey(layout.Id)))
        {
            foreach (var binding in layout.Bindings.OrderBy(binding => order.GetValueOrDefault(binding.ControlId, int.MaxValue)))
            {
                var id = (layout.Id, binding.ControlId);
                var key = known.GetValueOrDefault(id) ?? new ShareKeyViewModel(this, id, binding.Appearance.Text?.Trim() is { Length: > 0 } text ? text.ReplaceLineEndings(" ") : SharedLayoutPreview.NameOf(binding, _main));
                key.Update(
                    every.Count > 1 ? $"{LayoutContents.NameOf(layout, every)} · {_main.NameOfControl(binding.ControlId)}" : _main.NameOfControl(binding.ControlId),
                    GoesOut(clean[layout.Id].Bindings.FirstOrDefault(other => other.ControlId == binding.ControlId)),
                    [.. _cleaned.LeftOut.Where(left => left.LayoutId == layout.Id && left.ControlId == binding.ControlId).Select(static left => left.What)],
                    !_leftBehind.Contains(id));
                keys.Add(key);
            }
        }

        if (!keys.SequenceEqual(Keys))
        {
            Keys = keys;
        }

        LeftOutOfPages = [.. _cleaned.LeftOut.Where(static left => left.ControlId is null).Select(static left => left.What).Distinct()];
        OnPropertyChanged(nameof(HasLeftOutOfPages));
        RefreshState();
    }

    /// <summary>What a control's actions keep, in words.</summary>
    private string GoesOut(ControlBinding? binding) => binding is null ? string.Empty
        : string.Join(Environment.NewLine, LayoutContents.ActionsOf(binding)
            .Select(action => (Name: UnavailableAction.ActionName(action), Settings: LayoutContents.Describe(action, _main.FindActionItem(action))))
            .Select(static action => action.Settings.Length > 0 ? $"{action.Name}: {action.Settings.ReplaceLineEndings(", ")}" : action.Name));

    private void RefreshState()
    {
        Result = string.Empty;
        var shared = Keys.Count(static key => key.IsShared);
        var changed = Keys.Count(static key => key is { IsShared: true, HasLeftOut: true });
        Summary = Plural(shared, $"{shared} key goes along.", $"{shared} keys go along.")
            + (changed > 0 ? " " + Plural(changed, $"Something was taken out of {changed} of them.", $"Something was taken out of {changed} of them.") : string.Empty);
        Problem = shared == 0 ? T("There is nothing to share: put something on a key first.")
            : Name.Trim().Length == 0 ? T("Give it a name.")
            : ToShare().ToCode().Length > LongestCode ? T("This is too much for one layout. Share one page, or leave some keys out.")
            : string.Empty;
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(CanShare));
    }
}

/// <summary>A control in the list of what is shared.</summary>
public sealed class ShareKeyViewModel : ViewModelBase
{
    private readonly ShareLayoutViewModel _owner;
    private IReadOnlyList<string> _leftOut = [];
    private bool _isShared;

    internal ShareKeyViewModel(ShareLayoutViewModel owner, (string Layout, string Control) id, string name)
    {
        _owner = owner;
        Id = id;
        Name = name;
    }

    internal (string Layout, string Control) Id { get; }

    public string Name { get; }

    public string Where { get; private set; } = string.Empty;

    /// <summary>Its actions with the settings that go along.</summary>
    public string GoesOut { get; private set; } = string.Empty;

    public bool HasGoesOut => GoesOut.Length > 0;

    public bool HasLeftOut => _leftOut.Count > 0;

    public string LeftOut => HasLeftOut ? T($"Left out: {string.Join(", ", _leftOut)}") : string.Empty;

    public string ToggleName => T($"Share {Where}, {Name}");

    public bool IsShared
    {
        get => _isShared;
        set
        {
            if (value != _isShared)
            {
                _owner.SetShared(this, value);
            }
        }
    }

    internal void Update(string where, string goesOut, IReadOnlyList<string> leftOut, bool isShared)
    {
        (Where, GoesOut, _leftOut, _isShared) = (where, goesOut, leftOut, isShared);
        OnPropertyChanged(string.Empty);
    }
}
