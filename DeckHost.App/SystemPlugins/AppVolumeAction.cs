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
/// The volume of one app (<see cref="AppVolume"/>): turn a knob to change it, press to mute; on a key
/// the press can also turn it up, down or to a level. Shows the app's icon and its volume.
/// </summary>
internal sealed class AppVolumeAction(SoundAppDeck? deck = null) : DeckActionBase(
    "media.app-volume",
    "App Volume",
    InputCapabilities.None,
    OutputCapabilities.Text,
    "Changes the volume of one app, the app in front or the app picked on a Sound App key: turn a knob, or press a key to mute it, turn it up or down, or set a level. Windows and Linux; macOS has no volume per app."), IDeckAction
{
    internal const string TargetKey = "target";
    internal const string AppKey = "app";
    internal const string PressKey = "press";
    internal const string StepKey = "step";
    internal const string LevelKey = "level";

    internal const string ChosenApp = "app";
    internal const string FocusedApp = "focused";
    internal const string PickedApp = "picked";
    internal const string PressMute = "mute";
    internal const string PressUp = "up";
    internal const string PressDown = "down";
    internal const string PressLevel = "level";

    private const int DefaultStep = 5;
    private const int DefaultLevel = 50;
    private const uint LevelColor = 0xFF38BDF8;
    private const uint MutedColor = 0xFF64748B;

    /// <summary>Wider than this (times the height) is a touch zone, where a reading shows its label next to the icon.</summary>
    internal const double WideAspect = 1.3;

    protected override IReadOnlyList<ActionSettingDefinition> OwnSettings { get; } =
    [
        new(TargetKey, "Change the volume of", ActionSettingKind.Choice, ChosenApp, Options:
        [
            new(ChosenApp, "One app"),
            new(FocusedApp, "The app in front"),
            new(PickedApp, "The app picked on a Sound App key"),
        ]),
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
        ]),
        new(StepKey, "Step", ActionSettingKind.Number, DefaultStep.ToString(CultureInfo.InvariantCulture), "How much one click of a knob, or one press that turns it up or down, changes.") { Range = new(1, 25) { Unit = "%" } },
        new(LevelKey, "Level", ActionSettingKind.Number, DefaultLevel.ToString(CultureInfo.InvariantCulture)) { Range = new(0, 100) { Unit = "%" }, ShowWhen = new(PressKey, PressLevel) },
    ];

    protected override InputCapabilities ReactsTo => InputCapabilities.Press | InputCapabilities.Rotate;

    public override bool WorksHere => AppVolume.IsSupported;

    /// <summary>Also follows changes made elsewhere (the app's volume in the Windows mixer) and apps that start or stop.</summary>
    public override TimeSpan? RefreshInterval => TimeSpan.FromSeconds(1);

    // IDeckAction is listed on the class again so that this replaces the interface's default member.
    public void OnAppear(ActionContext context)
    {
        // Without this the first picture would show no volume until the next refresh.
        _ = Task.Run(() =>
        {
            AppVolume.Refresh();
            context.Host.RequestRender(context.DeviceId, context.ControlId);
        });
    }

    protected override void Run(ActionContext context)
    {
        if (ChangeFor(context.EventType, context.Value, context.Settings) is not { } change)
        {
            return;
        }

        var app = AppName(context.Settings, context.Variables, context.DeviceId);
        deck?.KeepPick(context.DeviceId, app);
        RunQueued(context, () =>
        {
            if (app.Length == 0)
            {
                throw new InvalidOperationException(T("Choose an app in Customize."));
            }

            // An app without sound isn't an error: the control already says so.
            AppVolume.Change(app, change);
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
        PickedApp => deck?.FollowedApp(deviceId) ?? string.Empty,
        _ => settings.Get(AppKey).Trim(),
    };

    protected override string Title(IRenderContext context) => Name;

    protected override string? Icon(IRenderContext context) => Icons.Speaker;

    protected override (uint From, uint To) TileColors => Palette.Volume;

    protected override string? Subtitle(IRenderContext context) => null;

    protected override string? Caption(IRenderContext context) =>
        context.Settings.Get(TargetKey, ChosenApp) switch
        {
            FocusedApp => T("App in front"),
            PickedApp => T("Pick an app"),
            _ => T("Choose an app"),
        };

    public override void Render(IRenderContext context) => Draw(context, AppVolume.Read());

    internal void Draw(IRenderContext context, IReadOnlyList<AudioApp>? apps)
    {
        var name = AppName(context.Settings, context.Variables, context.DeviceId);
        var failed = context.Variables.TryGetValue<string>(VariableKeys.For(context.DeviceId, context.ControlId, VariableKeys.LastError), out var error) &&
                     !string.IsNullOrWhiteSpace(error);
        if (failed || name.Length == 0)
        {
            base.Render(context);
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
        context.DrawReading(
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
