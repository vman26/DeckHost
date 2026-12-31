using DeckHost.App.SystemPlugins;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace DeckHost.App.Profiles;

/// <summary>One of another app's built-in actions as DeckHost's, and what the user has to look at.</summary>
internal sealed record MappedAction(string PluginId, string ActionId, (string, string)[] Settings, string? Note = null);

/// <summary>The StreamDock app's own actions as DeckHost's (those Stream Deck has too are handled by <see cref="StreamDockProfile.Rewrite"/>).</summary>
internal static class StreamDockActions
{
    private const string BuiltIn = SystemPluginSet.BuiltInPluginId;
    private const string Media = SystemPluginSet.MediaPluginId;
    private const string System = SystemPluginSet.SystemControlsPluginId;
    private const string HotkeyAction = "system.hotkey";
    private const string OpenAction = "system.open";

    public const string HotkeyUuid = "com.hotspot.streamdock.system.hotkey";
    public const string SuperHotkeyUuid = "com.hotspot.streamdock.system.super.hotkey";
    public const string HotkeySwitchUuid = "com.hotspot.streamdock.system.hotkeySwitch";
    public const string MultimediaUuid = "com.hotspot.streamdock.system.multimedia";

    private const string PasswordNote = "Its password isn't copied, so it can't end up readable in your profiles. Type it in the key's settings if you want it there.";
    private const string ProfileNote = "It switched to one profile, and the file doesn't have that profile's name. Pick the profile in the key's settings.";
    private const string MediaNote = "Versions of the StreamDock app number this media key differently. Check that it does what it did.";

    public static MappedAction? Map(string uuid, JsonObject? settings, bool onDial) => uuid switch
    {
        "com.hotspot.streamdock.system.website" => new(System, OpenAction, Set("target", Text(settings, "path") ?? Text(settings, "url"))),
        "com.hotspot.streamdock.system.open" => Open(settings),
        "com.hotspot.streamdock.system.close" => new(System, LaunchAppAction.ActionId, [.. Set(LaunchAppAction.PathKey, PathHere(Text(settings, "path"))), (LaunchAppAction.DoesKey, LaunchAppAction.Closes)]),
        "com.hotspot.streamdock.system.text" => new(System, "system.type-text", Set("text", StreamDeckProfileImporter.TypedText(settings))),
        "com.hotspot.streamdock.system.password" => new(System, "system.type-text", [], PasswordNote),
        MultimediaUuid => Multimedia(settings),
        "com.hotspot.streamdock.system.volume" => onDial ? new(Media, "media.volume-knob", []) : new(Media, "media.mute", []),
        "com.hotspot.streamdock.page.change" => new(BuiltIn, "builtin.page", []),
        "com.hotspot.streamdock.profile.rotate" => SwitchProfile(settings),
        "com.hotspot.streamdock.soundboard.playaudio" => new(System, "system.sound", Set("file", PathHere(Text(settings, "path")))),
        "com.hotspot.streamdock.soundboard.stopaudioplay" => new(System, "system.sound-stop", []),
        "com.hotspot.streamdock.quickcontrol.microphone" => new(System, "system.mic-mute", []),
        "com.hotspot.streamdock.hotkey.quickcontrol.mute" => new(Media, "media.mute", []),
        "com.hotspot.streamdock.hotkey.quickcontrol.volumeup" => new(Media, "media.volumeup", []),
        "com.hotspot.streamdock.hotkey.quickcontrol.volumedown" => new(Media, "media.volumedown", []),
        "com.hotspot.streamdock.hotkey.quickcontrol.displaydesktop" => new(System, HotkeyAction, [("preset", "show-desktop")]),
        "com.hotspot.streamdock.hotkey.quicktool.emoticons" => new(System, HotkeyAction, [("preset", "emoji")]),
        "com.hotspot.streamdock.hotkey.browser.back" => Keys("Alt+Left", "Win+LeftBracket"),
        "com.hotspot.streamdock.hotkey.browser.forward" => Keys("Alt+Right", "Win+RightBracket"),
        "com.hotspot.streamdock.hotkey.browser.refresh" => Keys("Ctrl+R", "Win+R"),
        "com.hotspot.streamdock.hotkey.browser.collect" => Keys("Ctrl+D", "Win+D"),
        _ => null,
    };

    /// <summary>Its choice (<c>actionIdx</c>). The first four are the same everywhere; after them the versions differ, MiraBox's numbers are used.</summary>
    private static MappedAction Multimedia(JsonObject? settings) => StreamDockProfile.Number(settings?["actionIdx"]) switch
    {
        0 => new(Media, "media.previous", []),
        null or 1 => new(Media, "media.playpause", []),
        2 => new(Media, "media.next", []),
        3 => new(Media, "media.stop", []),
        5 or 7 => new(Media, "media.volumeup", [], MediaNote),
        6 => new(Media, "media.volumedown", [], MediaNote),
        8 => new(Media, "media.volumedown", [], MediaNote),
        _ => new(Media, "media.mute", [], MediaNote),
    };

    private static MappedAction Open(JsonObject? settings)
    {
        var path = Text(settings, "path");
        return path?.Contains("://", StringComparison.Ordinal) == true
            ? new(System, OpenAction, Set("target", path))
            : new(System, LaunchAppAction.ActionId, [.. Set(LaunchAppAction.PathKey, PathHere(path)), .. Set("arguments", Text(settings, "arguments"))]);
    }

    private static MappedAction SwitchProfile(JsonObject? settings) => Text(settings, "ProfileUUID") switch
    {
        null or "" or "NextScene" => new(BuiltIn, "builtin.switch-profile", [("mode", "next")]),
        "PreviousScene" => new(BuiltIn, "builtin.switch-profile", [("mode", "previous")]),
        _ => new(BuiltIn, "builtin.switch-profile", [("mode", "specific")], ProfileNote),
    };

    private static MappedAction Keys(string keys, string macKeys) => new(System, HotkeyAction, [("preset", "custom"), ("keys", OperatingSystem.IsMacOS() ? macKeys : keys)]);

    /// <summary>The app writes <c>C:/Program Files/…</c>; Windows programs want their own slashes.</summary>
    internal static string? PathHere(string? path) =>
        path is [(>= 'a' and <= 'z') or (>= 'A' and <= 'Z'), ':', '/', ..] || path?.StartsWith("//", StringComparison.Ordinal) == true ? path.Replace('/', '\\') : path;

    private static (string, string)[] Set(string key, string? value) => string.IsNullOrEmpty(value) ? [] : [(key, value)];

    private static string? Text(JsonObject? json, string key) => StreamDockProfile.Text(json, key);
}
