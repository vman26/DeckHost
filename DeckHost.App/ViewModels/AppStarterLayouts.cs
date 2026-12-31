using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using DeckHost.Contracts.Models;
using DeckHost.App.SystemPlugins;
using DeckHost.Core.Icons;
using DeckHost.Core.Localization;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The ready-made layouts for one app: its own keyboard shortcuts (the ones it comes with, from its maker's documentation), with
/// a name and an icon on each key. The first ten go on a small deck; what comes after them fills a bigger one.
/// </summary>
public static class AppStarterLayouts
{
    public static IReadOnlyList<StarterLayout> All => Made.Value;

    private static readonly PerLanguage<IReadOnlyList<StarterLayout>> Made = new(static () =>
    [
        Discord(), Teams(), Zoom(), Photoshop(), Premiere(), Resolve(), PowerPoint(), VsCode(), Browser(),
    ]);

    private static StarterLayout Discord() => For("discord", "Discord", "Discord", "phone", ["Discord"],
        T("Mute, deafen, answer a call, find a chat, mentions, emoji and more in Discord."),
        [
            Shortcut("microphone-off", T("Mute"), "Ctrl+Shift+M"),
            Shortcut("headphones-off", T("Deafen"), "Ctrl+Shift+D"),
            Shortcut("phone", T("Answer"), "Ctrl+Enter"),
            Shortcut("magnify", T("Find"), "Ctrl+K"),
            Shortcut("at", T("Mentions"), "Ctrl+I"),
            Shortcut("emoticon-happy-outline", T("Emoji"), "Ctrl+E"),
            Shortcut("upload", T("Upload"), "Ctrl+Shift+U"),
            Shortcut("account-group", T("Members"), "Ctrl+U"),
            Shortcut("email-check-outline", T("Mark read"), "Shift+Esc", mac: "Shift+Esc"),
            Shortcut("map-marker", T("Pins"), "Ctrl+P"),
        ]);

    private static StarterLayout Teams() => For("teams", "Microsoft Teams", "Teams", "video", ["ms-teams", "Teams", "Microsoft Teams*"],
        T("Mute, camera, raise your hand, blur the background and leave the meeting in Microsoft Teams, with a timer for the time."),
        [
            Shortcut("microphone-off", T("Mute"), "Ctrl+Shift+M"),
            Shortcut("video", T("Camera"), "Ctrl+Shift+O"),
            Shortcut("hand-back-right", T("Raise hand"), "Ctrl+Shift+K"),
            Shortcut("account-box-outline", T("Blur"), "Ctrl+Shift+P"),
            Shortcut("phone-hangup", T("Leave"), "Ctrl+Shift+H"),
            Shortcut("phone-remove", T("Decline"), "Ctrl+Shift+D"),
            Shortcut("magnify", T("Search"), "Ctrl+E"),
            Shortcut("chat-plus-outline", T("New chat"), "Ctrl+N"),
            new(SystemPluginSet.MediaPluginId + ":system.mic-mute"),
            new(SystemPluginSet.BuiltInPluginId + ":builtin.timer"),
        ]);

    private static StarterLayout Zoom() => For("zoom", "Zoom", "Zoom", "video", ["Zoom", "zoom.us"],
        T("Mute, camera, raise your hand, chat, record and leave the meeting in Zoom, with a timer for the time."),
        [
            Shortcut("microphone-off", T("Mute"), "Alt+A", mac: "Win+Shift+A"),
            Shortcut("video", T("Camera"), "Alt+V", mac: "Win+Shift+V"),
            Shortcut("hand-back-right", T("Raise hand"), "Alt+Y", mac: "Alt+Y"),
            Shortcut("chat", T("Chat"), "Alt+H", mac: "Win+Shift+H"),
            Shortcut("phone-hangup", T("Leave"), "Alt+Q", mac: "Win+W"),
            Shortcut("account-group", T("Members"), "Alt+U", mac: "Win+U"),
            Shortcut("record-rec", T("Record"), "Alt+R", mac: "Win+Shift+R"),
            new(SystemPluginSet.MediaPluginId + ":system.mic-mute"),
            new(SystemPluginSet.BuiltInPluginId + ":builtin.timer"),
            new(SystemPluginSet.BuiltInPluginId + ":builtin.clock"),
        ]);

    private static StarterLayout Photoshop() => For("photoshop", "Photoshop", "Photoshop", "layers-triple", ["Photoshop", "Adobe Photoshop*"],
        T("Undo, transform, layers, selections, levels and curves in Photoshop."),
        [
            Shortcut("undo", T("Undo"), "Ctrl+Z"),
            Shortcut("resize", T("Transform"), "Ctrl+T"),
            Shortcut("select-off", T("Deselect"), "Ctrl+D"),
            Shortcut("select-inverse", T("Invert selection"), "Ctrl+Shift+I"),
            Shortcut("layers-plus", T("New layer"), "Ctrl+Shift+N"),
            Shortcut("content-duplicate", T("Duplicate layer"), "Ctrl+J"),
            Shortcut("layers-triple", T("Merge visible"), "Ctrl+Shift+E"),
            Shortcut("arrow-collapse-down", T("Clipping mask"), "Ctrl+Alt+G"),
            Shortcut("chart-histogram", T("Levels"), "Ctrl+L"),
            Shortcut("chart-bell-curve", T("Curves"), "Ctrl+M"),
        ]);

    private static StarterLayout Premiere() => For("premiere", "Premiere Pro", "Premiere Pro", "content-cut", ["Adobe Premiere*"],
        T("Play, cut, ripple delete, in and out points, markers, transitions, render and export in Premiere Pro."),
        [
            Shortcut("play-pause", T("Play"), "Space"),
            Shortcut("content-cut", T("Cut"), "Ctrl+K"),
            Shortcut("razor-double-edge", T("Cut all tracks"), "Ctrl+Shift+K"),
            Shortcut("delete-sweep", T("Ripple delete"), "Shift+Delete"),
            Shortcut("ray-start", T("Mark in"), "I"),
            Shortcut("ray-end", T("Mark out"), "O"),
            Shortcut("map-marker", T("Marker"), "M"),
            Shortcut("transition", T("Transition"), "Shift+D"),
            Shortcut("speedometer", T("Render"), "Enter"),
            Shortcut("export", T("Export"), "Ctrl+M"),
        ]);

    private static StarterLayout Resolve() => For("resolve", "DaVinci Resolve", "DaVinci Resolve", "content-cut", ["Resolve", "DaVinci Resolve*"],
        T("Play, split, ripple delete, in and out points, markers, snapping and transitions on the Edit page of DaVinci Resolve."),
        [
            Shortcut("play-pause", T("Play"), "Space"),
            Shortcut("content-cut", T("Split"), "Ctrl+B"),
            Shortcut("delete-sweep", T("Ripple delete"), "Shift+Delete"),
            Shortcut("eye-off", T("Clip on or off"), "D"),
            Shortcut("ray-start", T("Mark in"), "I"),
            Shortcut("ray-end", T("Mark out"), "O"),
            Shortcut("map-marker", T("Marker"), "M"),
            Shortcut("magnet-on", T("Snapping"), "N"),
            Shortcut("transition", T("Transition"), "Ctrl+T"),
            Shortcut("speedometer", T("Clip speed"), "Ctrl+R"),
        ]);

    private static StarterLayout PowerPoint() => For("powerpoint", "PowerPoint", "PowerPoint", "presentation-play", ["POWERPNT", "Microsoft PowerPoint"],
        T("Start the slide show, go through the slides, a black or white screen, the laser pointer and the pen in PowerPoint, with a timer for the time."),
        [
            Shortcut("presentation-play", T("Start"), "F5", mac: "Win+Shift+Enter"),
            Shortcut("play", T("From this slide"), "Shift+F5", mac: "Win+Enter"),
            Shortcut("arrow-left-bold", T("Previous"), "Left"),
            Shortcut("arrow-right-bold", T("Next"), "Right"),
            Shortcut("stop", T("End show"), "Esc"),
            Shortcut("rectangle-outline", T("Black screen"), "B"),
            Shortcut("laser-pointer", T("Laser"), "Ctrl+L"),
            Shortcut("pen", T("Pen"), "Ctrl+P"),
            Shortcut("eraser", T("Erase"), "E", mac: "Shift+E"),
            new(SystemPluginSet.BuiltInPluginId + ":builtin.timer"),
            Shortcut("rectangle", T("White screen"), "W"),
        ]);

    private static StarterLayout VsCode() => For("vscode", "VS Code", "VS Code", "code-braces", ["Code", "Visual Studio Code"],
        T("The command palette, open a file, search, the terminal, debug, format, comment and rename in Visual Studio Code."),
        [
            Shortcut("code-braces", T("Commands"), "Ctrl+Shift+P"),
            Shortcut("file-outline", T("Go to file"), "Ctrl+P"),
            Shortcut("file-search", T("Find in files"), "Ctrl+Shift+F"),
            Shortcut("console", T("Terminal"), "Ctrl+Backquote", mac: "Ctrl+Backquote"),
            Shortcut("bug", T("Debug"), "F5"),
            Shortcut("circle-medium", T("Breakpoint"), "F9"),
            Shortcut("format-align-left", T("Format"), "Shift+Alt+F", mac: "Shift+Alt+F", linux: "Ctrl+Shift+I"),
            Shortcut("comment-text-outline", T("Comment"), "Ctrl+Slash"),
            Shortcut("rename-box", T("Rename"), "F2"),
            Shortcut("source-branch", T("Source control"), "Ctrl+Shift+G", mac: "Ctrl+Shift+G"),
        ]);

    private static StarterLayout Browser() => For("browser", T("Web browser"), T("your browser"), "tab",
        ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "Google Chrome", "Microsoft Edge", "Safari", "Brave Browser"],
        T("Tabs, back and forward, reload, find, the address bar and a bookmark in Chrome, Edge, Firefox and other browsers."),
        [
            Shortcut("arrow-left-bold", T("Back"), "Alt+Left", mac: "Win+LeftBracket"),
            Shortcut("arrow-right-bold", T("Forward"), "Alt+Right", mac: "Win+RightBracket"),
            Shortcut("refresh", T("Reload"), "Ctrl+R"),
            Shortcut("tab-plus", T("New tab"), "Ctrl+T"),
            Shortcut("tab-remove", T("Close tab"), "Ctrl+W"),
            Shortcut("restore", T("Reopen tab"), "Ctrl+Shift+T"),
            Shortcut("tab", T("Next tab"), "Ctrl+Tab", mac: "Ctrl+Tab"),
            Shortcut("magnify", T("Find"), "Ctrl+F"),
            Shortcut("link-variant", T("Address"), "Ctrl+L"),
            Shortcut("star-outline", T("Bookmark"), "Ctrl+D"),
        ]);

    /// <param name="name">What it is called in the list.</param>
    /// <param name="app">The app in a sentence ("opens with Photoshop").</param>
    private static StarterLayout For(string id, string name, string app, string icon, IReadOnlyList<string> programs, string description, IReadOnlyList<StarterAction> keys) =>
        new(id, name, description, keys, null, null)
        {
            App = app,
            Programs = programs,
            Icon = ReadyMadeIcons.PathOf(icon),
        };

    /// <param name="mac">The keys on macOS (Win = Cmd); without it Ctrl becomes Cmd.</param>
    /// <param name="linux">The keys on Linux; without it those of Windows.</param>
    private static StarterAction Shortcut(string icon, string label, string keys, string? mac = null, string? linux = null)
    {
        var here = OperatingSystem.IsMacOS() ? mac ?? keys.Replace("Ctrl", "Win", StringComparison.Ordinal)
            : OperatingSystem.IsLinux() ? linux ?? keys
            : keys;
        return new StarterAction(SystemPluginSet.SystemControlsPluginId + ":system.hotkey", label, new Dictionary<string, string>(StringComparer.Ordinal) { ["keys"] = here })
        {
            Appearance = new ControlAppearance(label),
            Icon = icon,
        };
    }
}

