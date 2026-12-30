using DeckHost.App.Platform;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.SystemPlugins;

/// <summary>
/// A place that fills itself with an app that has sound (<see cref="SoundAppDeck"/>). On a key: tap to
/// pick the app, then change its volume with the keys next to it or with an App Volume control that
/// follows the pick; hold to hide the app. On a knob: turn and press change the app directly.
/// </summary>
internal sealed class SoundAppAction(SoundAppDeck deck, SoundAppOptionsStore options) : DeckActionBase(
    ActionId,
    "Sound App",
    InputCapabilities.None,
    OutputCapabilities.Text,
    "Fills itself with an open app that has sound; put it on several keys. The master volume and, on Windows, its alert sounds get a key too. Tap an app to pick it and the keys next to it become volume down, mute and up; tap it again to let go. Hold it to hide the app. On a knob, turn for the volume and press to mute. More in DeckHost settings → Sound apps. Windows and Linux."), IDeckAction
{
    internal const string ActionId = "media.sound-app";
    internal const string PinnedKey = "app";
    private const uint FreeColor = 0x40FFFFFF;
    private const uint PickedColor = 0xFF38BDF8;

    private readonly ConcurrentDictionary<string, Press> _presses = new(StringComparer.Ordinal);

    /// <summary>How long a key is held to hide its app: well past a slow tap.</summary>
    internal TimeSpan HideDelay { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The apps with sound; replaced in tests.</summary>
    internal Func<IReadOnlyList<AudioApp>?> Apps { get; init; } = AppVolume.Read;

    /// <summary>Changes an app's volume; replaced in tests.</summary>
    internal Func<string, Func<AudioApp, (double Level, bool Muted)>, bool> Change { get; init; } = AppVolume.Change;

    protected override IReadOnlyList<ActionSettingDefinition> OwnSettings { get; } =
    [
        new(PinnedKey, "Always this app", ActionSettingKind.AudioApp, Placeholder: "Any app with sound", Description: "Empty: the next app that has no place yet. With an app it stays here, also while that app is closed."),
    ];

    protected override string? PaletteIcon => Icons.Speaker;

    protected override (uint From, uint To) TileColors => Palette.Volume;

    public override bool WorksHere => AppVolume.IsSupported;

    // What it does depends on the keys around it, not on a step.
    public override bool CanBeMultiActionStep => false;

    public override bool CanBeWorkflowStep => false;

    protected override InputCapabilities ReactsTo => InputCapabilities.Press | InputCapabilities.Rotate;

    /// <summary>Follows apps that open and close, and lets go of the picked one.</summary>
    public override TimeSpan? RefreshInterval => TimeSpan.FromSeconds(1);

    public void OnAppear(ActionContext context)
    {
        deck.Appear(context.DeviceId, context.ProfileId, context.ControlId, context.Settings.Get(PinnedKey).Trim());
        _ = Task.Run(() =>
        {
            AppVolume.Refresh();
            context.Host.RequestRender(context.DeviceId);
        });
    }

    public void OnDisappear(ActionContext context)
    {
        deck.Disappear(context.DeviceId, context.ProfileId, context.ControlId);
        EndPress(context);
    }

    protected override bool HandleInput(ActionContext context)
    {
        if (context.EventType == InputCapabilities.Release)
        {
            if (EndPress(context) is { } app)
            {
                deck.TogglePick(context.DeviceId, context.ProfileId, context.ControlId, app);
                context.Host.RequestRender(context.DeviceId);
            }

            return true;
        }

        var turned = context.EventType == InputCapabilities.Rotate;
        if (context.EventType != InputCapabilities.Press && !turned)
        {
            return true;
        }

        var place = deck.PlaceOf(context.DeviceId, context.ProfileId, context.ControlId, Apps() ?? [], options.Current);
        var step = options.Current.Step;
        switch (place.Role)
        {
            case SoundAppRole.More:
                deck.ShowMore(context.DeviceId, context.ProfileId, context.ControlId, turned ? Math.Sign(context.Value) : 1);
                context.Host.RequestRender(context.DeviceId);
                break;
            case SoundAppRole.App when turned:
                ChangeVolume(context, place.App!, app => AppVolume.Step(app, context.Value * step));
                break;
            case SoundAppRole.App when SoundAppDeck.IsKnob(context.ControlId):
            case SoundAppRole.Mute when !turned:
                ChangeVolume(context, place.App!, static app => (app.Level, !app.Muted));
                break;
            case SoundAppRole.VolumeDown or SoundAppRole.VolumeUp when !turned:
                ChangeVolume(context, place.App!, app => AppVolume.Step(app, place.Role == SoundAppRole.VolumeUp ? step : -step));
                break;
            case SoundAppRole.App when AppVolume.Find(Apps(), place.App) is not null:
                BeginPress(context, place);
                break;
        }

        return true;
    }

    private void ChangeVolume(ActionContext context, string app, Func<AudioApp, (double Level, bool Muted)> change)
    {
        deck.KeepPick(context.DeviceId, app);

        // The whole device: the app's own key shows the new volume too.
        RunQueued(context, () => Change(app, change), () => context.Host.RequestRender(context.DeviceId));
    }

    // ---------------------------------------------------------------- tap or hold

    /// <summary>The key goes down on an app: a release picks it, holding it hides it.</summary>
    private void BeginPress(ActionContext context, SoundAppPlace place)
    {
        EndPress(context);
        var press = new Press(place.App!);
        _presses[PressKey(context)] = press;
        if (!place.IsPinned)
        {
            _ = HideWhenHeldAsync(context, press);
        }
    }

    private async Task HideWhenHeldAsync(ActionContext context, Press press)
    {
        try
        {
            await Task.Delay(HideDelay, press.Ended.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Whoever removes the press handles it: the release or this.
        if (_presses.TryRemove(new KeyValuePair<string, Press>(PressKey(context), press)))
        {
            options.Hide(press.App);
            deck.LetGo(context.DeviceId);
            context.Host.RequestRender(context.DeviceId);
        }
    }

    /// <summary>Ends a press that waits for its release; returns its app.</summary>
    private string? EndPress(ActionContext context)
    {
        if (!_presses.TryRemove(PressKey(context), out var press))
        {
            return null;
        }

        press.Ended.Cancel();
        return press.App;
    }

    private static string PressKey(ActionContext context) => $"{context.DeviceId}|{context.ProfileId}|{context.ControlId}";

    private sealed record Press(string App)
    {
        public CancellationTokenSource Ended { get; } = new();
    }

    // ---------------------------------------------------------------- drawing

    public override void Render(IRenderContext context)
    {
        var failed = context.Variables.TryGetValue<string>(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), out var error) &&
                     !string.IsNullOrWhiteSpace(error);
        if (failed)
        {
            base.Render(context);
            return;
        }

        var apps = Apps() ?? [];
        var place = deck.PlaceOf(context.DeviceId, context.ProfileId, context.ControlId, apps, options.Current);
        switch (place.Role)
        {
            case SoundAppRole.App:
                DrawApp(context, place, AppVolume.Find(apps, place.App));
                break;
            case SoundAppRole.More:
                context.DrawTile(Icons.Apps, 0, 0, T("More"), context.TextColorOr(0xFFFFFFFF));
                break;
            case SoundAppRole.VolumeDown:
                context.DrawTile(Icons.VolumeDown, 0, 0, null, PickedColor);
                break;
            case SoundAppRole.VolumeUp:
                context.DrawTile(Icons.VolumeUp, 0, 0, null, PickedColor);
                break;
            case SoundAppRole.Mute:
                context.DrawTile(AppVolume.Find(apps, place.App) is { Muted: true } ? Icons.Speaker : Icons.Muted, 0, 0, null, PickedColor);
                break;
            default:
                context.DrawTile(Icons.Speaker, 0, 0, null, FreeColor);
                break;
        }
    }

    private void DrawApp(IRenderContext context, SoundAppPlace place, AudioApp? app)
    {
        if (context.IsCompact || context.Width > context.Height * AppVolumeAction.WideAspect)
        {
            // A touch zone has room for the icon next to the name, bar and volume.
            AppVolumeAction.DrawApp(context, place.App!, app, string.Empty);
            return;
        }

        // The user's own text (Customize) takes the name's place, and is shown even with names turned off.
        // So is the name of the master volume and the system's sounds: only apps are known by their icon.
        var ownText = ResolveDisplayText(context, string.Empty);
        var parts = deck.LookOf(context.ProfileId) ?? options.Current.Shown;
        var named = ownText.Length > 0 || AppVolume.IsSystemEntry(place.App!);
        SoundAppLook.Draw(context, named ? parts with { Name = true } : parts, new SoundAppPicture(
            ownText.Length > 0 ? ownText : AppVolume.ShownName(place.App!, app),
            ResolveIcon(context, app?.IconPath),
            app?.Level,
            app is { Muted: true },
            place.IsPicked,
            ownText.Length > 0));
    }
}
