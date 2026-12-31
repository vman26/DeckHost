using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DeckHost.App.ViewModels;
using DeckHost.Contracts;

namespace DeckHost.App.Views;

/// <summary>The search over the window (Ctrl+K, the box in the header, "Choose what it does").</summary>
public partial class MainWindow
{
    private const string PlugIcon = "M9 3h2v4h4V3h2v4h2v5a5 5 0 0 1-5 5v4h-4v-4a5 5 0 0 1-5-5V7h4Z";
    private const string SettingsIcon = "M4 6h10v2H4Z M18 6h2v2h-2Z M14 4h2v6h-2Z M4 16h2v2H4Z M10 16h10v2H10Z M6 14h2v6H6Z";
    private const string HelpIcon = "M12 2a10 10 0 1 0 0 20a10 10 0 0 0 0-20Z M11 16h2v2h-2Z M8 9a4 4 0 1 1 5 3.9V14h-2v-3h1a2 2 0 1 0-2-2Z";

    private IInputElement? _focusBeforeSearch;

    public bool IsSearching => SearchLayer.IsVisible;

    /// <summary>Opens the search: for the selected control, or for the row that asks for an action.</summary>
    public void OpenSearch()
    {
        if (DataContext is not MainViewModel main || IsSearching)
        {
            return;
        }

        _focusBeforeSearch = FocusManager?.GetFocusedElement();
        var view = new SearchView { DataContext = new SearchViewModel(main, SearchPages()) };
        view.Cancelled += (_, _) => CloseSearch();
        view.Chosen += (_, result) => Choose(result);
        SearchHost.Child = view;
        SearchLayer.IsVisible = true;
        UpdateGuide();
    }

    /// <summary>Closes the search without a choice.</summary>
    public void CloseSearch()
    {
        if (!IsSearching)
        {
            return;
        }

        HideSearch();
        if (!ActionsArea.IsVisible)
        {
            (DataContext as MainViewModel)?.StopPicking();
        }

        _focusBeforeSearch?.Focus();
    }

    private void HideSearch()
    {
        SearchLayer.IsVisible = false;
        SearchHost.Child = null;
        UpdateGuide();
    }

    /// <summary>A plugin's web page is a window of its own, which would be on top of the search.</summary>
    private void HideWebPages(bool hidden)
    {
        SettingsPagesCovered = hidden;
        foreach (var page in this.GetVisualDescendants().OfType<SettingsBrowserHost>())
        {
            page.IsCovered = hidden;
        }
    }

    /// <summary>Whether something is open over the panels: a plugin's page that comes up meanwhile starts hidden.</summary>
    internal bool SettingsPagesCovered { get; private set; }

    private void Search_OnClick(object? sender, RoutedEventArgs e) => OpenSearch();

