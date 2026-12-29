using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.Plugin.AiSessions;

/// <summary>Where a key is: the same control can hold different actions in different layouts.</summary>
internal readonly record struct KeyPlace(string DeviceId, string ProfileId, string ControlId)
{
    public static KeyPlace Of(ActionContext context) => new(context.DeviceId, context.ProfileId, context.ControlId);

    public static KeyPlace Of(IRenderContext context) => new(context.DeviceId, context.ProfileId, context.ControlId);
}

/// <summary>The plugin's keys that are on a device now.</summary>
internal sealed class KeyRegistry
{
    private readonly Lock _sync = new();
    private readonly Dictionary<KeyPlace, (string Action, IActionHost Host, ActionSettings Settings)> _keys = [];

    /// <summary>How long an app that can't ask itself meanwhile waits for the deck: not at all without an Allow or Deny key in view.</summary>
    public TimeSpan AnswerWait
    {
        get
        {
            lock (_sync)
            {
                return TimeSpan.FromSeconds(_keys.Values
                    .Where(static key => key.Action is AnswerAction.AllowId or AnswerAction.DenyId)
                    .Select(static key => Math.Clamp(key.Settings.GetInt(AnswerAction.WaitKey, AgentHub.DefaultWaitSeconds), 0, 300))
                    .DefaultIfEmpty(0)
                    .Max());
            }
        }
    }

    public void Appear(string action, ActionContext context)
    {
        lock (_sync)
        {
            _keys[KeyPlace.Of(context)] = (action, context.Host, context.Settings);
        }
    }

    public void Disappear(string action, ActionContext context)
    {
        lock (_sync)
        {
            var place = KeyPlace.Of(context);
            if (_keys.TryGetValue(place, out var key) && key.Action == action)
            {
                _keys.Remove(place);
            }
        }
    }

    /// <summary>The settings a key was last drawn with: they can change while it is in view.</summary>
    public void Update(KeyPlace place, ActionSettings settings)
    {
        lock (_sync)
        {
            if (_keys.TryGetValue(place, out var key) && key.Settings != settings)
            {
                _keys[place] = key with { Settings = settings };
            }
        }
    }

    /// <summary>
    /// Which of the sessions an automatic AI Session key shows: the first such key of the layout (by
    /// control number) the first session, the next key the next one. Keys for the same app share a row.
    /// </summary>
    public int SlotOf(KeyPlace place, string app)
    {
        lock (_sync)
        {
            return _keys
                .Where(pair => pair.Value.Action == SessionAction.ActionId && pair.Key.DeviceId == place.DeviceId && pair.Key.ProfileId == place.ProfileId && pair.Key != place &&
                               pair.Value.Settings.Get(SessionAction.FolderKey).Length == 0 && pair.Value.Settings.Get(SessionAction.AppKey, SessionAction.AnyApp) == app)
                .Count(pair => Compare(pair.Key.ControlId, place.ControlId) < 0);
        }
    }

    public void RequestRender()
    {
        List<(string DeviceId, IActionHost Host)> devices;
        lock (_sync)
        {
            devices = [.. _keys.Select(static pair => (pair.Key.DeviceId, pair.Value.Host)).DistinctBy(static device => device.DeviceId)];
        }

        foreach (var (deviceId, host) in devices)
        {
            host.RequestRender(deviceId);
        }
    }

    public void RequestRender(string deviceId)
    {
        IActionHost? host;
        lock (_sync)
        {
            host = _keys.FirstOrDefault(pair => pair.Key.DeviceId == deviceId).Value.Host;
        }

        host?.RequestRender(deviceId);
    }

    /// <summary><c>key.10</c> comes after <c>key.9</c>.</summary>
    private static int Compare(string left, string right)
    {
        var (leftKind, leftNumber) = Split(left);
        var (rightKind, rightNumber) = Split(right);
        var kind = string.CompareOrdinal(leftKind, rightKind);
        return kind != 0 ? kind : leftNumber != rightNumber ? leftNumber.CompareTo(rightNumber) : string.CompareOrdinal(left, right);

        static (string Kind, int Number) Split(string id)
        {
            var dot = id.LastIndexOf('.');
            return dot >= 0 && int.TryParse(id.AsSpan(dot + 1), out var number) ? (id[..dot], number) : (id, 0);
        }
    }
}
