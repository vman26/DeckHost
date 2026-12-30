using System.Globalization;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace DeckHost.Core.Workflows;

/// <summary>One step in a <see cref="KeyList"/>: an action and how long it waits first.</summary>
/// <param name="AsLongPress">The action gets a long press instead of a press (a Counter resets).</param>
public sealed record KeyListStep(ActionReference Action, int DelayMs = 0, bool AsLongPress = false);

/// <summary>
/// Everything a control does, as the one list that Setup shows: steps for a press (the same every
/// time, or two sets that take turns), for pressing twice and for holding. It is not a format of
/// its own: <see cref="Of"/> reads it from a plain action, a Multi Action, a Multi Action Switch,
/// Key Logic or a workflow made by the list, and <see cref="KindFrom"/> says what it is saved as.
/// </summary>
public sealed record KeyList
{
    /// <summary>What a press runs; on a knob or a swipe also what a turn or swipe runs. With <see cref="TakesTurns"/> the first press.</summary>
    public IReadOnlyList<KeyListStep> Press { get; init; } = [];

    /// <summary>With <see cref="TakesTurns"/>: what the second press runs.</summary>
    public IReadOnlyList<KeyListStep> SecondPress { get; init; } = [];

    public IReadOnlyList<KeyListStep> PressTwice { get; init; } = [];

    public IReadOnlyList<KeyListStep> Hold { get; init; } = [];

    /// <summary>The first press runs <see cref="Press"/>, the next one <see cref="SecondPress"/>, and so on.</summary>
    public bool TakesTurns { get; init; }

    /// <summary>A press can only be told from pressing twice and holding when the key is let go.</summary>
    public bool RunsOnRelease => PressTwice.Count > 0 || Hold.Count > 0;

    private IEnumerable<KeyListStep> All => Press.Concat(SecondPress).Concat(PressTwice).Concat(Hold);

    /// <summary>
    /// What the list is saved as. A control keeps the kind it had while that can do what the list
    /// says, so profiles and imports aren't converted by looking at them. A plain action that gets
    /// more becomes a workflow, which keeps showing that action (a mute key still shows whether the
    /// microphone is muted).
    /// </summary>
    /// <param name="before">What the control was; null for an empty one.</param>
    /// <param name="needsWorkflow">An action in it can only be a part of a workflow (a Counter).</param>
    public ProfileActionKind KindFrom(ProfileActionKind? before, bool needsWorkflow = false)
    {
        var onlyPress = !RunsOnRelease;
        needsWorkflow |= All.Any(static step => step.AsLongPress);
        return before switch
        {
            null or ProfileActionKind.Single or ProfileActionKind.Workflow when !TakesTurns && onlyPress && Press is [{ DelayMs: 0, AsLongPress: false }]
                => ProfileActionKind.Single,
            _ when needsWorkflow => ProfileActionKind.Workflow,
            _ when TakesTurns => onlyPress ? ProfileActionKind.MultiActionSwitch : ProfileActionKind.Workflow,
            ProfileActionKind.KeyLogic => ProfileActionKind.KeyLogic,
            ProfileActionKind.MultiAction or ProfileActionKind.MultiActionSwitch => onlyPress ? ProfileActionKind.MultiAction : ProfileActionKind.KeyLogic,
            _ => ProfileActionKind.Workflow,
        };
    }

    /// <summary>The list as the steps of a Multi Action, Multi Action Switch or Key Logic.</summary>
    public IReadOnlyList<MultiActionStep> ToSteps(ProfileActionKind kind)
    {
        var sets = kind switch
        {
            ProfileActionKind.MultiActionSwitch => new[] { (Press, (string?)StepGroups.First), (SecondPress, StepGroups.Second) },
            ProfileActionKind.KeyLogic => [(Press, StepGroups.Press), (PressTwice, StepGroups.DoublePress), (Hold, StepGroups.Hold)],
            _ => [(Press, null)],
        };
        return [.. sets.SelectMany(static set => set.Item1.Select(step => (Step: step, Group: set.Item2)))
            .Select(static (one, index) => new MultiActionStep(index, one.Step.Action) { Group = one.Group, DelayMs = one.Step.DelayMs })];
    }

