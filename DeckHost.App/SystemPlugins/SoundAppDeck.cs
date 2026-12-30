using DeckHost.App.Platform;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DeckHost.App.SystemPlugins;

internal enum SoundAppRole
{
    /// <summary>No app for this key now.</summary>
    Free,
    App,
    /// <summary>Shows the next apps: there are more than keys.</summary>
    More,
    VolumeDown,
    Mute,
    VolumeUp,
}

/// <summary>What a control that shows the sound apps is now.</summary>
/// <param name="App">The app shown, or the picked one the volume controls act on (a process name; the pinned name while that app is closed).</param>
/// <param name="IsPicked">The app is the picked one.</param>
/// <param name="IsPinned">The user set this app; it stays when the app closes.</param>
internal sealed record SoundAppPlace(SoundAppRole Role, string? App = null, bool IsPicked = false, bool IsPinned = false);

/// <summary>
/// Which app is on which App Volume control, and which one is picked. Apps keep their place: one that
/// closes only frees its own control, and gets it back if it is still free. Keys and knobs of a layout
/// each hold the apps on their own. Thread-safe; knows nothing of the system or of drawing.
/// </summary>
/// <param name="clock">Milliseconds, for letting go of a picked app.</param>
internal sealed class SoundAppDeck(Func<long>? clock = null)
{
    private const string KnobPrefix = "encoder.";

    /// <summary>A picked app and its three volume controls.</summary>
    private const int ControlRun = 4;

    private readonly Lock _lock = new();
    private readonly Func<long> _clock = clock ?? (static () => Environment.TickCount64);
    private readonly Dictionary<string, Group> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Pick> _picks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _followed = new(StringComparer.Ordinal);

    /// <summary>A device's controls, to keep the volume controls in the picked key's row (set by the app; none: reading order only).</summary>
    public Func<string, IReadOnlyList<PhysicalControl>>? ControlsOf { get; set; }

    /// <summary>What keys show, by the id of a layout whose profile has a look of its own. Replaced as a whole, never changed.</summary>
    public IReadOnlyDictionary<string, SoundAppParts> Looks { get; set; } = new Dictionary<string, SoundAppParts>();

    /// <summary>The look the layout's profile chose; null for the one in DeckHost's settings.</summary>
    public SoundAppParts? LookOf(string layoutId) => Looks.GetValueOrDefault(layoutId);

    public static bool IsKnob(string controlId) => controlId.StartsWith(KnobPrefix, StringComparison.Ordinal);

    public void Appear(string deviceId, string profileId, string controlId, string pinned)
    {
        lock (_lock)
        {
            GroupOf(deviceId, profileId, controlId).Places[controlId] = pinned;
        }
    }

    public void Disappear(string deviceId, string profileId, string controlId)
    {
        lock (_lock)
        {
            GroupOf(deviceId, profileId, controlId).Places.Remove(controlId);
            if (_picks.TryGetValue(deviceId, out var pick) && pick.ProfileId == profileId && pick.ControlId == controlId)
            {
                _picks.Remove(deviceId);
            }
        }
    }

    /// <summary>What the control is, with the apps that have sound now.</summary>
    public SoundAppPlace PlaceOf(string deviceId, string profileId, string controlId, IReadOnlyList<AudioApp> apps, SoundAppOptions options)
    {
        lock (_lock)
        {
            var group = GroupOf(deviceId, profileId, controlId);
            if (!group.Places.TryGetValue(controlId, out var pinned))
            {
                return new SoundAppPlace(SoundAppRole.Free);
            }

            group.Arrange(apps, options);
            if (CurrentPick(deviceId, apps, options) is { } pick && pick.ProfileId == profileId && !IsKnob(controlId))
            {
                if (pick.ControlId == controlId)
                {
                    return new SoundAppPlace(SoundAppRole.App, pick.App, IsPicked: true, IsPinned: pinned.Length > 0);
                }

                if (options.ControlsOnNearbyKeys && ControlRoles(deviceId, group, pick.ControlId).TryGetValue(controlId, out var role))
                {
                    return new SoundAppPlace(role, pick.App);
                }
            }

            return pinned.Length > 0
                ? new SoundAppPlace(SoundAppRole.App, AppVolume.Find(apps, pinned)?.Id ?? pinned, IsPinned: true)
                : group.AutomaticPlace(controlId);
        }
    }

