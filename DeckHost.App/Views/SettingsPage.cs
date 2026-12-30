using System;
using Avalonia.Controls;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>An entry of the list on the Settings page: a section of DeckHost's own settings, or a view of its own.</summary>
/// <param name="key">What opens it, such as "look" or "device:mirabox.n4pro".</param>
/// <param name="create">Makes the view; null for a section of <see cref="AppSettingsView"/>.</param>
/// <param name="words">What is on it, for the search; asked for once.</param>
public sealed class SettingsPage(string key, string title, string group, Func<Control?>? create = null, Func<string>? words = null) : ViewModelBase
{
    public const string Devices = "devices";
    public const string Look = "look";
    public const string Start = "start";
    public const string Sleep = "sleep";
    public const string Backgrounds = "backgrounds";
    public const string Backups = "backups";
    public const string Sound = "sound";
    public const string Api = "api";
    public const string Editing = "editing";
    public const string Developer = "developer";
    public const string Help = "help";

    private bool _isCurrent;
    private bool _startsGroup;
    private string? _words;

    /// <summary>The key of a device's settings.</summary>
    public static string Device(string deviceId) => "device:" + deviceId;

    public string Key { get; } = key;

    public string Title { get; } = title;

    public string Group { get; } = group;

    internal bool IsSection => create is null;

    internal Control? Create() => create?.Invoke();

    /// <summary>Whether every word is somewhere on the page.</summary>
    internal bool Has(string search)
    {
        _words ??= $"{Title}\n{words?.Invoke()}";
        foreach (var word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!_words.Contains(word, StringComparison.CurrentCultureIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }

    /// <summary>The group's name is shown above it.</summary>
    public bool StartsGroup
    {
        get => _startsGroup;
        internal set => SetProperty(ref _startsGroup, value);
    }
}