    /// <summary>The list a binding stands for; null for a workflow with more in it than a list can show.</summary>
    public static KeyList? Of(ControlBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        IReadOnlyList<KeyListStep> Set(string group) =>
            [.. binding.Steps.Where(step => StepGroups.Of(step, binding.ActionKind) == group).OrderBy(static step => step.Order).Select(static step => new KeyListStep(step.Action, step.DelayMs))];

        return binding.ActionKind switch
        {
            ProfileActionKind.Single => new KeyList { Press = [new KeyListStep(binding.Action)] },
            ProfileActionKind.MultiAction => new KeyList { Press = [.. binding.Steps.OrderBy(static step => step.Order).Select(static step => new KeyListStep(step.Action, step.DelayMs))] },
            ProfileActionKind.MultiActionSwitch => new KeyList { Press = Set(StepGroups.First), SecondPress = Set(StepGroups.Second), TakesTurns = true },
            ProfileActionKind.KeyLogic => new KeyList { Press = Set(StepGroups.Press), PressTwice = Set(StepGroups.DoublePress), Hold = Set(StepGroups.Hold) },
            ProfileActionKind.Workflow when binding.Workflow is { IsKeyList: true } workflow => FromWorkflow(workflow),
            _ => null,
        };
    }

    // ---------------------------------------------------------------- as a workflow

    /// <summary>The list as a workflow that does the same and shows its first action on the control.</summary>
    /// <param name="inputs">The control's inputs: turns and swipes run the same steps as a press, as they do for a Multi Action.</param>
    public Workflow ToWorkflow(InputCapabilities inputs)
    {
        var nodes = new List<WorkflowNode>();
        var links = new List<WorkflowLink>();
        var shown = false;
        var row = 0;

        WorkflowNode Add(string kind, int column, ActionSettings? settings = null, ActionReference? action = null)
        {
            var node = new WorkflowNode($"n{nodes.Count + 1}", kind, WorkflowConverter.Left + (column * WorkflowConverter.ColumnWidth), WorkflowConverter.Top + (row * WorkflowConverter.RowHeight))
            {
                Settings = settings,
                Action = action,
            };
            nodes.Add(node);
            return node;
        }

        WorkflowNode Trigger(string on) => Add(WorkflowNodeKinds.Trigger, 0, new ActionSettings([new(WorkflowKeys.On, on)]));

        void Chain(IReadOnlyList<(string Id, string Port)> from, IReadOnlyList<KeyListStep> steps, int column)
        {
            void Append(WorkflowNode node)
            {
                links.AddRange(from.Select(end => new WorkflowLink(end.Id, end.Port, node.Id)));
                from = [(node.Id, WorkflowPorts.Next)];
            }

            foreach (var step in steps)
            {
                if (step.DelayMs > 0)
                {
                    Append(Add(WorkflowNodeKinds.Wait, column++, new ActionSettings([new(WorkflowKeys.Milliseconds, step.DelayMs.ToString(CultureInfo.InvariantCulture))])));
                }

                var settings = new List<KeyValuePair<string, string>>();
                if (step.AsLongPress)
                {
                    settings.Add(new(WorkflowKeys.RunAs, WorkflowKeys.RunAsLongPress));
                }

                if (!shown)
                {
                    settings.Add(new(WorkflowKeys.ShowOnControl, "true"));
                    shown = true;
                }

                Append(Add(WorkflowNodeKinds.Action, column++, settings.Count == 0 ? null : new ActionSettings(settings), step.Action));
            }
        }

        if (Press.Count > 0 || SecondPress.Count > 0)
        {
            var starts = new List<(string, string)>();
            foreach (var trigger in PressTriggers(inputs))
            {
                starts.Add((Trigger(trigger).Id, WorkflowPorts.Next));
                row++;
            }

            row = 0;
            if (TakesTurns)
            {
                var toggle = Add(WorkflowNodeKinds.Toggle, 1);
                links.AddRange(starts.Select(start => new WorkflowLink(start.Item1, start.Item2, toggle.Id)));
                Chain([(toggle.Id, WorkflowPorts.First)], Press, 2);
                row++;
                Chain([(toggle.Id, WorkflowPorts.Second)], SecondPress, 2);
            }
            else
            {
                Chain(starts, Press, 1);
            }

            row = Math.Max(starts.Count, row + 1);
        }

        foreach (var (steps, trigger) in new[] { (PressTwice, WorkflowTriggers.DoublePress), (Hold, WorkflowTriggers.Hold) })
        {
            if (steps.Count > 0)
            {
                Chain([(Trigger(trigger).Id, WorkflowPorts.Next)], steps, 1);
                row++;
            }
        }

        return new Workflow { Nodes = nodes, Links = links, IsKeyList = true, WhileRunning = WorkflowConcurrency.Parallel };
    }

    private IEnumerable<string> PressTriggers(InputCapabilities inputs)
    {
        if (inputs.HasFlag(InputCapabilities.Press))
        {
            yield return RunsOnRelease ? WorkflowTriggers.Tap : WorkflowTriggers.Down;
        }

        if (inputs.HasFlag(InputCapabilities.Rotate))
        {
            yield return WorkflowTriggers.RotateLeft;
            yield return WorkflowTriggers.RotateRight;
        }

        if (inputs.HasFlag(InputCapabilities.Swipe))
        {
            yield return WorkflowTriggers.SwipeLeft;
            yield return WorkflowTriggers.SwipeRight;
        }
    }