    /// <summary>Picks the control's app, or lets go of it when it was picked.</summary>
    public void TogglePick(string deviceId, string profileId, string controlId, string app)
    {
        lock (_lock)
        {
            if (_picks.TryGetValue(deviceId, out var pick) && pick.ControlId == controlId && pick.ProfileId == profileId)
            {
                _picks.Remove(deviceId);
                return;
            }

            _picks[deviceId] = new Pick(profileId, controlId, app, _clock());
            _followed[deviceId] = app;
        }
    }

    public void LetGo(string deviceId)
    {
        lock (_lock)
        {
            _picks.Remove(deviceId);
        }
    }

    /// <summary>The picked app is in use: it is let go later.</summary>
    public void KeepPick(string deviceId, string app)
    {
        lock (_lock)
        {
            if (_picks.TryGetValue(deviceId, out var pick) && string.Equals(pick.App, app, StringComparison.OrdinalIgnoreCase))
            {
                _picks[deviceId] = pick with { UsedAt = _clock() };
            }
        }
    }

    /// <summary>
    /// The app picked last on the device, for a control that follows the pick. It stays after the pick
    /// is let go, so that a knob set aside for it never goes dead. Empty before the first pick.
    /// </summary>
    public string FollowedApp(string deviceId)
    {
        lock (_lock)
        {
            return _followed.GetValueOrDefault(deviceId, string.Empty);
        }
    }

    /// <summary>Shows the next (or previous) apps on the control's group.</summary>
    public void ShowMore(string deviceId, string profileId, string controlId, int pages)
    {
        lock (_lock)
        {
            GroupOf(deviceId, profileId, controlId).Turn(pages);
            _picks.Remove(deviceId);
        }
    }

    private Group GroupOf(string deviceId, string profileId, string controlId)
    {
        var key = $"{deviceId}|{profileId}|{(IsKnob(controlId) ? "knobs" : "keys")}";
        return _groups.TryGetValue(key, out var group) ? group : _groups[key] = new Group();
    }

    private Pick? CurrentPick(string deviceId, IReadOnlyList<AudioApp> apps, SoundAppOptions options)
    {
        if (!_picks.TryGetValue(deviceId, out var pick))
        {
            return null;
        }

        var expired = options.LetGoSeconds > 0 && _clock() - pick.UsedAt >= options.LetGoSeconds * 1000L;
        if (!expired && AppVolume.Find(apps, pick.App) is not null)
        {
            return pick;
        }

        _picks.Remove(deviceId);
        return null;
    }

    /// <summary>
    /// The keys that become volume controls: the ones after the picked key (before it at the end), in its
    /// row when that has enough of them. With fewer keys mute goes first, then the volume keys.
    /// </summary>
    private Dictionary<string, SoundAppRole> ControlRoles(string deviceId, Group group, string pickedControl)
    {
        var ordered = group.Places.Keys.Order(ControlOrder.Instance).ToList();
        if (ControlsOf?.Invoke(deviceId) is { } controls && controls.FirstOrDefault(control => control.Id == pickedControl)?.Bounds is { } bounds)
        {
            var row = ordered.Where(id => controls.FirstOrDefault(control => control.Id == id)?.Bounds is { } other &&
                                          Math.Abs(other.Y - bounds.Y) < bounds.Height / 2).ToList();
            if (row.Count >= ControlRun)
            {
                ordered = row;
            }
        }

        var run = Math.Min(ControlRun, ordered.Count);
        var start = Math.Clamp(ordered.IndexOf(pickedControl), 0, ordered.Count - run);
        SoundAppRole[] roles = run switch
        {
            ControlRun => [SoundAppRole.VolumeDown, SoundAppRole.Mute, SoundAppRole.VolumeUp],
            3 => [SoundAppRole.VolumeDown, SoundAppRole.VolumeUp],
            2 => [SoundAppRole.Mute],
            _ => [],
        };
        return ordered.Skip(start).Take(run).Where(id => id != pickedControl)
            .Zip(roles)
            .ToDictionary(static pair => pair.First, static pair => pair.Second, StringComparer.Ordinal);
    }

