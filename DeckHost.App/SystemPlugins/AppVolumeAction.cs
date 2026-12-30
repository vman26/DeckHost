using DeckHost.App.Platform;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace DeckHost.App.SystemPlugins;

/// <summary>
/// The volume of an app (<see cref="AppVolume"/>). The first setting says which one: any app with sound, so that the
/// control fills itself (AppVolumeAction.Keys.cs), one app, the app in front or the one picked last. Turn a knob to
/// change it, press to mute; on a key the press can also turn it up, down or to a level. Shows the app's icon and volume.
/// </summary>
internal sealed partial class AppVolumeAction(SoundAppDeck deck, SoundAppOptionsStore options) : DeckActionBase(
    ActionId,
    "App Volume",
    InputCapabilities.None,
    OutputCapabilities.Text,
    "Shows an app that has sound and changes its volume: any open app, one app, the app in front or the app you picked last. On a knob, turn for the volume and press to mute. Windows and Linux; macOS has no volume per app."), IDeckAction
{
    internal const string ActionId = "media.app-volume";
    internal const string TargetKey = "target";
    internal const string AppKey = "app";
    internal const string PressKey = "press";
    internal const string StepKey = "step";
    internal const string LevelKey = "level";

    internal const string AnyApp = "any";
    internal const string ChosenApp = "app";
    internal const string FocusedApp = "focused";
    internal const string PickedApp = "picked";
    internal const string PressMute = "mute";
    internal const string PressUp = "up";
    internal const string PressDown = "down";
    internal const string PressLevel = "level";
    internal const string PressVolumeKeys = "keys";

    private const int DefaultStep = 5;
    private const int DefaultLevel = 50;
    private const uint LevelColor = 0xFF38BDF8;
    private const uint MutedColor = 0xFF64748B;

    /// <summary>Wider than this (times the height) is a touch zone, where a reading shows its label next to the icon.</summary>
    internal const double WideAspect = 1.3;

    protected override IReadOnlyList<ActionSettingDefinition> OwnSettings { get; } =
    [
        new(TargetKey, "Which app", ActionSettingKind.Choice, ChosenApp, Options:
        [
            new(AnyApp, "Any app with sound (fills itself)"),
            new(ChosenApp, "One app"),
            new(FocusedApp, "The app in front"),
            new(PickedApp, "The app you picked last"),
        ],
        Description: "Put a key that fills itself in several places. Tap an app and the keys next to it become volume down, mute and up; hold it to hide the app."),
        new(AppKey, "App", ActionSettingKind.AudioApp, Placeholder: "e.g. Spotify", Description: "Pick an app that is open, or type its name.")
        {
            ShowWhen = new(TargetKey, ChosenApp),
        },
        new(PressKey, "Press", ActionSettingKind.Choice, PressMute, Options:
        [
            new(PressMute, "Mutes or unmutes"),
            new(PressUp, "Turns it up"),
            new(PressDown, "Turns it down"),
            new(PressLevel, "Sets a level"),
            new(PressVolumeKeys, "Shows volume keys next to it"),
        ])
        {
            // What a control that fills itself does is set for all of them (Settings, Sound apps), as is the step of its volume keys.
            ShowWhen = new(TargetKey, ChosenApp, FocusedApp, PickedApp),
        },
        new(StepKey, "Step", ActionSettingKind.Number, DefaultStep.ToString(CultureInfo.InvariantCulture), "How much one click of a knob, or one press that turns it up or down, changes.") { Range = new(1, 25) { Unit = "%" }, ShowWhen = new(PressKey, PressMute, PressUp, PressDown, PressLevel) },
        new(LevelKey, "Level", ActionSettingKind.Number, DefaultLevel.ToString(CultureInfo.InvariantCulture)) { Range = new(0, 100) { Unit = "%" }, ShowWhen = new(PressKey, PressLevel) },
    ];

    /// <summary>A new one fills itself: that works without setting anything up.</summary>
    public override ActionSettings NewControlSettings(ActionSettings defaults) => defaults.With(TargetKey, AnyApp);

    /// <summary>What a press on one of the keys with the apps does depends on the keys around it, not on a step.</summary>
    public override bool WorksAloneWith(ActionSettings settings) =>
        settings.Get(TargetKey, ChosenApp) == AnyApp || ShowsVolumeKeys(settings);

    public override bool OffersOption(string key, string value, ActionSettings settings, bool isStep, string? controlId) => (key, value) switch
    {
        (TargetKey, AnyApp) => !isStep,
        (PressKey, PressVolumeKeys) => !isStep && settings.Get(TargetKey, ChosenApp) == ChosenApp && (controlId is null || !SoundAppDeck.IsKnob(controlId)),
        _ => true,
    };

    protected override InputCapabilities ReactsTo => InputCapabilities.Press | InputCapabilities.Rotate;

    public override bool WorksHere => AppVolume.IsSupported;

    /// <summary>Also follows changes made elsewhere (the app's volume in the Windows mixer) and apps that start or stop.</summary>
    public override TimeSpan? RefreshInterval => TimeSpan.FromSeconds(1);

    // IDeckAction is listed on the class again so that this replaces the interface's default member.
    public void OnAppear(ActionContext context)
    {
        TakePlace(context);

        // Without this the first picture would show no volume until the next refresh.
        _ = Task.Run(() =>
        {
            AppVolume.Refresh();
            context.Host.RequestRender(context.DeviceId);
        });
    }

    protected override void Run(ActionContext context)
    {
        if (ChangeFor(context.EventType, context.Value, context.Settings) is not { } change)
        {
            return;
        }

        var app = AppName(context.Settings, context.Variables, context.DeviceId);
        deck.KeepPick(context.DeviceId, app);
        RunQueued(context, () =>
        {
            if (app.Length == 0)
            {
                throw new InvalidOperationException(T("Choose an app under Setup."));
            }

            // An app without sound isn't an error: the control already says so.
            Change(app, change);
        });
    }

    /// <summary>What an input does to the app's volume; null when it does nothing (pure).</summary>
    internal static Func<AudioApp, (double Level, bool Muted)>? ChangeFor(InputCapabilities input, int value, ActionSettings settings)
    {
        var step = Math.Clamp(settings.GetInt(StepKey, DefaultStep), 1, 100);
        if (input == InputCapabilities.Rotate)
        {
            return value == 0 ? null : app => AppVolume.Step(app, value * step);
        }

        if (input != InputCapabilities.Press)
        {
            return null;
        }

        return settings.Get(PressKey, PressMute) switch
        {
            PressUp => app => AppVolume.Step(app, step),
            PressDown => app => AppVolume.Step(app, -step),
            PressLevel => _ => (Math.Clamp(settings.GetInt(LevelKey, DefaultLevel), 0, 100) / 100d, false),
            _ => static app => (app.Level, !app.Muted),
        };
    }

    private string AppName(ActionSettings settings, IVariableStore variables, string deviceId) => settings.Get(TargetKey, ChosenApp) switch
    {
        FocusedApp => variables.TryGetValue<string>(VariableKeys.ForegroundApp, out var focused) ? focused?.Trim() ?? string.Empty : string.Empty,
        PickedApp => deck.FollowedApp(deviceId),
        _ => settings.Get(AppKey).Trim(),
    };

    protected override string Title(IRenderContext context) => Name;

    protected override string? Icon(IRenderContext context) => Icons.Speaker;

    protected override (uint From, uint To) TileColors => Palette.Volume;

    public override bool HasTile => true;

    protected override string? Subtitle(IRenderContext context) => null;

    protected override string? Caption(IRenderContext context) =>
        context.Settings.Get(TargetKey, ChosenApp) switch
        {
            FocusedApp => T("App in front"),
            PickedApp => T("Pick an app"),
            AnyApp => null,
            _ => T("Choose an app"),
        };

    public override void Render(IRenderContext context) => Draw(context, Apps());

    internal void Draw(IRenderContext context, IReadOnlyList<AudioApp>? apps)
    {
        var name = AppName(context.Settings, context.Variables, context.DeviceId);
        var failed = context.Variables.TryGetValue<string>(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), out var error) &&
                     !string.IsNullOrWhiteSpace(error);
        var showsApps = ShowsApps(context.Settings);
        if (failed || (name.Length == 0 && !showsApps))
        {
            base.Render(context);
            return;
        }

        if (showsApps)
        {
            DrawPlace(context, apps ?? []);
            return;
        }

        DrawApp(context, name, AppVolume.Find(apps, name), PressSign(context.Settings));
    }

    /// <summary>An app's icon (or name) with its volume; <paramref name="app"/> is null while it has no sound.</summary>
    internal static void DrawApp(IRenderContext context, string name, AudioApp? app, string suffix)
    {
        var wide = context.IsCompact || context.Width > context.Height * WideAspect;

        // A key has no room for a name next to an icon, so the app's own icon or else its name.
        var icon = ResolveIcon(context, app?.IconPath ?? (wide ? Icons.Speaker : null));
        DrawReading(
            context,
            Palette.Volume,
            ResolveDisplayText(context, AppVolume.ShownName(name, app)),
            app is null ? T("Silent") : app.Muted ? T("Muted") : app.Level.ToString("P0", CultureInfo.CurrentCulture) + suffix,
            app?.Level,
            app is { Muted: true } ? MutedColor : LevelColor,
            icon);
    }

    /// <summary>Tells a key that turns the volume up from the one next to it that turns it down.</summary>
    private static string PressSign(ActionSettings settings) => settings.Get(PressKey, PressMute) switch
    {
        PressUp => " +",
        PressDown => " −",
        _ => string.Empty,
    };
}