    private static bool StartsPress(string trigger) => trigger is WorkflowTriggers.Down or WorkflowTriggers.Tap
        or WorkflowTriggers.RotateLeft or WorkflowTriggers.RotateRight or WorkflowTriggers.SwipeLeft or WorkflowTriggers.SwipeRight;

    /// <summary>Reads the list back. Anything a list can't show (a condition, a retry, a link of its own) makes it a workflow: null.</summary>
    private static KeyList? FromWorkflow(Workflow workflow)
    {
        if (workflow.WhileRunning != WorkflowConcurrency.Parallel)
        {
            return null;
        }

        var used = 0;
        IReadOnlyList<KeyListStep>? Chain(string from, string port)
        {
            var steps = new List<KeyListStep>();
            var delay = 0;
            while (steps.Count <= workflow.Nodes.Count)
            {
                var next = workflow.LinksFrom(from, port).ToList();
                if (next.Count == 0)
                {
                    return delay == 0 ? steps : null;
                }

                if (next.Count > 1 || workflow.Find(next[0].To) is not { Title: null } node)
                {
                    return null;
                }

                used++;
                switch (node.Kind)
                {
                    case WorkflowNodeKinds.Wait when delay == 0 && node.EffectiveSettings.Count == 1 &&
                                                     node.EffectiveSettings.GetInt(WorkflowKeys.Milliseconds, 0) is > 0 and <= StepGroups.MaxDelayMs and var wait:
                        delay = wait;
                        break;
                    case WorkflowNodeKinds.Action when node.Action is { } action && !workflow.LinksFrom(node.Id, WorkflowPorts.Error).Any() &&
                                                       node.EffectiveSettings.All(static setting => setting.Key is WorkflowKeys.RunAs or WorkflowKeys.ShowOnControl):
                        steps.Add(new KeyListStep(action, delay, node.EffectiveSettings.Get(WorkflowKeys.RunAs) == WorkflowKeys.RunAsLongPress));
                        delay = 0;
                        break;
                    default:
                        return null;
                }

                from = node.Id;
                port = WorkflowPorts.Next;
            }

            return null;
        }

        var list = new KeyList();
        string? pressTarget = null;
        foreach (var trigger in workflow.Nodes.Where(static node => node.Kind == WorkflowNodeKinds.Trigger))
        {
            used++;
            var on = trigger.EffectiveSettings.Get(WorkflowKeys.On);
            if (trigger.Title is not null || trigger.EffectiveSettings.Count != 1 || workflow.LinksFrom(trigger.Id, WorkflowPorts.Next).ToList() is not [var link])
            {
                return null;
            }

            if (StartsPress(on))
            {
                // A press, turns and swipes all run the same steps.
                if (pressTarget is not null)
                {
                    if (link.To != pressTarget)
                    {
                        return null;
                    }

                    continue;
                }

                pressTarget = link.To;
                if (workflow.Find(link.To) is { Kind: WorkflowNodeKinds.Toggle, Title: null } toggle)
                {
                    used++;
                    if (Chain(toggle.Id, WorkflowPorts.First) is not { } first || Chain(toggle.Id, WorkflowPorts.Second) is not { } second)
                    {
                        return null;
                    }

                    list = list with { Press = first, SecondPress = second, TakesTurns = true };
                }
                else if (Chain(trigger.Id, WorkflowPorts.Next) is { } press)
                {
                    list = list with { Press = press };
                }
                else
                {
                    return null;
                }
            }
            else if (on is WorkflowTriggers.DoublePress or WorkflowTriggers.Hold && Chain(trigger.Id, WorkflowPorts.Next) is { } steps)
            {
                if ((on == WorkflowTriggers.Hold ? list.Hold : list.PressTwice).Count > 0)
                {
                    return null;
                }

                list = on == WorkflowTriggers.Hold ? list with { Hold = steps } : list with { PressTwice = steps };
            }
            else
            {
                return null;
            }
        }

        // A node that isn't linked, or is reached twice, isn't in the list.
        return used == workflow.Nodes.Count ? list : null;
    }

    // Records compare lists by reference; compare their contents.
    public bool Equals(KeyList? other) =>
        other is not null && TakesTurns == other.TakesTurns && Press.SequenceEqual(other.Press) && SecondPress.SequenceEqual(other.SecondPress) &&
        PressTwice.SequenceEqual(other.PressTwice) && Hold.SequenceEqual(other.Hold);

    public override int GetHashCode() => HashCode.Combine(TakesTurns, Press.Count, SecondPress.Count, PressTwice.Count, Hold.Count);
}