    private sealed record Pick(string ProfileId, string ControlId, string App, long UsedAt);

    /// <summary>The keys with sound apps (or knobs) of one layout.</summary>
    private sealed class Group
    {
        /// <summary>The app each place last held, so that it returns there.</summary>
        private readonly Dictionary<string, int> _homes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The apps by place, null where one closed; longer than the controls when there are more apps.</summary>
        private readonly List<string?> _slots = [];

        private List<string> _automatic = [];
        private int _page;

        /// <summary>The shown controls and the app pinned to each ("" for none).</summary>
        public Dictionary<string, string> Places { get; } = new(StringComparer.Ordinal);

        private bool HasMore => _slots.Count > _automatic.Count && _automatic.Count > 1;

        /// <summary>Apps per page: the last control shows the next ones.</summary>
        private int PageSize => HasMore ? _automatic.Count - 1 : _automatic.Count;

        public void Arrange(IReadOnlyList<AudioApp> apps, SoundAppOptions options)
        {
            _automatic = [.. Places.Where(static place => place.Value.Length == 0).Select(static place => place.Key).Order(ControlOrder.Instance)];
            var pinned = Places.Values.Where(static name => name.Length > 0)
                .Select(name => AppVolume.Find(apps, name)?.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = apps.Select(static app => app.Id).Where(id => !pinned.Contains(id) && !options.IsHidden(id)).ToList();

            for (var i = 0; i < _slots.Count; i++)
            {
                if (_slots[i] is { } id && !wanted.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    _slots[i] = null;
                }
            }

            // Room for every control, so that an app can return to a later one.
            while (_slots.Count < _automatic.Count)
            {
                _slots.Add(null);
            }

            var added = wanted.Where(id => !_slots.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var id in added.Where(id => _homes.TryGetValue(id, out var home) && home < _slots.Count && _slots[home] is null).ToList())
            {
                _slots[_homes[id]] = id;
                added.Remove(id);
            }

            foreach (var id in added)
            {
                Place(id);
            }

            // Everything fits again: apps from the later pages move into the free places.
            if (wanted.Count <= _automatic.Count)
            {
                for (var i = _automatic.Count; i < _slots.Count; i++)
                {
                    if (_slots[i] is { } id)
                    {
                        _slots[i] = null;
                        Place(id);
                    }
                }

                _page = 0;
            }

            while (_slots.Count > 0 && _slots[^1] is null)
            {
                _slots.RemoveAt(_slots.Count - 1);
            }

            Turn(0);
        }

        public SoundAppPlace AutomaticPlace(string controlId)
        {
            var index = _automatic.IndexOf(controlId);
            if (HasMore && index == _automatic.Count - 1)
            {
                return new SoundAppPlace(SoundAppRole.More);
            }

            return index >= 0 && _slots.ElementAtOrDefault((_page * PageSize) + index) is { } app
                ? new SoundAppPlace(SoundAppRole.App, app)
                : new SoundAppPlace(SoundAppRole.Free);
        }

        public void Turn(int pages)
        {
            var count = HasMore ? (_slots.Count + PageSize - 1) / PageSize : 1;
            _page = (((_page + pages) % count) + count) % count;
        }

        private void Place(string id)
        {
            var free = _slots.IndexOf(null);
            if (free < 0)
            {
                free = _slots.Count;
                _slots.Add(id);
            }
            else
            {
                _slots[free] = id;
            }

            _homes[id] = free;
        }
    }

    /// <summary>Reading order: by kind of control, then by number (key.2 before key.10).</summary>
    private sealed class ControlOrder : IComparer<string>
    {
        public static readonly ControlOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var (first, second) = (Split(x), Split(y));
            var kind = string.CompareOrdinal(first.Kind, second.Kind);
            return kind != 0 ? kind : first.Number.CompareTo(second.Number);
        }

        private static (string Kind, int Number) Split(string? id)
        {
            var dot = id?.LastIndexOf('.') ?? -1;
            return dot >= 0 && int.TryParse(id.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? (id![..dot], number)
                : (id ?? string.Empty, 0);
        }
    }
}
