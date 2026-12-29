using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;

namespace DeckHost.App.ViewModels;

/// <summary>A change to a control, with what was there before.</summary>
internal sealed record DeckChange(string LayoutId, string ControlId, ControlBinding? Before, ControlBinding? After);

/// <summary>What one answer of the assistant changed, so it can be taken back as a whole.</summary>
internal sealed class DeckChangeLog
{
    private readonly List<DeckChange> _changes = [];
    private readonly List<string> _layouts = [];

    public IReadOnlyList<DeckChange> Changes => _changes;

    /// <summary>The profiles and pages it made.</summary>
    public IReadOnlyList<string> Layouts => _layouts;

    public bool IsEmpty => _changes.Count == 0 && _layouts.Count == 0;

    public void Add(DeckChange change)
    {
        if (!MainViewModel.SameBinding(change.Before, change.After))
        {
            _changes.Add(change);
        }
    }

    public void AddLayout(string layoutId) => _layouts.Add(layoutId);
}

/// <summary>What the assistant in DeckHost's window needs from the editor.</summary>
public partial class MainViewModel
{
    private DeckChangeLog? _changeLog;

    /// <summary>Who the status line says made a change.</summary>
    private string ApiActor => _changeLog is null ? "The local API" : "Ask DeckHost";

    /// <summary>The editor for the assistant: its changes also go into the log it is using.</summary>
    internal IDeckEditor EditorFor(Func<DeckChangeLog?> log) => new LoggedEditor(this, log);

    /// <summary>What the user is looking at, for "this key" and "here".</summary>
    internal string DescribeView()
    {
        if (SelectedDevice is not { } device || SelectedProfile is not { } layout)
        {
            return "DeckHost shows no device.";
        }

        var where = layout.IsRoot ? $"the profile \"{layout.Name}\"" : $"the {layout.Kind} \"{layout.Name}\" of the profile \"{layout.RootProfile.Name}\"";
        var control = SelectedControl is { } selected ? $"The selected control is {selected.Id} ({selected.DisplayName})." : "No control is selected.";
        return $"The user is looking at the device \"{device.Name}\" (id {device.Id}), {where} (layout id {layout.Id}). {control}";
    }

    /// <summary>The name of a control as the user sees it.</summary>
    internal string ControlName(string layoutId, string controlId)
    {
        var layout = EveryLayout.FirstOrDefault(candidate => SameId(candidate.Id, layoutId));
        var name = (layout is null ? null : DeviceOf(layout.DeviceId))?.Controls.FirstOrDefault(control => SameId(control.Id, controlId))?.DisplayName ?? controlId;
        return layout is null || ReferenceEquals(layout, SelectedProfile) ? name : $"{name} on {layout.Name}";
    }

    /// <summary>
    /// Takes the changes in a log back, last one first. A control that was changed again since then is left alone, and
    /// so is a page or profile that has something on it.
    /// </summary>
    /// <returns>How many controls and layouts were left alone.</returns>
    internal int TakeBack(DeckChangeLog log)
    {
        var left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Grouped("what Ask DeckHost changed", () =>
        {
            foreach (var change in log.Changes.Reverse())
            {
                var place = change.LayoutId + "|" + change.ControlId;
                var layout = EveryLayout.FirstOrDefault(candidate => candidate.Id == change.LayoutId);
                var control = (layout is null ? null : DeviceOf(layout.DeviceId))?.Controls.FirstOrDefault(control => SameId(control.Id, change.ControlId));
                if (layout is null || control is null || left.Contains(place) || !SameBinding(layout.GetModel(change.ControlId), change.After))
                {
                    left.Add(place);
                    continue;
                }

                ChangeFromApi(layout, control, change.Before);
            }
        });

        foreach (var id in log.Layouts.Reverse())
        {
            if (EveryLayout.FirstOrDefault(candidate => candidate.Id == id) is { } layout && !RemoveEmptyLayout(layout))
            {
                left.Add(id);
            }
        }

        StatusMessage = "Took back what Ask DeckHost changed.";
        return left.Count;
    }

    private bool RemoveEmptyLayout(ProfileItemViewModel layout)
    {
        if (layout.ToModel().Bindings.Count > 0 || layout.Layouts.Count > 0)
        {
            return false;
        }

        if (!layout.IsRoot)
        {
            if (Profiles.Contains(layout.RootProfile))
            {
                DeletePage(layout);
            }
            else
            {
                RemoveLayoutTree(layout);
                SyncProfilesToHost();
            }

            return true;
        }

        if (Profiles.Contains(layout))
        {
            return DeleteProfile(layout);
        }

        _otherDeviceProfiles.Remove(layout);
        SyncProfilesToHost();
        return true;
    }

    private sealed class LoggedEditor(MainViewModel main, Func<DeckChangeLog?> log) : IDeckEditor
    {
        public Task<IReadOnlyList<ApiAction>> GetActionsAsync() => main.GetActionsAsync();

        public Task<ApiLayout> GetLayoutAsync(string layoutId) => main.GetLayoutAsync(layoutId);

        public Task<ApiChangeResult> SetControlAsync(string layoutId, string controlId, ApiControlChange change) => Logged(() => main.SetControlAsync(layoutId, controlId, change));

        public Task<ApiChangeResult> ClearControlAsync(string layoutId, string controlId) => Logged(() => main.ClearControlAsync(layoutId, controlId));

        public Task<ApiLayout> CreateProfileAsync(string deviceId, string name) => Logged(() => main.CreateProfileAsync(deviceId, name));

        public Task<ApiLayout> AddPageAsync(string layoutId, string? name) => Logged(() => main.AddPageAsync(layoutId, name));

        /// <summary>On the UI thread the editor makes the change before it returns, so nobody else's change gets into the log.</summary>
        private async Task<T> Logged<T>(Func<Task<T>> change) => await await OnUi(() =>
        {
            main._changeLog = log();
            try
            {
                return change();
            }
            finally
            {
                main._changeLog = null;
            }
        });
    }
}
