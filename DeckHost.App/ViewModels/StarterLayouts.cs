using DeckHost.Core.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>An action a starter layout puts on a control.</summary>
/// <param name="ActionKey">The action, as <c>{pluginId}:{actionId}</c>.</param>
/// <param name="Label">What the preview calls it when the action's own name says too little (a Hotkey preset).</param>
/// <param name="Settings">Settings the action gets (a Hotkey's preset); null for none.</param>
public sealed record StarterAction(string ActionKey, string? Label = null, IReadOnlyDictionary<string, string>? Settings = null)
{
    /// <summary>How its control looks (its text, a program's icon); null for the action's own look.</summary>
    public ControlAppearance? Appearance { get; init; }

    public string PluginId => ActionKey.Split(':')[0];

    /// <summary>The key's icon, one of <see cref="ReadyMadeIcons"/>, saved in the icon library when it is placed; null for the one of <see cref="Appearance"/> or the action's own.</summary>
    public string? Icon { get; init; }

    /// <summary>Whether a control's action is this one: the same action with at least the same settings (a Hotkey with this preset).</summary>
    public bool Is(ActionReference action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return string.Equals($"{action.PluginId}:{action.ActionId}", ActionKey, StringComparison.OrdinalIgnoreCase)
            && (Settings is null || Settings.All(setting => action.EffectiveSettings.TryGetValue(setting.Key, out var value) && value == setting.Value));
    }
}

/// <summary>
/// A starter layout: actions for the empty keys (in reading order), for the
/// first knob and for the touch strip's swipe.
/// </summary>
/// <param name="RequiredPluginId">A plugin the starter is built around; when it isn't loaded, its actions are left out and <paramref name="MissingNote"/> says so.</param>
public sealed record StarterLayout(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<StarterAction> Keys,
    StarterAction? Knob,
    StarterAction? Swipe,
    string? RequiredPluginId = null,
    string? MissingNote = null)
{
    /// <summary>The app it is made for, as in "opens with Photoshop"; null for one that isn't about one app.</summary>
    public string? App { get; init; }

    /// <summary>The names the app goes by when it is in front (as <see cref="DeviceProfile.AutoSwitchApps"/> takes them, * for any text), on every system.</summary>
    public IReadOnlyList<string> Programs { get; init; } = [];

    /// <summary>Its icon in the list, path data on the 24×24 grid; null for the one that goes with its <see cref="Id"/>.</summary>
    public string? Icon { get; init; }

    public override string ToString() => Name;

    /// <summary>This starter without the keys that are on the layout already, so filling up a page doesn't double them.</summary>
    public StarterLayout Without(IEnumerable<ActionReference> there)
    {
        var actions = there.ToList();
        return this with { Keys = [.. Keys.Where(key => !actions.Any(key.Is))] };
    }
}

/// <summary>A planned starter placement: which action goes on which control.</summary>
public sealed record StarterPlacement(PhysicalControl Control, StarterAction Action);

/// <summary>One action of a starter's preview: where it goes and how the action list shows it.</summary>
public sealed record StarterPreviewItem(string ControlId, string ControlName, string ActionName, ListIcon? Icon = null);

/// <summary>The starter layouts: in the welcome guide, and in the action list as Ready-made (<see cref="ReadyMadeViewModel"/>).</summary>
public static class StarterLayouts
{
    private const string Media = "deckhost.plugin.media";
    private const string BuiltIn = "deckhost.plugin.builtin";
    private const string System = "deckhost.plugin.system";
    private const string Obs = "deckhost.plugin.obs";
    private const string VolumeKnob = Media + ":media.volume-knob";
    private const string TrackSwipe = Media + ":media.track-swipe";

    private static StarterAction Hotkey(string preset, string label) =>
        new(System + ":system.hotkey", label, new Dictionary<string, string>(StringComparer.Ordinal) { ["preset"] = preset });

    /// <summary>Media keys, volume, clock, system info, lock (the tour's first starter).</summary>
    public static StarterLayout MediaStarter => MadeMedia.Value;

    private static readonly PerLanguage<StarterLayout> MadeMedia = new(static () => new(
        "media",
        T("Media"),
        T("Play / pause, previous and next track, mute, volume down and up, a clock, system info, lock, and switch profile. On a knob: the volume; on the touch strip: swipe to skip tracks."),
        [
            new(Media + ":media.playpause"),
            new(Media + ":media.previous"),
            new(Media + ":media.next"),
            new(Media + ":media.mute"),
            new(Media + ":media.volumedown"),
            new(Media + ":media.volumeup"),
            new(BuiltIn + ":builtin.clock"),
            new(System + ":system.info"),
            new(System + ":system.lock"),
            new(BuiltIn + ":builtin.switch-profile"),
        ],
        new(VolumeKnob),
        new(TrackSwipe)));

