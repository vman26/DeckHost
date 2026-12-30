using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Contracts;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The Automations page: every workflow with what starts it, when it last ran and a switch, and the values
/// (variables) they can use. A click opens a workflow in the editor.
/// </summary>
public sealed partial class AutomationsViewModel : ViewModelBase
{
    private readonly WorkflowRuns? _runs;
    private string _status = string.Empty;
    private Workflow? _deletedShared;
    private int _refreshQueued;

    public AutomationsViewModel(MainViewModel main, VariablesViewModel variables, WorkflowRuns? runs = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        Main = main;
        Variables = variables;
        _runs = runs;
        Refresh();
    }

    /// <summary>For the offer to undo.</summary>
    public MainViewModel Main { get; }

    public VariablesViewModel Variables { get; }

    public ObservableCollection<AutomationRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    /// <summary>What didn't work (no free key, a shared workflow that is still called).</summary>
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

    public bool HasStatus => _status.Length > 0;

    /// <summary>The page is shown.</summary>
    public void Start()
    {
        Main.LayoutsChanged += RefreshSoon;
        if (_runs is not null)
        {
            _runs.Started += RefreshSoon;
        }

        Refresh();
    }

    public void Stop()
    {
        Main.LayoutsChanged -= RefreshSoon;
        if (_runs is not null)
        {
            _runs.Started -= RefreshSoon;
        }
    }

    /// <summary>Changes that come together refresh the list once.</summary>
    private void RefreshSoon()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Volatile.Write(ref _refreshQueued, 0);
                Refresh();
            });
        }
    }

    public void Refresh()
    {
        var several = Main.HasSeveralDevices;
        List<AutomationRowViewModel> now =
        [
            .. Main.PlacedWorkflows().Select(placed => new AutomationRowViewModel(this, placed, several, _runs?.LastRun(placed.Layout.Id, placed.Control.Id))),
            .. Main.SharedWorkflows.Where(static shared => shared.Id is not null).OrderBy(static shared => shared.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(shared => new AutomationRowViewModel(this, shared, Main.CallersOf(shared.Id!))),
        ];

        // A row that says the same stays: a switch keeps its animation and an open menu its row.
        for (var index = 0; index < now.Count; index++)
        {
            if (index >= Rows.Count)
            {
                Rows.Add(now[index]);
            }
            else if (!Rows[index].SaysTheSame(now[index]))
            {
                Rows[index] = now[index];
            }
        }

        while (Rows.Count > now.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        OnPropertyChanged(nameof(HasRows));
    }

    [RelayCommand]
    public void New() => Status = Main.NewWorkflow() ?? string.Empty;

    [RelayCommand]
    public void NewShared() => Status = Main.NewSharedWorkflow() ?? string.Empty;

    internal void Turn(PlacedWorkflow placed, bool on) => Main.TurnWorkflow(placed, on);

    internal void Remove(AutomationRowViewModel row)
    {
        Status = string.Empty;
        if (row.Placed is { } placed)
        {
            Main.RemoveWorkflow(placed);
        }
        else if (row.Shared is { Id: { } id } shared)
        {
            if (Main.DeleteSharedWorkflow(id) is { } problem)
            {
                Status = problem;
                return;
            }

            _deletedShared = shared;
            OnPropertyChanged(nameof(DeletedShared));
            OnPropertyChanged(nameof(HasDeletedShared));
        }

        Refresh();
    }

    /// <summary>The shared workflow that was just deleted; Undo puts it back.</summary>
    public string DeletedShared => _deletedShared is { } deleted ? T($"{deleted.Name} deleted") : string.Empty;

    public bool HasDeletedShared => _deletedShared is not null;

    [RelayCommand]
    public void PutBackShared()
    {
        if (_deletedShared is { } deleted)
        {
            Main.SaveSharedWorkflow(deleted);
        }

        DismissDeletedShared();
        Refresh();
    }

    [RelayCommand]
    public void DismissDeletedShared()
    {
        _deletedShared = null;
        OnPropertyChanged(nameof(DeletedShared));
        OnPropertyChanged(nameof(HasDeletedShared));
    }

    /// <summary>"Today 19:02", "Yesterday 08:31", or the date.</summary>
    internal static string When(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } time)
        {
            return T("Never");
        }

        var local = time.ToLocalTime();
        var days = (now.ToLocalTime().Date - local.Date).Days;
        var clock = local.ToString("t", CultureInfo.CurrentCulture);
        return days switch
        {
            <= 0 => T($"Today {clock}"),
            1 => T($"Yesterday {clock}"),
            _ => local.ToString("d", CultureInfo.CurrentCulture),
        };
    }
}

/// <summary>One workflow in the list: on a control, or a shared one that others call.</summary>
public sealed partial class AutomationRowViewModel : ViewModelBase
{
    private const int StepsShown = 3;
    private const uint IconColor = 0xFF94A3B8;

    private readonly AutomationsViewModel _owner;
    private bool _isOn;