/// <summary>The icons of the app layouts: Material Design Icons in <c>Assets/ready-made</c>.</summary>
public static partial class ReadyMadeIcons
{
    private static readonly ConcurrentDictionary<string, string> Files = new(StringComparer.Ordinal);

    [GeneratedRegex(" d=\"([^\"]+)\"")]
    private static partial Regex PathData();

    public static string SvgOf(string name) => Files.GetOrAdd(name, static name =>
    {
        using var reader = new StreamReader(AssetLoader.Open(new Uri($"avares://DeckHost.App/Assets/ready-made/{name}.svg")));
        return reader.ReadToEnd();
    });

    /// <summary>The icon as path data on the 24×24 grid.</summary>
    public static string PathOf(string name) => PathData().Match(SvgOf(name)).Groups[1].Value;

    /// <summary>Puts the icon with the user's downloaded icons, where a key can use it, and returns its file.</summary>
    public static string SaveTo(IconLibrary library, string name)
    {
        ArgumentNullException.ThrowIfNull(library);
        return library.SaveDownloaded(
            new IconifyIcon("mdi", name, "Material Design Icons", "Apache 2.0", "https://github.com/Templarian/MaterialDesign/blob/master/LICENSE", "Pictogrammers", IsMonochrome: true),
            SvgOf(name));
    }
}