    /// <summary>OBS Studio: stream, record, scenes, mute; the microphone and a timer.</summary>
    public static StarterLayout StreamingStarter => MadeStreaming.Value;

    private static readonly PerLanguage<StarterLayout> MadeStreaming = new(static () => new(
        "streaming",
        T("Streaming"),
        T("Start and stop the stream and the recording, switch scenes, mute a source and save the replay in OBS Studio, plus your microphone, a timer and a clock. Pick the scenes and sources in each key's settings afterwards."),
        [
            new(Obs + ":obs.stream"),
            new(Obs + ":obs.record"),
            new(Obs + ":obs.scene", T("Scene 1")),
            new(Obs + ":obs.scene", T("Scene 2")),
            new(Obs + ":obs.mute"),
            new(Obs + ":obs.replay"),
            new(Media + ":system.mic-mute"),
            new(BuiltIn + ":builtin.timer"),
            new(BuiltIn + ":builtin.clock"),
            new(System + ":system.info"),
        ],
        new(VolumeKnob),
        new(TrackSwipe),
        Obs,
        T("OBS Studio isn't installed, so its keys are left out (Plugins → Discover has it)."))
    {
        App = "OBS Studio",
        Programs = ["obs64", "obs", "OBS Studio"],
    });

    /// <summary>Everyday office shortcuts.</summary>
    public static StarterLayout WorkStarter => MadeWork.Value;

    private static readonly PerLanguage<StarterLayout> MadeWork = new(static () => new(
        "work",
        T("Work"),
        T("Copy, paste, undo and a screenshot, lock the computer, mute the microphone, a timer, a clock, system info, and a key to launch an app (choose which in its settings). On a knob: the volume."),
        [
            Hotkey("copy", T("Copy")),
            Hotkey("paste", T("Paste")),
            Hotkey("undo", T("Undo")),
            Hotkey("screenshot", T("Screenshot")),
            new(System + ":system.lock"),
            new(Media + ":system.mic-mute"),
            new(BuiltIn + ":builtin.timer"),
            new(BuiltIn + ":builtin.clock"),
            new(System + ":system.info"),
            new(System + ":system.launch"),
        ],
        new(VolumeKnob),
        new(TrackSwipe)));

    /// <summary>The everyday ones: what the welcome guide and an empty page offer.</summary>
    public static IReadOnlyList<StarterLayout> All => [MediaStarter, StreamingStarter, WorkStarter];

    /// <summary>The ones for one app, with its own shortcuts.</summary>
    public static IReadOnlyList<StarterLayout> Apps => AppStarterLayouts.All;

    /// <summary>
    /// What a starter puts where (pure): each empty key gets the next action that exists and fits it,
    /// the first knob (by id) the knob action and <c>touch.swipe</c> the swipe action. Controls that
    /// already have an action keep it.
    /// </summary>
    /// <param name="controls">The device's controls, in the order the editor lists them.</param>
    /// <param name="isBound">Whether a control already has an action.</param>
    /// <param name="fits">Whether an action exists and fits a control.</param>
    public static IReadOnlyList<StarterPlacement> Plan(
        StarterLayout starter,
        IReadOnlyList<PhysicalControl> controls,
        Func<string, bool> isBound,
        Func<StarterAction, PhysicalControl, bool> fits)
    {
        var placements = new List<StarterPlacement>();
        var keyActions = starter.Keys.ToList();
        var firstKnob = controls.Where(static control => control.Type == ControlType.Encoder)
            .Select(static control => control.Id)
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
        foreach (var control in controls)
        {
            if (isBound(control.Id))
            {
                continue;
            }

            StarterAction? action = null;
            if (control.Type == ControlType.Key)
            {
                var index = keyActions.FindIndex(candidate => fits(candidate, control));
                if (index >= 0)
                {
                    action = keyActions[index];
                    keyActions.RemoveAt(index);
                }
            }
            else if (control.Type == ControlType.Encoder && control.Id == firstKnob)
            {
                action = starter.Knob;
            }
            else if (control.Id == "touch.swipe")
            {
                action = starter.Swipe;
            }

            if (action is not null && fits(action, control))
            {
                placements.Add(new StarterPlacement(control, action));
            }
        }

        return placements;
    }
}