    internal AutomationRowViewModel(AutomationsViewModel owner, PlacedWorkflow placed, bool showDevice, DateTimeOffset? lastRun)
        : this(owner, placed.Workflow)
    {
        Placed = placed;
        _isOn = !placed.Workflow.IsOff;
        var ownText = placed.Binding.Appearance.Text;
        Name = !string.IsNullOrWhiteSpace(placed.Workflow.Name) ? placed.Workflow.Name
            : !string.IsNullOrWhiteSpace(ownText) ? ownText.ReplaceLineEndings(" ")
            : FirstAction?.Name ?? T("Workflow");
        var layout = placed.Layout;
        var place = layout.IsRoot ? layout.Name : $"{layout.RootProfile.Name}, {(layout.IsFolder ? layout.Name : layout.PageTitle)}";
        Place = T($"{Numbered(placed.Control.DisplayName)} on {place}") + (showDevice ? $" · {placed.Device.Name}" : string.Empty);

        // Its key starts it, or something else: then that is what counts, and the tool tip says where it is.
        var others = placed.Workflow.Nodes.Where(static node => node.Kind == WorkflowNodeKinds.Trigger && WorkflowTriggers.IsEvent(TriggerOf(node))).Select(WorkflowNodeTypes.Summarize).Distinct().ToList();
        var byControl = placed.Workflow.Nodes.Any(static node => node.Kind == WorkflowNodeKinds.Trigger && !WorkflowTriggers.IsEvent(TriggerOf(node)));
        StartedBy = string.Join(" · ", byControl ? [Place, .. others] : others.Count > 0 ? others : [T("Nothing starts it yet")]);
        LastRun = AutomationsViewModel.When(lastRun, DateTimeOffset.Now);
    }

    internal AutomationRowViewModel(AutomationsViewModel owner, Workflow shared, IReadOnlyList<string> callers)
        : this(owner, shared)
    {
        Shared = shared;
        Name = shared.Name ?? shared.Id!;
        Place = T("Shared: other workflows run it with a Call workflow node");
        StartedBy = callers.Count == 0 ? T("Shared, not used yet") : Plural(callers.Count, $"Shared, called by 1 workflow", $"Shared, called by {callers.Count} workflows");
        LastRun = string.Empty;
    }

    private AutomationRowViewModel(AutomationsViewModel owner, Workflow workflow)
    {
        _owner = owner;
        var steps = InOrder(workflow).ToList();
        FirstAction = steps.Select(node => owner.Main.FindAction(node.Action)).FirstOrDefault(static action => action is not null);
        Icon = FirstAction?.Icon ?? ListIcon.From(Icons.Workflow, IconColor, Icons.Workflow);
        var shown = string.Join(", ", steps.Take(StepsShown).Select(node =>
            node.Kind == WorkflowNodeKinds.Call && node.Title is null
                ? T($"Call {owner.Main.SharedWorkflows.FirstOrDefault(shared => shared.Id == node.EffectiveSettings.Get(WorkflowKeys.Workflow))?.Name ?? "…"}")
                : WorkflowNodeTypes.Summarize(node)));
        Steps = steps.Count == 0 ? T("No steps yet: click to add them")
            : steps.Count > StepsShown ? T($"{shown} and {steps.Count - StepsShown} more")
            : shown;
    }

    private ActionItemViewModel? FirstAction { get; }

    internal PlacedWorkflow? Placed { get; }

    internal Workflow? Shared { get; }

    public ListIcon Icon { get; }

    public string Name { get; } = string.Empty;

    public string Steps { get; }

    public string StartedBy { get; } = string.Empty;

    /// <summary>Which key it is on.</summary>
    public string Place { get; } = string.Empty;

    public string LastRun { get; } = string.Empty;

    public bool IsPlaced => Placed is not null;

    public string DeleteLabel => IsPlaced ? T("Remove from the key") : T("Delete");

    /// <summary>Whether what starts it works.</summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (Placed is { } placed && SetProperty(ref _isOn, value))
            {
                _owner.Turn(placed, value);
            }
        }
    }

    internal bool SaysTheSame(AutomationRowViewModel other) =>
        (Name, Steps, StartedBy, Place, LastRun, IsOn, Icon) == (other.Name, other.Steps, other.StartedBy, other.Place, other.LastRun, other.IsOn, other.Icon) &&
        Placed?.Layout.Id == other.Placed?.Layout.Id && Placed?.Control.Id == other.Placed?.Control.Id &&
        Equals(Placed?.Workflow, other.Placed?.Workflow) && Shared?.Id == other.Shared?.Id && Equals(Shared, other.Shared);

    [RelayCommand]
    public void Open()
    {
        if (Placed is { } placed)
        {
            _owner.Main.OpenWorkflow(placed);
        }
        else if (Shared?.Id is { } id)
        {
            _owner.Main.OpenSharedWorkflow(id);
        }
    }

    [RelayCommand]
    public void Delete() => _owner.Remove(this);

    private static string TriggerOf(WorkflowNode node) => node.EffectiveSettings.Get(WorkflowKeys.On, WorkflowTriggers.Down);

    /// <summary>The steps in the order they run, from the triggers on; nodes nothing leads to come last.</summary>
    private static IEnumerable<WorkflowNode> InOrder(Workflow workflow)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<WorkflowNode>(workflow.Nodes.Where(static node => node.Kind == WorkflowNodeKinds.Trigger));
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (!seen.Add(node.Id))
            {
                continue;
            }

            if (node.Kind != WorkflowNodeKinds.Trigger)
            {
                yield return node;
            }

            foreach (var next in workflow.Links.Where(link => link.From == node.Id).Select(link => workflow.Find(link.To)).OfType<WorkflowNode>())
            {
                queue.Enqueue(next);
            }
        }
    }
}