    private void SearchLayer_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source == SearchLayer)
        {
            e.Handled = true;
            CloseSearch();
        }
    }

    private void Choose(SearchResultViewModel result)
    {
        if (DataContext is not MainViewModel main)
        {
            return;
        }

        var words = (SearchHost.Child?.DataContext as SearchViewModel)?.Text.Trim() ?? string.Empty;
        HideSearch();
        switch (result.Kind)
        {
            case SearchResultKind.Action when result.Target is ActionItemViewModel action:
                GoHome();
                PutOnSelected(action);
                break;
            case SearchResultKind.FindAction:
                GoHome();
                main.SearchText = result.Title;
                ShowActions();
                break;
            case SearchResultKind.Layout when result.Target is ProfileItemViewModel layout:
                GoHome();
                main.ShowLayout(layout);
                break;
            case SearchResultKind.Key when result.Target is PlacedKey key:
                GoHome();
                main.ShowPlace(key.Layout, key.Control);
                ShowSetup();
                break;
            case SearchResultKind.Page when result.Target is SearchPage page:
                page.Open();
                break;
            case SearchResultKind.Ask:
                AssistantButton.IsChecked = true;
                (AssistantArea.Child as AssistantView)?.Ask(words);
                break;
            case SearchResultKind.Store:
                main.StopPicking();
                OpenStore(words);
                break;
            case SearchResultKind.AllActions:
                GoHome();
                main.SearchText = string.Empty;
                ShowActions();
                break;
        }
    }

    /// <summary>The action list with its ready-made setups open.</summary>
    internal void OpenReadyMade()
    {
        GoHome();
        if (DataContext is MainViewModel main)
        {
            main.StopPicking();
            main.SearchText = string.Empty;
            main.ReadyMade.IsExpanded = true;
        }

        ShowActions();
        ActionScroll.Offset = default;
    }

    /// <summary>The plugin store with these words in its search.</summary>
    private void OpenStore(string words)
    {
        OpenPluginManager_OnClick(this, new RoutedEventArgs());
        if (_pages.LastOrDefault().Page is PluginManagerView view)
        {
            view.ShowStore(words);
        }
    }

    private List<SearchPage> SearchPages()
    {
        void Click(Action<object?, RoutedEventArgs> open) => open(this, new RoutedEventArgs());
        List<SearchPage> pages =
        [
            new(T("Look and language"), T("Theme: dark, light or the system's, and the language"), SettingsIcon, () => OpenAppSettings(SettingsPage.Look)),
            new(T("Start and updates"), T("Start at sign-in, the tray, and updates of DeckHost"), SettingsIcon, () => OpenAppSettings(SettingsPage.Start)),
            new(T("Sleep and lock"), T("Dim or turn off an unused device, and what it does when the PC locks"), SettingsIcon, () => OpenAppSettings(SettingsPage.Sleep)),
            new(T("Sound apps"), T("What the keys of apps with sound show and do"), SettingsIcon, () => OpenAppSettings(SettingsPage.Sound)),
            new(T("Local API and AI"), T("Connect Claude, ChatGPT and other apps, scripts and webhooks"), SettingsIcon, () => OpenAppSettings(SettingsPage.Api)),
            new(T("Editing"), T("How long to hold a dragged key to open a page or folder"), SettingsIcon, () => OpenAppSettings(SettingsPage.Editing)),
            new(T("Developer"), T("The debug panel and the device simulator"), SettingsIcon, () => OpenAppSettings(SettingsPage.Developer)),
            new(T("Plugins"), T("Install, update, turn off or remove plugins, and the store"), PlugIcon, () => Click(OpenPluginManager_OnClick)),
            new(T("Automations"), T("Your workflows, what starts them, and the values (variables) they use"), Icons.Workflow, OpenAutomations),
            new(T("Device settings"), T("Brightness, knob lights, idle screen and firmware"), SettingsIcon, () => Click(OpenDeviceSettings_OnClick)),
            new(T("Devices"), T("Add, remove and look up your devices"), Icons.Apps, () => Click(OpenDevices_OnClick)),
            new(T("Add a USB device"), T("Make a button box, pedal or jog wheel into a deck"), Icons.Apps, OpenDeviceCreator),
            new(T("Default background"), T("The background of every profile without one of its own: a color, a picture or layers"), Icons.Stack, OpenDefaultBackground),
            new(T("Backups"), T("Back up all profiles now, or restore a backup of an earlier day"), Icons.Stack, () => OpenAppSettings(SettingsPage.Backups)),
            new(T("Ready-made keys"), T("Fill a page in one go: media, streaming, work, or for one app such as Discord or Photoshop"), Icons.Stack, OpenReadyMade),
            new(T("Shared layouts"), T("Pages and profiles that other people made"), Icons.Stack, OpenSharedLayouts),
            new(T("Import a profile"), T("From DeckHost, the Stream Deck app or the StreamDock app"), Icons.OpenLink, () => Click(ImportProfile_OnClick)),
            new(T("Desktop deck"), T("Your keys in a small window on top of other windows"), Icons.Apps, () => Click(OpenDesktopDeck_OnClick)),
            new(T("Help and about"), T("Version, data folder and logs"), HelpIcon, () => OpenAppSettings(SettingsPage.Help)),
            new(T("Help and support"), T("Documentation, reporting a problem and the log"), HelpIcon, OpenSupport),
            new(T("Welcome guide"), T("Your device, something useful on it and a few tips"), HelpIcon, OpenWelcome),
        ];
        return pages;
    }
}
