using DeckHost.Contracts;
using DeckHost.Contracts.Models;

namespace DeckHost.Core.Workflows;

/// <summary>
/// What decides whether an event (a variable changed, an app came to the front, a timer is due)
/// starts a trigger node: pure checks on the node's settings, and the guard that stops an event
/// that keeps causing itself.
/// </summary>
public static class WorkflowEvents
{
    /// <summary>Whether a "variable changes" trigger node is about this variable (and this new value).</summary>
    public static bool MatchesVariable(WorkflowNode node, string variableKey, string value)
    {
        ArgumentNullException.ThrowIfNull(node);
        var settings = node.EffectiveSettings;
        var name = settings.Get(WorkflowKeys.Name);
        if (name.Trim().Length == 0 || !string.Equals(VariableKeys.UserVariable(name), variableKey, StringComparison.Ordinal))
        {
            return false;
        }

        var wanted = settings.Get(WorkflowKeys.Value);
        return wanted.Length == 0 || string.Equals(wanted.Trim(), (value ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same, for the workflow on one control: a trigger node's scope decides which variable it means.</summary>
    public static bool MatchesVariable(WorkflowNode node, string variableKey, string value, WorkflowScope scope)
    {
        ArgumentNullException.ThrowIfNull(node);
        var settings = node.EffectiveSettings;
        var name = settings.Get(WorkflowKeys.Name);
        if (name.Trim().Length == 0 || !string.Equals(WorkflowScopes.KeyOf(settings, name, scope), variableKey, StringComparison.Ordinal))
        {
            return false;
        }

        var wanted = settings.Get(WorkflowKeys.Value);
        return wanted.Length == 0 || string.Equals(wanted.Trim(), (value ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether an "app comes to the front" trigger node is about this app (part of its name; an empty setting matches no app).</summary>
    public static bool MatchesApp(WorkflowNode node, string app)
    {
        ArgumentNullException.ThrowIfNull(node);
        var part = node.EffectiveSettings.Get(WorkflowKeys.App).Trim();
        return part.Length > 0 && !string.IsNullOrEmpty(app) && app.Contains(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The trigger nodes of a workflow that start on <paramref name="trigger"/>; none while it is turned off.</summary>
    public static IEnumerable<WorkflowNode> TriggerNodes(Workflow? workflow, string trigger) =>
        (workflow is null or { IsOff: true } ? [] : workflow.Nodes).Where(node => node.Kind == WorkflowNodeKinds.Trigger &&
                                             node.EffectiveSettings.Get(WorkflowKeys.On, WorkflowTriggers.Down) == trigger);

    /// <summary>Whether a hotkey, webhook or device trigger node works now, given whether its layout is shown.</summary>
    public static bool IsActive(WorkflowNode node, bool shown)
    {
        ArgumentNullException.ThrowIfNull(node);
        return shown || node.EffectiveSettings.Get(WorkflowKeys.Active, WorkflowKeys.ActiveAlways) != WorkflowKeys.ActiveShown;
    }

    /// <summary>Whether a hotkey trigger node waits for this combination (as it was written in the node).</summary>
    public static bool MatchesHotkey(WorkflowNode node, string keys)
    {
        ArgumentNullException.ThrowIfNull(node);
        return keys.Length > 0 && string.Equals(node.EffectiveSettings.Get(WorkflowKeys.Hotkey).Trim(), keys, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a webhook trigger node has this name.</summary>
    public static bool MatchesHook(WorkflowNode node, string name)
    {
        ArgumentNullException.ThrowIfNull(node);
        return name.Length > 0 && string.Equals(node.EffectiveSettings.Get(WorkflowKeys.Hook).Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a "device connects" (or disconnects) trigger node is about this device (part of its name or its id; empty: any).</summary>
    public static bool MatchesDevice(WorkflowNode node, string deviceId, string deviceName)
    {
        ArgumentNullException.ThrowIfNull(node);
        var part = node.EffectiveSettings.Get(WorkflowKeys.Device).Trim();
        return part.Length == 0 || deviceName.Contains(part, StringComparison.OrdinalIgnoreCase) || string.Equals(deviceId, part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The time between runs of a timer trigger node, kept within what is allowed.</summary>
    public static TimeSpan EveryOf(WorkflowNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return TimeSpan.FromSeconds(Math.Clamp(node.EffectiveSettings.GetInt(WorkflowKeys.Every, 60), WorkflowKeys.MinEverySeconds, WorkflowKeys.MaxEverySeconds));
    }
}

/// <summary>
/// Stops an event trigger that keeps causing itself (a workflow that changes the variable it
/// starts on): more than <see cref="Limit"/> starts within <see cref="Window"/> pause that
/// trigger for <see cref="Pause"/>.
/// </summary>
public sealed class WorkflowEventThrottle
{
    public const int Limit = 20;

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, Queue<DateTime>> _starts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _pausedUntil = new(StringComparer.Ordinal);

    /// <summary>Whether the trigger may start now. <paramref name="justPaused"/> is true on the call that pauses it.</summary>
    public bool Allow(string key, DateTime now, out bool justPaused)
    {
        justPaused = false;
        if (_pausedUntil.TryGetValue(key, out var until))
        {
            if (now < until)
            {
                return false;
            }

            _pausedUntil.Remove(key);
            _starts.Remove(key);
        }

        if (!_starts.TryGetValue(key, out var queue))
        {
            queue = new Queue<DateTime>();
            _starts[key] = queue;
        }

        while (queue.Count > 0 && now - queue.Peek() > Window)
        {
            queue.Dequeue();
        }

        if (queue.Count >= Limit)
        {
            _pausedUntil[key] = now + Pause;
            justPaused = true;
            return false;
        }

        queue.Enqueue(now);
        return true;
    }

    /// <summary>Forgets everything (the profile changed or the host stopped).</summary>
    public void Reset()
    {
        _starts.Clear();
        _pausedUntil.Clear();
    }
}
