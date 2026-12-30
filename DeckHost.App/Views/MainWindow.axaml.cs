using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DeckHost.App.Views;

/// <summary>
/// The main window: the device in the middle, its profiles with their pages and folders on the left,
/// and Setup (the selected control), Actions or Ask on the right (MainWindow.Panels.cs).
/// Automations, Plugins and Settings are pages next to the list on the left; what opens from a page or the layout is a
/// window over it (<see cref="IPageHost"/>).
/// </summary>
public partial class MainWindow : Window, IPageHost, IDragGhostHost
{
    private const double DragThreshold = 6;

    private readonly List<(string Title, Control Page)> _pages = [];
    private (ControlItemViewModel Control, Point Start, PointerPressedEventArgs Press)? _pendingControlDrag;
    private readonly HoverToOpen _hover = new();
    private readonly Avalonia.Threading.DispatcherTimer _hoverTimer;
    private Control? _hoverElement;
    private Action? _hoverOpen;
    private ControlItemViewModel? _simulatedPress;
    private ControlItemViewModel? _pendingSelection;
    private (Point Start, bool Add, bool Active)? _rubberBand;

    public MainWindow()
    {
        InitializeComponent();

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnControlDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnControlDrop, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave, handledEventsToo: true);
        _hoverTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _hoverTimer.Tick += (_, _) => TickHover();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel);
        SearchKeys.Text = OperatingSystem.IsMacOS() ? "⌘K" : "Ctrl K";

        _titleBar = WindowTitleBar.Merge(this, Header, SearchButton, UpdateBanner);
        foreach (var tool in HeaderTools.Children)
        {
            WindowTitleBar.KeepClickable(tool);
        }

        // Drawn over the header while they are open.
        WindowTitleBar.KeepClickable(SearchLayer);
        WindowTitleBar.KeepClickable(TrayNotice);
        WindowTitleBar.KeepClickable(CoachCard);

        PluginUpdatesBadge.DataContext = TryResolve<PluginUpdatesViewModel>();
        if (TryResolve<UpdateViewModel>() is { } updates)
        {
            UpdateBanner.DataContext = updates;
            UpdateBanner.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(UpdateViewModel.ShowBanner)) { Source = updates });
            updates.DetailsRequested += OpenUpdates;
        }

        // The debug panel is a DeckHost setting.
        DataContextChanged += (_, _) => ApplyDebugSetting(AppSettings.Load());
        DataContextChanged += (_, _) =>
        {
            if (_workflowSource is not null)
            {
                _workflowSource.WorkflowEditorRequested -= OpenWorkflowEditor;
                _workflowSource.PickRequested -= OnPickRequested;
            }

            if (_workflowSource is not null)
            {
                _workflowSource.PropertyChanged -= OnMainViewModelPropertyChanged;
                _workflowSource.OnlyCompatibleActionsChanged -= RememberOnlyCompatible;
            }

            _workflowSource = DataContext as MainViewModel;
            if (_workflowSource is not null)
            {
                _workflowSource.OnlyCompatibleActionsChanged += RememberOnlyCompatible;
                _workflowSource.WorkflowEditorRequested += OpenWorkflowEditor;
                _workflowSource.PickRequested += OnPickRequested;
                _workflowSource.PropertyChanged += OnMainViewModelPropertyChanged;
            }

            ShowEditor();
            UpdatePreviewShown();
        };
        AppSettingsViewModel.Changed += OnSettingsChanged;
        SizeChanged += (_, _) =>
        {
            ArrangePanels();
            PlaceCoachMark();
        };
    }

    private readonly WindowTitleBar _titleBar;
    private MainViewModel? _workflowSource;

    private void OnSettingsChanged(AppSettingsData settings) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyDebugSetting(settings));

    /// <summary>
    /// Lets go of everything that outlives this window, before another one takes its place (another language): the pages'
    /// and panels' view models, the settings and the updates. Its place and size are saved first.
    /// </summary>
    public void LetGo()
    {
        SaveLayout();
        _layoutPath = null;
        CloseSearch();
        GoHome();
        _hoverTimer.Stop();
        AppSettingsViewModel.Changed -= OnSettingsChanged;
        if (TryResolve<UpdateViewModel>() is { } updates)
        {
            updates.DetailsRequested -= OpenUpdates;
        }

        if (AssistantArea.Child is { } assistant)
        {
            assistant.DataContext = null;
            AssistantArea.Child = null;
        }

        if (DataContext is MainViewModel main)
        {
            main.ProfileTree.FoldedChanged -= OnFoldedChanged;
            main.ProfileTree.ShownMoved -= OnShownMoved;
        }

        DataContext = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == WindowStateProperty)
        {
            UpdatePreviewShown();
        }
    }

    /// <summary>The device's pictures only go to the canvas while the window can show them (not in the tray, not minimized).</summary>
    private void UpdatePreviewShown()
    {
        if (DataContext is MainViewModel main)
        {
            main.PreviewShown = IsVisible && WindowState != WindowState.Minimized;
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Editor) or nameof(MainViewModel.MultiEditor) or nameof(MainViewModel.ShowsProfile) or nameof(MainViewModel.ShowsPage))
        {
            ShowEditor();
        }
    }

    /// <summary>The workflow editor as a page (one at a time: a second one replaces the first).</summary>
    private void OpenWorkflowEditor(WorkflowEditorViewModel editor)
    {
        foreach (var open in _pages.Where(static entry => entry.Page is WorkflowEditorView).ToList())
        {
            _pages.Remove(open);
        }

        OpenPage(editor.Title, new WorkflowEditorView { DataContext = editor });
    }

    private static void RememberOnlyCompatible(object? sender, bool value) =>
        AppSettings.Save(AppSettings.Load() with { OnlyCompatibleActions = value });

    private void ApplyDebugSetting(AppSettingsData settings)
    {
        _titleBar.Follow(settings);
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.ShowDebugPanel = settings.ShowDebugPanel;
        vm.ProfileTree.FollowsShown = settings.FollowInProfileList;
        vm.LoadOnlyCompatibleActions(settings.OnlyCompatibleActions);
        vm.ShowDeviceSimulator = settings.DeviceSimulator;

        if (TryResolve<DeckHost.Core.Plugins.PluginCatalog>() is { } catalog)
        {
            var enabled = settings.DeviceSimulator;
            _ = System.Threading.Tasks.Task.Run(() => global::DeckHost.App.App.ApplyDeviceSimulator(catalog, enabled));
        }
    }

    /// <summary>A service from the app's container, or null when there is none (tests, previews).</summary>
    private static T? TryResolve<T>()
        where T : class
    {
        try
        {
            return Ioc.Default.GetService<T>();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- pages

    /// <summary>
    /// What the list on the left opens (Automations, Plugins, Settings) and what needs the room (<see cref="IWidePage"/>) is a page;
    /// everything else is a window over the page or layout it was opened from, which stays as it was.
    /// </summary>
    private static bool IsFullPage(Control page) => IsFromTheList(page) || page is IWidePage;

    private static bool IsFromTheList(Control page) => page is AutomationsView or PluginManagerView or AppSettingsView;

    /// <summary>Whether a window is open over the page or the layout.</summary>
    internal bool HasWindow => _pages.Count > 0 && !IsFullPage(_pages[^1].Page);

    public void OpenPage(string title, Control page)
    {
        if (IsFromTheList(page))
        {
            // Another place, not a step deeper: there is nothing to go back to.
            _pages.Clear();
        }

        _pages.Add((title, page));
        ShowTopPage();
    }

    public void ClosePage(Control page)
    {
        var index = _pages.FindIndex(entry => ReferenceEquals(entry.Page, page) || entry.Page.IsVisualAncestorOf(page));
        if (index < 0)
        {
            return;
        }

        _pages.RemoveRange(index, _pages.Count - index);
        ShowTopPage();
    }

    /// <summary>Shows the page of type <typeparamref name="T"/> if it's open, else opens a new one.</summary>
    private void OpenSingle<T>(string title, Func<T> create)
        where T : Control
    {
        CloseSearch();
        var index = _pages.FindIndex(entry => entry.Page is T);
        if (index < 0)
        {
            OpenPage(title, create());
            return;
        }

        if (index < _pages.Count - 1)
        {
            // Without what was opened from it.
            _pages.RemoveRange(index + 1, _pages.Count - index - 1);
            ShowTopPage();
        }
    }

    private void ShowTopPage()
    {
        AutomationsNav.Classes.Set("current", _pages.Any(static entry => entry.Page is AutomationsView));
        PluginsNav.Classes.Set("current", _pages.Any(static entry => entry.Page is PluginManagerView));
        SettingsNav.Classes.Set("current", _pages.Any(static entry => entry.Page is AppSettingsView));

        var full = _pages.FindLastIndex(static entry => IsFullPage(entry.Page));
        if (DataContext is MainViewModel vm)
        {
            vm.ProfileTree.IsLayoutHidden = full >= 0;
        }

        // The workspace is hidden under a page: a plugin's settings page is a native web view,
        // which would otherwise stay on top of the page (native windows draw above Avalonia).
        Workspace.IsVisible = full < 0;
        PageHost.IsVisible = full >= 0;
        if (full >= 0)
        {
            var (title, page) = _pages[full];
            PageTitle.Text = title;
            PageClose.IsVisible = !IsFromTheList(page);
            PageContent.MaxWidth = page is IWidePage ? double.PositiveInfinity : 1100;
            PageContent.Content = page;
        }
        else
        {
            PageContent.Content = null;
        }

        ShowTopWindow();
        UpdateCoachLayer();
    }

    private IInputElement? _focusBeforeWindow;

    /// <summary>The window on top, over the page or the layout; nothing when a page is on top.</summary>
    private void ShowTopWindow()
    {
        var wasOpen = WindowLayer.IsVisible;
        if (!HasWindow)
        {
            WindowContent.Content = null;
            WindowLayer.IsVisible = false;
            HideWebPages(IsSearching);
            if (wasOpen)
            {
                _focusBeforeWindow?.Focus();
                _focusBeforeWindow = null;
            }

            return;
        }

        if (!wasOpen)
        {
            _focusBeforeWindow = FocusManager?.GetFocusedElement();
        }

        var (title, page) = _pages[^1];
        WindowTitle.Text = title;
        WindowTitle.IsVisible = page is not IHasHeading;
        WindowPanel.VerticalAlignment = page is IHasHeading ? Avalonia.Layout.VerticalAlignment.Stretch : Avalonia.Layout.VerticalAlignment.Center;
        WindowContent.Content = page;
        WindowLayer.IsVisible = true;
        HideWebPages(true);
        WindowClose.Focus();
    }

    private void WindowLayer_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source == WindowLayer)
        {
            e.Handled = true;
            CloseTopPage();
        }
    }

    /// <summary>Closes every page at once and shows the device layout (a click in the list on the left, Ctrl+Home).</summary>
    public void GoHome()
    {
        if (_pages.Count == 0)
        {
            return;
        }

        _pages.Clear();
        ShowTopPage();
    }

    private void PageBack_OnClick(object? sender, RoutedEventArgs e) => CloseTopPage();

    private void CloseTopPage()
    {
        if (_pages.Count > 0)
        {
            _pages.RemoveAt(_pages.Count - 1);
            ShowTopPage();
        }
    }

    /// <summary>One step back: closes the search, the window or the page on top, and on the layout leaves the folder.</summary>
    /// <returns>False when there was nothing to go back from.</returns>
    internal bool StepBack()
    {
        if (TrayNotice.IsVisible)
        {
            return false;
        }

        if (IsSearching)
        {
            CloseSearch();
            return true;
        }

        if (_pages.Count > 0)
        {
            CloseTopPage();
            return true;
        }

        if (DataContext is MainViewModel { IsInFolder: true } main)
        {
            main.CloseFolder();
            return true;
        }

        return false;
    }

    /// <summary>The mouse's back button, wherever the pointer is.</summary>
    private void OnAnyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed && StepBack())
        {
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+K searches from everywhere, also from a page or a text box.
        if (e.Key == Key.K && !e.Handled && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            e.Handled = true;
            if (IsSearching)
            {
                CloseSearch();
            }
            else
            {
                OpenSearch();
            }

            return;
        }

        if (IsSearching)
        {
            return;
        }

        // Esc answers the tray notice with its default (keep running) and ends the tips.
        if (e.Key == Key.Escape && !e.Handled && TrayNotice.IsVisible)
        {
            e.Handled = true;
            AnswerTrayNotice(keepRunning: true);
            return;
        }

        if (e.Key == Key.Escape && !e.Handled && _coachMarks is not null && CoachLayer.IsVisible)
        {
            e.Handled = true;
            _coachMarks.Skip();
            return;
        }

        // Esc leaves a page (unless something inside used it, like a hotkey recorder).
        if (e.Key == Key.Escape && !e.Handled && _pages.Count > 0)
        {
            e.Handled = true;
            CloseTopPage();
            return;
        }

        // Esc on the layout cancels a cut that wasn't pasted (the control stops looking faded).
        if (e.Key == Key.Escape && !e.Handled && _pages.Count == 0 && DataContext is ViewModels.MainViewModel cutting && cutting.CancelCut())
        {
            e.Handled = true;
            return;
        }

        // Then it goes back to one selected control.
        if (e.Key == Key.Escape && !e.Handled && _pages.Count == 0 && DataContext is ViewModels.MainViewModel selecting && selecting.ClearMultiSelection())
        {
            e.Handled = true;
            return;
        }

        // And at last it leaves a folder, unless a field on the right has the focus.
        if (e.Key == Key.Escape && !e.Handled && FocusManager?.GetFocusedElement() is not TextBox && StepBack())
        {
            e.Handled = true;
            return;
        }

        // Ctrl+Home (Cmd+Home) goes back to the layout from any number of pages.
        var homeModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.Home && e.KeyModifiers.HasFlag(homeModifier) && !e.Handled && _pages.Count > 0)
        {
            e.Handled = true;
            GoHome();
            return;
        }

        // Ctrl+Z / Ctrl+Y (Cmd on macOS) undo and redo on the device, Ctrl+C/X/V and Delete work on
        // the selected control, unless a text box or a page (the workflow editor has its own history) takes them.
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Handled || _pages.Count > 0 || DataContext is not ViewModels.MainViewModel main ||
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        // The clipboard keys belong to the device, not to a field of the panel next to it.
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        var onDevice = focused?.FindAncestorOfType<ControlCustomizationView>(includeSelf: true) is null &&
            focused?.FindAncestorOfType<MultiSelectionView>(includeSelf: true) is null;
        if (onDevice && e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && main.SelectedInUseCount > 0)
        {
            e.Handled = true;
            main.DeleteSelection();
            return;
        }

        if (!e.KeyModifiers.HasFlag(command))
        {
            return;
        }

        var redo = e.Key == Key.Y || (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        if (onDevice && e.Key == Key.A)
        {
            e.Handled = true;
            main.SelectAllControls();
        }
        else if (onDevice && main.SelectedControl is not null && e.Key is Key.C or Key.X or Key.V)
        {
            // Ctrl+C / Ctrl+X / Ctrl+V on the selected controls (any page or folder).
            e.Handled = true;
            if (e.Key == Key.C)
            {
                main.CopySelection();
            }
            else if (e.Key == Key.X)
            {
                main.CutSelection();
            }
            else
            {
                main.PasteToSelection();
            }
        }
        else if (redo)
        {
            e.Handled = true;
            main.Redo();
        }
        else if (e.Key == Key.Z)
        {
            e.Handled = true;
            main.Undo();
        }
    }

    private void OpenAppSettings_OnClick(object? sender, RoutedEventArgs e) => OpenAppSettings();

    /// <summary>Opens the settings (also from the tray, which shows this window first).</summary>
    /// <param name="page">A <see cref="SettingsPage"/> key; what was shown last (at first the device being edited) when null.</param>
    public void OpenAppSettings(string? page = null)
    {
        var last = _settingsView?.CurrentKey;
        OpenSingle(T("Settings"), CreateSettings);
        if ((page ?? last) is { } key)
        {
            _settingsView?.Show(key);
        }
    }

    public void OpenAppSettings() => OpenAppSettings(null);

    private AppSettingsView? _settingsView;

    private AppSettingsView CreateSettings()
    {
        var main = DataContext as MainViewModel;
        var view = new AppSettingsView(DeviceSettingsPages(), MoreSettingsPages())
        {
            DataContext = new AppSettingsViewModel(TryResolve<UpdateViewModel>(), main, TryResolve<Core.State.VariableStore>(), TryResolve<Platform.LocalApiService>()),
        };
        void OnDevicesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => view.ReplaceDevices(DeviceSettingsPages()));
        if (main is not null)
        {
            view.AttachedToVisualTree += (_, _) => main.DeviceChoices.CollectionChanged += OnDevicesChanged;
            view.DetachedFromVisualTree += (_, _) => main.DeviceChoices.CollectionChanged -= OnDevicesChanged;
        }

        return _settingsView = view;
    }

    /// <summary>Each listed device with settings, the one being edited first, and the page with all of them.</summary>
    private List<SettingsPage> DeviceSettingsPages()
    {
        var pages = new List<SettingsPage>();
        if (DataContext is MainViewModel main && TryResolve<DeviceSettingsService>() is { } service)
        {
            pages.AddRange(main.ListedDevices.Where(device => service.HasSettings(device.Id)).OrderByDescending(device => device.Id == main.SelectedDevice?.Id)
                .Select(device => new SettingsPage(SettingsPage.Device(device.Id), device.Name, T("Devices"),
                    () => service.Create(device) is { } settings ? new DeviceSettingsView { DataContext = settings } : null,
                    () => service.Create(device)?.SearchWords ?? string.Empty)));
        }

        if (TryResolve<DeckHost.Core.Interfaces.IDeviceHostService>() is { } host)
        {
            pages.Add(new SettingsPage(SettingsPage.Devices, T("All devices"), T("Devices"),
                () => new DeviceManagerView { DataContext = new DeviceManagerViewModel(host, TryResolve<DeviceSettingsService>()) },
                () => T("Add, remove and look up your devices")));
        }

        return pages;
    }

    private static List<SettingsPage> MoreSettingsPages() => TryResolve<ProfileManagerViewModel>() is null
        ? []
        : [new SettingsPage(SettingsPage.Backgrounds, T("Default background"), "DeckHost",
            static () => CreateProfileManager(ProfileManagerViewModel.ManagerSection.DefaultBackground),
            static () => T("The background of every profile without one of its own: a color, a picture or layers")),
           new SettingsPage(SettingsPage.Backups, T("Backups"), "DeckHost",
            static () => CreateProfileManager(ProfileManagerViewModel.ManagerSection.Backups),
            static () => T("Back up all profiles now, or restore a backup of an earlier day"))];

    private static ProfileManagerView? CreateProfileManager(ProfileManagerViewModel.ManagerSection section)
    {
        if (TryResolve<ProfileManagerViewModel>() is not { } profiles)
        {
            return null;
        }

        profiles.Section = section;
        return new ProfileManagerView { DataContext = profiles };
    }

    /// <summary>Opens the update page (the banner's What's new, the tray's update item).</summary>
    public void OpenUpdates()
    {
        if (TryResolve<UpdateViewModel>() is { } updates)
        {
            OpenSingle(T("Update"), () => new UpdateView { DataContext = updates });
        }
    }

    private void OpenDeviceSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { SelectedDevice: { } device })
        {
            OpenAppSettings(SettingsPage.Device(device.Id));
        }
    }

    private void OpenSupport_OnClick(object? sender, RoutedEventArgs e) => OpenSupport();

    private void RestartNormally_OnClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.RestartNormally();

    private void DismissRecovered_OnClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.DismissRecoveredNotice();

    /// <summary>Help and support: documentation, reporting a problem, the support bundle, crash reports.</summary>
    public void OpenSupport() =>
        OpenSingle(T("Help and support"), () => new SupportView
        {
            DataContext = new SupportViewModel(TryResolve<DeckHost.Core.Interfaces.IDeviceHostService>(), TryResolve<DeckHost.Core.Plugins.PluginCatalog>()),
        });

    private void OpenWelcome_OnClick(object? sender, RoutedEventArgs e) => OpenWelcome();

    private void OpenDeviceCreator_OnClick(object? sender, RoutedEventArgs e) => OpenDeviceCreator();

    /// <summary>Starts a device simulator window (this program with --simulator, its own process).</summary>
    private void OpenDesktopDeck_OnClick(object? sender, RoutedEventArgs e) =>
        DesktopDeckWindow.ShowDeck(Ioc.Default.GetRequiredService<DeckHost.Core.Interfaces.IDeviceHostService>());

    private void OpenSimulator_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is not { } program)
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program) { ArgumentList = { "--simulator" }, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            if (Ioc.Default.GetService<Microsoft.Extensions.Logging.ILogger<MainWindow>>() is { } logger)
            {
                Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "Could not start the device simulator");
            }
        }
    }

    /// <summary>The device creator: a USB device DeckHost doesn't know, made into a deck.</summary>
    public void OpenDeviceCreator()
    {
        if (TryResolve<DeckHost.Device.Hid.IHidDeviceSource>() is { } source)
        {
            OpenSingle(T("Add a USB device"), () => new DeviceCreatorView { DataContext = new DeviceCreatorViewModel(TryResolve<DeckHost.Device.Hid.IHidDescriptionStore>(), source) });
        }
    }

    /// <summary>The welcome tour (by itself on the first start).</summary>
    public void OpenWelcome() =>
        OpenSingle(T("Welcome"), () =>
        {
            var welcome = new WelcomeViewModel(DataContext as MainViewModel, TryResolve<DeckHost.Core.Interfaces.IDeviceHostService>(), TryResolve<UpdateViewModel>(), TryResolve<DeviceSettingsService>());

            // On top of the tour: closing it returns to the tour.
            welcome.DeviceCreatorRequested += (_, _) => OpenDeviceCreator();
            welcome.Finished += (_, _) => StartCoachMarks();
            welcome.DesktopDeckRequested += (_, _) => OpenDesktopDeck_OnClick(null, new RoutedEventArgs());
            welcome.SimulatorRequested += (_, _) => OpenSimulator_OnClick(null, new RoutedEventArgs());
            return new WelcomeView { DataContext = welcome };
        });

    /// <summary>On start: a crash since last time opens Help and support; the first start opens the welcome tour.</summary>
    public void ShowStartPages()
    {
        if (Platform.SafeMode.IsOn || SupportViewModel.HasUnseenCrashes())
        {
            OpenSupport();
        }
        else if (WelcomeViewModel.ShouldShow())
        {
            WhatsNewViewModel.MarkSeen();
            OpenWelcome();
        }
        else if (WhatsNewViewModel.ShouldShow())
        {
            WhatsNewViewModel.MarkSeen();
            OpenSingle(T("What's new"), () => new WhatsNewView { DataContext = new WhatsNewViewModel() });
        }
    }

    // ---------------------------------------------------------------- tips (coach marks)

    private CoachMarksViewModel? _coachMarks;

    /// <summary>The tips over the window after the welcome tour, unless they were shown before.</summary>
    public void StartCoachMarks()
    {
        if (!AppSettings.Load().CoachMarksShown)
        {
            ShowCoachMarks();
        }
    }

    /// <summary>The tips over the window, from the first one (More → Show tips).</summary>
    public void ShowCoachMarks()
    {
        if (_coachMarks is not null)
        {
            return;
        }

        // One of the tips points at the actions.
        ShowActionsForTips();
        var marks = new CoachMarksViewModel();
        marks.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CoachMarksViewModel.Index))
            {
                PlaceCoachMark();
            }
        };
        marks.Finished += (_, _) =>
        {
            _coachMarks = null;
            CoachLayer.IsVisible = false;
            CoachCard.DataContext = null;
            try
            {
                AppSettings.Save(AppSettings.Load() with { CoachMarksShown = true });
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
            }
        };
        _coachMarks = marks;
        CoachCard.DataContext = marks;

        // After the page that started them (the welcome tour) has closed and the workspace is laid out.
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateCoachLayer, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void ShowCoachMarks_OnClick(object? sender, RoutedEventArgs e)
    {
        MenuButton.Flyout?.Hide();
        GoHome();
        ShowCoachMarks();
    }

    private void ShowActionsForTips()
    {
        if (!IsSideBySide)
        {
            ActionsTab.IsChecked = true;
        }
    }

    /// <summary>The tips point at the workspace, so they wait while a page covers it.</summary>
    private void UpdateCoachLayer()
    {
        CoachLayer.IsVisible = _coachMarks is not null && _pages.Count == 0;
        if (CoachLayer.IsVisible)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(PlaceCoachMark, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>The highlight around the current tip's part of the window, and its card next to it.</summary>
    private void PlaceCoachMark()
    {
        if (_coachMarks is not { } marks || !CoachLayer.IsVisible)
        {
            return;
        }

        Control target = marks.Current.Target switch
        {
            CoachMarkTarget.Actions => ActionsArea,
            CoachMarkTarget.Device => DeviceArea,
            _ => PickersArea,
        };
        if (target.TranslatePoint(default, CoachLayer) is not { } origin)
        {
            return;
        }

        const double Gap = 12;
        const double Inflate = 4;
        var area = CoachLayer.Bounds.Size;
        var rect = new Avalonia.Rect(origin, target.Bounds.Size).Inflate(Inflate).Intersect(new Avalonia.Rect(area));
        Canvas.SetLeft(CoachHighlight, rect.X);
        Canvas.SetTop(CoachHighlight, rect.Y);
        CoachHighlight.Width = rect.Width;
        CoachHighlight.Height = rect.Height;

        CoachCard.Measure(Size.Infinity);
        var place = CoachMarksViewModel.PlaceCard(rect, CoachCard.DesiredSize, area, Gap);
        Canvas.SetLeft(CoachCard, place.X);
        Canvas.SetTop(CoachCard, place.Y);
    }

    // ---------------------------------------------------------------- the first close to the tray

    private Action<bool>? _trayNoticeAnswer;

    /// <summary>
    /// Says once that closing keeps DeckHost running in the tray, with Keep running and Quit
    /// (<paramref name="answered"/> gets true for Keep running). The app hides or quits after it.
    /// </summary>
    public void AskTrayNotice(Action<bool> answered)
    {
        if (_trayNoticeAnswer is not null)
        {
            return;
        }

        _trayNoticeAnswer = answered;
        TrayNoticeText.Text = TrayCloseNotice.Message;
        TrayNotice.IsVisible = true;
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        TrayNoticeKeep.Focus();
    }

    private void AnswerTrayNotice(bool keepRunning)
    {
        var answer = _trayNoticeAnswer;
        _trayNoticeAnswer = null;
        TrayNotice.IsVisible = false;
        answer?.Invoke(keepRunning);
    }

    private void TrayNoticeKeep_OnClick(object? sender, RoutedEventArgs e) => AnswerTrayNotice(keepRunning: true);

    private void TrayNoticeQuit_OnClick(object? sender, RoutedEventArgs e) => AnswerTrayNotice(keepRunning: false);

    private void OpenPluginManager_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryResolve<PluginManagerViewModel>() is { } plugins)
        {
            OpenSingle(T("Plugins"), () => new PluginManagerView { DataContext = plugins });
        }
    }

    private void OpenAutomations_OnClick(object? sender, RoutedEventArgs e) => OpenAutomations();

    /// <summary>The workflows and the variables.</summary>
    public void OpenAutomations()
    {
        if (DataContext is MainViewModel main)
        {
            OpenSingle(T("Automations"), () => new AutomationsView
            {
                DataContext = new AutomationsViewModel(main, new VariablesViewModel(main.Host, main.WantSystemValues), TryResolve<Platform.WorkflowRuns>()),
            });
        }
    }

    private void OpenDevices_OnClick(object? sender, RoutedEventArgs e) => OpenAppSettings(SettingsPage.Devices);

    /// <summary>What goes for all profiles: the default background, and the backups.</summary>
    internal void OpenDefaultBackground() => OpenAppSettings(SettingsPage.Backgrounds);

    // ---------------------------------------------------------------- pages and folders

    private void CloseFolder_OnClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.CloseFolder();

    // ---------------------------------------------------------------- drag ghost

    public void ShowGhost(string text, IDeckAction? action)
    {
        DragGhostText.Text = text;
        var icon = action is not null && DataContext is MainViewModel vm ? vm.FindActionItem(action)?.Icon : null;
        DragGhostPath.Data = icon?.Geometry;
        DragGhostPath.Fill = icon?.Brush ?? Brushes.White;
        DragGhostIconBox.IsVisible = icon?.HasGeometry == true;
        DragGhostImage.Source = icon?.Image;
        DragGhostImage.IsVisible = icon?.HasImage == true;
        DragGhostVisual.IsVisible = true;
    }

    public void MoveGhost(Point position)
    {
        Canvas.SetLeft(DragGhostVisual, position.X + 14);
        Canvas.SetTop(DragGhostVisual, position.Y + 10);
    }

    public void HideGhost()
    {
        DragGhostVisual.IsVisible = false;
        StopHover();
        if (DataContext is MainViewModel vm)
        {
            ShowNewPageDrop(vm, null);
        }
    }

    // ---------------------------------------------------------------- hover to open while dragging

    /// <summary>What the drag rests on: a row of the profile list, a Folder or Back key or the Back button (and what opening it does).</summary>
    private (string Key, Control Element, Action Open)? FindHoverTarget(DragEventArgs e, MainViewModel vm, IReadOnlyList<string> sourceIds, bool sameLayout)
    {
        if (e.Source is not Visual visual)
        {
            return null;
        }

        foreach (var ancestor in visual.GetSelfAndVisualAncestors())
        {
            switch (ancestor)
            {
                case Control { Tag: "TreeRow", DataContext: ProfileTreeRowViewModel row } line:
                    return HoverOnRow(row, line, vm);
                case RadioButton { Name: "SetupTab" } setup:
                    // An action for the steps of the selected control: they are under Setup.
                    return setup.IsChecked == true ? null : ("setup", setup, ShowSetup);
                case Button { Name: "FolderBackButton" } back:
                    return ("back", back, vm.CloseFolder);
                case Control { Tag: "ControlCard", DataContext: ControlItemViewModel controlItem } card:
                    if (sameLayout && sourceIds.Contains(controlItem.Id, StringComparer.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    if (vm.LayoutBehind(controlItem.Id) is { } layout)
                    {
                        return ("layout:" + layout.Id, card, () => vm.SelectedProfile = layout);
                    }

                    // An action or another control held over a control that does something shows where it can go there.
                    return sourceIds.Count == 1 && controlItem.HasAssignment && !(SetupArea.IsVisible && controlItem == vm.SelectedControl)
                        ? ("places:" + controlItem.Id, card, () =>
                        {
                            vm.SelectControl(controlItem.Control);
                            _showsLooks = false;
                            ShowSetup();
                        })
                        : null;
            }
        }

        return null;
    }

    /// <summary>A collapsed row expands, then a page or folder opens. Only in the profile on the canvas.</summary>
    private static (string Key, Control Element, Action Open)? HoverOnRow(ProfileTreeRowViewModel row, Control line, MainViewModel vm)
    {
        if (row.Layout.RootProfile != vm.SelectedRootProfile)
        {
            return null;
        }

        if (row.IsNewPage)
        {
            return ("new-page", line, () => vm.AddPage());
        }

        if (row is { HasChildren: true, IsExpanded: false })
        {
            return ("expand:" + row.Key, line, () => row.SetExpanded(true));
        }

        return row.IsProfile || row.IsCurrent ? null : ("row:" + row.Key, line, row.Open);
    }

    private void UpdateHover(DragEventArgs e, MainViewModel vm, IReadOnlyList<string> sourceIds, bool sameLayout)
    {
        var target = FindHoverTarget(e, vm, sourceIds, sameLayout);
        if (target?.Key != _hover.Target)
        {
            if (_hover.Target is null && target is not null)
            {
                // Read once per hover, so a change in DeckHost settings counts from the next drag.
                _hover.Delay = HoverToOpen.FromSeconds(AppSettings.Load().HoverOpenSeconds);
            }

            _hoverElement = target?.Element;
            _hoverOpen = target?.Open;
        }

        _hover.Hover(target?.Key, DateTimeOffset.UtcNow);
        if (target is null)
        {
            HoverRing.IsVisible = false;
            _hoverTimer.Stop();
        }
        else if (!_hoverTimer.IsEnabled)
        {
            _hoverTimer.Start();
        }
    }

    /// <summary>Fills the ring around the hovered target and opens it when the wait is over.</summary>
    private void TickHover()
    {
        var (progress, open) = _hover.Hover(_hover.Target, DateTimeOffset.UtcNow);
        if (open)
        {
            HoverRing.IsVisible = false;
            var action = _hoverOpen;
            _hoverElement = null;
            _hoverOpen = null;
            action?.Invoke();
            return;
        }

        if (progress <= 0 || _hoverElement is not { } element || TopLevel.GetTopLevel(element) is null ||
            element.TranslatePoint(default, DragLayer) is not { } topLeft ||
            element.TranslatePoint(new Point(element.Bounds.Width, element.Bounds.Height), DragLayer) is not { } bottomRight)
        {
            HoverRing.IsVisible = false;
            return;
        }

        const double outset = 4;
        Canvas.SetLeft(HoverRing, topLeft.X - outset);
        Canvas.SetTop(HoverRing, topLeft.Y - outset);
        HoverRing.Width = Math.Max(0, bottomRight.X - topLeft.X + 2 * outset);
        HoverRing.Height = Math.Max(0, bottomRight.Y - topLeft.Y + 2 * outset);
        HoverRing.Progress = progress;
        HoverRing.IsVisible = true;
    }

    private void StopHover()
    {
        _hover.Reset();
        _hoverTimer.Stop();
        _hoverElement = null;
        _hoverOpen = null;
        HoverRing.IsVisible = false;
    }

    /// <summary>The drag left the window (not just one element for another inside it).</summary>
    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        var position = e.GetPosition(this);
        if (position.X <= 0 || position.Y <= 0 || position.X >= Bounds.Width || position.Y >= Bounds.Height)
        {
            StopHover();
            if (DataContext is MainViewModel vm)
            {
                ShowNewPageDrop(vm, null);
            }
        }
    }

    // ---------------------------------------------------------------- dragging actions and controls

    private (ActionItemViewModel Action, Point Start, PointerPressedEventArgs Press)? _pendingActionDrag;

    /// <summary>A press on an action puts it on the selected control; moving first drags it onto the device.</summary>
    private void ActionCard_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pendingActionDrag = null;
        if (sender is Control { DataContext: ActionItemViewModel actionItem } card && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            card.Focus();
            _pendingActionDrag = (actionItem, e.GetPosition(this), e);
        }
    }

    private async void ActionCard_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pendingActionDrag is not { } pending || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var offset = e.GetPosition(this) - pending.Start;
        if (Math.Abs(offset.X) < DragThreshold && Math.Abs(offset.Y) < DragThreshold)
        {
            return;
        }

        _pendingActionDrag = null;
        var dataTransfer = new DataTransfer();
        dataTransfer.Add(DataTransferItem.Create(DragFormats.Action, pending.Action.Action));
        ShowGhost(pending.Action.Name, pending.Action.Action);
        MoveGhost(e.GetPosition(this));
        var main = DataContext as MainViewModel;
        if (main is not null)
        {
            // Setup shows where it can go on the selected control.
            main.DraggedAction = pending.Action;
            main.IsDragging = true;
        }

        try
        {
            await DragDrop.DoDragDropAsync(pending.Press, dataTransfer, DragDropEffects.Copy);
        }
        finally
        {
            if (main is not null)
            {
                main.DraggedAction = null;
                main.IsDragging = false;
            }

            HideGhost();
        }
    }

    private void ActionCard_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pendingActionDrag is { } pressed && e.InitialPressMouseButton == MouseButton.Left)
        {
            _pendingActionDrag = null;
            PutOnSelected(pressed.Action);
        }
    }

    /// <summary>Puts an action from the list on the selected control and shows its settings.</summary>
    internal void PutOnSelected(ActionItemViewModel action)
    {
        if (DataContext is MainViewModel { SelectedControl: { } selected } vm)
        {
            PutOn(vm, selected.Control, action.Action);
        }
    }

    private void PutOn(MainViewModel vm, PhysicalControl control, IDeckAction action)
    {
        ShowDoes();
        if (vm.Pick(action))
        {
            if (!vm.IsPicking)
            {
                ShowSetup();
            }
        }
        else if (vm.PlaceAction(control, action))
        {
            ShowSetup();
        }
    }

    /// <summary>
    /// The device canvas from the keyboard: Enter customizes the focused control, Space presses it,
    /// + and − turn a knob, Delete removes its action and the arrow keys go to the next control.
    /// </summary>
    private void ControlCard_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not MainViewModel vm || sender is not Control { DataContext: ControlItemViewModel controlItem } control)
        {
            return;
        }

        var inputs = controlItem.Control.Inputs;
        switch (e.Key)
        {
            case Key.Enter:
                vm.SelectControl(controlItem.Control);
                ShowSetup();
                break;
            case Key.Space when e.KeyModifiers.HasFlag(CommandModifier):
                vm.ToggleSelection(controlItem);
                break;
            case Key.Space when inputs.HasFlag(InputCapabilities.Press):
                vm.SelectControl(controlItem.Control);
                vm.Simulate(controlItem, InputCapabilities.Press, 1);
                if (inputs.HasFlag(InputCapabilities.Release))
                {
                    vm.Simulate(controlItem, InputCapabilities.Release, 0);
                }

                break;
            case Key.Space when inputs.HasFlag(InputCapabilities.Swipe):
                vm.Simulate(controlItem, InputCapabilities.Swipe, 1);
                break;
            case Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract when inputs.HasFlag(InputCapabilities.Rotate):
                vm.Simulate(controlItem, InputCapabilities.Rotate, e.Key is Key.OemPlus or Key.Add ? 1 : -1);
                break;
            case Key.Delete or Key.Back when vm.IsInMultiSelection(controlItem):
                vm.DeleteSelection();
                break;
            case Key.Delete or Key.Back when controlItem.AssignedBinding is not null:
                vm.RemoveAssignment(controlItem.Control);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                var items = vm.ControlItems;
                var rects = items.Select(static item => new Avalonia.Rect(item.X, item.Y, item.Width, item.Height)).ToList();
                var direction = e.Key switch
                {
                    Key.Left => CanvasDirection.Left,
                    Key.Right => CanvasDirection.Right,
                    Key.Up => CanvasDirection.Up,
                    _ => CanvasDirection.Down,
                };
                if (CanvasNavigation.Next(rects, items.IndexOf(controlItem), direction) is { } next)
                {
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    {
                        // Shift+arrow selects on the way.
                        vm.SelectControls([controlItem, items[next]], add: vm.IsInMultiSelection(controlItem));
                    }

                    FocusControlCard(control, items[next]);
                }

                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>Moves the keyboard focus to the card of <paramref name="target"/>, a sibling of <paramref name="from"/>.</summary>
    private static void FocusControlCard(Control from, ControlItemViewModel target)
    {
        var items = from.FindAncestorOfType<ItemsControl>();
        var card = items?.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => ReferenceEquals(border.DataContext, target) && border.Focusable);
        card?.Focus(NavigationMethod.Directional);
    }

    /// <summary>Enter on an action in the list puts it on the selected control, like dropping it there.</summary>
    private void ActionCard_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not (Key.Enter or Key.Space) || DataContext is not MainViewModel vm ||
            sender is not Control { DataContext: ActionItemViewModel actionItem } || vm.SelectedControl is null)
        {
            return;
        }

        e.Handled = true;
        PutOnSelected(actionItem);
    }

    private void ControlCard_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainViewModel vm ||
            sender is not Control { DataContext: ControlItemViewModel controlItem } control)
        {
            return;
        }

        _pendingSelection = null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            // Right-click on one of several selected controls keeps them: its menu works on all of them.
            if (!vm.IsInMultiSelection(controlItem))
            {
                vm.SelectControl(controlItem.Control);
            }

            return;
        }

        e.Handled = true;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _pendingControlDrag = null;
            vm.ExtendSelectionTo(controlItem);
            return;
        }

        if (e.KeyModifiers.HasFlag(CommandModifier) || (vm.IsInMultiSelection(controlItem) && e.ClickCount < 2))
        {
            // Ctrl+click adds or removes it, a click selects only this one: when the button comes up,
            // because a drag that starts here takes the whole selection (with Ctrl as a copy).
            _pendingSelection = controlItem;
            _pendingControlDrag = controlItem.AssignedBinding is null ? null : (controlItem, e.GetPosition(control), e);
            return;
        }

        // Selecting a control opens its Setup on the right; a double-click presses it
        // (it runs the real action, as the device would).
        vm.SelectControl(controlItem.Control);
        ShowSetup();
        if (e.ClickCount >= 2)
        {
            _pendingControlDrag = null;
            SimulatePress(vm, controlItem, control, e);
            return;
        }

        // Only start dragging once the pointer actually moves, so clicks still select.
        _pendingControlDrag = controlItem.AssignedBinding is null ? null : (controlItem, e.GetPosition(control), e);
    }

    private async void ControlCard_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pendingControlDrag is not { } pending ||
            sender is not Control control ||
            !ReferenceEquals(control.DataContext, pending.Control) ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var offset = e.GetPosition(control) - pending.Start;
        if (Math.Abs(offset.X) < DragThreshold && Math.Abs(offset.Y) < DragThreshold)
        {
            return;
        }

        _pendingControlDrag = null;
        _pendingSelection = null;
        var controlItem = pending.Control;
        if (controlItem.AssignedBinding is not { } binding)
        {
            return;
        }

        var dataTransfer = new DataTransfer();
        dataTransfer.Add(DataTransferItem.Create(DragFormats.Control, controlItem.Id));
        var ghost = binding.Called;
        var isSeveral = false;
        if (DataContext is MainViewModel main && main.IsInMultiSelection(controlItem))
        {
            var together = main.SelectedControls.Where(item => main.SelectedProfile?.GetModel(item.Id) is not null).Select(static item => item.Id).ToArray();
            if (together.Length > 1)
            {
                dataTransfer.Add(DataTransferItem.Create(DragFormats.Controls, together));
                ghost = T($"{together.Length} controls");
                isSeveral = true;
            }
        }

        if ((DataContext as MainViewModel)?.SelectedProfile is { } sourceLayout)
        {
            // Hovering can open another page or folder before the drop: the drop needs to know where the control came from.
            dataTransfer.Add(DataTransferItem.Create(DragFormats.Layout, sourceLayout.Id));
        }
        dataTransfer.Add(DataTransferItem.Create(DragFormats.Action, binding.PrimaryAction.Action));

        // The drop handler moves (or with Ctrl copies/swaps) the binding, or removes it when it's
        // dropped where there is no control. A cancelled drag (Esc, outside the window) changes nothing.
        ShowGhost(ghost, binding.PrimaryAction.Action);
        MoveGhost(e.GetPosition(this));
        var vm = DataContext as MainViewModel;
        if (vm is not null)
        {
            vm.IsDragging = true;
            vm.DraggedKey = !isSeveral && vm.SelectedProfile is { } from ? new DraggedKey(from, controlItem.Id, binding) : null;
        }

        try
        {
            await DragDrop.DoDragDropAsync(pending.Press, dataTransfer, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            if (vm is not null)
            {
                vm.DraggedKey = null;
                vm.IsDragging = false;
            }

            HideGhost();
        }
    }

    private void ControlCard_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pendingControlDrag = null;
        if (_pendingSelection is { } clicked && e.InitialPressMouseButton == MouseButton.Left && DataContext is MainViewModel selecting)
        {
            if (e.KeyModifiers.HasFlag(CommandModifier))
            {
                selecting.ToggleSelection(clicked);
            }
            else
            {
                selecting.SelectControl(clicked.Control);
            }
        }

        _pendingSelection = null;
        if (_simulatedPress is { } pressed && DataContext is MainViewModel vm)
        {
            _simulatedPress = null;
            vm.Simulate(pressed, InputCapabilities.Release, 0);
        }
    }

    // ---------------------------------------------------------------- a rectangle around controls

    /// <summary>Dragging beside the controls draws a rectangle that selects what it touches (with Ctrl or Shift: adds it).</summary>
    private void DeviceBackground_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || !e.GetCurrentPoint(DeviceBackground).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _rubberBand = (e.GetPosition(DeviceBackground), e.KeyModifiers.HasFlag(CommandModifier) || e.KeyModifiers.HasFlag(KeyModifiers.Shift), false);
        e.Pointer.Capture(DeviceBackground);
        e.Handled = true;
    }

    private void DeviceBackground_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_rubberBand is not { } band)
        {
            return;
        }

        var position = e.GetPosition(DeviceBackground);
        var offset = position - band.Start;
        if (!band.Active && Math.Abs(offset.X) < DragThreshold && Math.Abs(offset.Y) < DragThreshold)
        {
            return;
        }

        _rubberBand = band with { Active = true };
        var area = new Avalonia.Rect(band.Start, position).Normalize().Intersect(new Avalonia.Rect(DeviceBackground.Bounds.Size));
        Canvas.SetLeft(SelectionBand, area.X);
        Canvas.SetTop(SelectionBand, area.Y);
        SelectionBand.Width = area.Width;
        SelectionBand.Height = area.Height;
        SelectionBand.IsVisible = true;
    }

    private void DeviceBackground_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_rubberBand is not { } band)
        {
            return;
        }

        EndRubberBand();
        e.Pointer.Capture(null);
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (!band.Active)
        {
            // A click beside the controls: back to one.
            if (!band.Add)
            {
                vm.ClearMultiSelection();
            }

            return;
        }

        // The device is drawn scaled to fit: compare in its own coordinates.
        if (DeviceBackground.TransformToVisual(DevicePanel) is { } toDevice)
        {
            var area = new Avalonia.Rect(band.Start, e.GetPosition(DeviceBackground)).Normalize().TransformToAABB(toDevice);
            vm.SelectControls([.. vm.ControlItems.Where(item => area.Intersects(new Avalonia.Rect(item.X, item.Y, item.Width, item.Height)))], band.Add);
        }
    }

    private void DeviceBackground_OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndRubberBand();

    private void EndRubberBand()
    {
        _rubberBand = null;
        SelectionBand.IsVisible = false;
    }

    private void ControlCard_OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not MainViewModel vm ||
            sender is not Control { DataContext: ControlItemViewModel controlItem } ||
            !controlItem.Control.Inputs.HasFlag(InputCapabilities.Rotate) ||
            e.Delta.Y == 0)
        {
            return;
        }

        e.Handled = true;
        vm.Simulate(controlItem, InputCapabilities.Rotate, e.Delta.Y > 0 ? 1 : -1);
    }

    /// <summary>A double-click: the input the hardware would send for this control.</summary>
    private void SimulatePress(MainViewModel vm, ControlItemViewModel controlItem, Control control, PointerPressedEventArgs e)
    {
        var inputs = controlItem.Control.Inputs;
        if (inputs.HasFlag(InputCapabilities.Swipe) && !inputs.HasFlag(InputCapabilities.Press))
        {
            var leftHalf = e.GetPosition(control).X < control.Bounds.Width / 2;
            vm.Simulate(controlItem, InputCapabilities.Swipe, leftHalf ? -1 : 1);
            return;
        }

        if (!inputs.HasFlag(InputCapabilities.Press))
        {
            return;
        }

        vm.Simulate(controlItem, InputCapabilities.Press, 1);

        // Hold until the mouse button is released, for controls that report a release.
        if (inputs.HasFlag(InputCapabilities.Release))
        {
            _simulatedPress = controlItem;
            e.Pointer.Capture(control);
        }
    }

    private void OnControlDragOver(object? sender, DragEventArgs e)
    {
        MoveGhost(e.GetPosition(this));

        // Handled already: a drop zone inside the editor (Multi Action steps) took it.
        if (e.Handled)
        {
            return;
        }

        e.DragEffects = DragDropEffects.None;
        e.Handled = true;

        if (DataContext is not MainViewModel vm || !TryGetDraggedAction(e, out var action))
        {
            return;
        }

        var fromControl = TryGetDraggedSourceControl(e, out var sourceId);
        var overPlace = DropPlaceAt(e);
        foreach (var place in vm.DropPlaces)
        {
            place.IsOver = place == overPlace;
        }

        if (overPlace is not null)
        {
            StopHover();
            e.DragEffects = fromControl && !IsCopyRequested(e) ? DragDropEffects.Move : DragDropEffects.Copy;
            return;
        }

        var source = SourceLayout(e, vm);
        var sameLayout = source is null || source == vm.SelectedProfile;
        var sourceIds = DraggedControls(e, sourceId);
        UpdateHover(e, vm, sourceIds, sameLayout);
        var newPage = fromControl ? NewPageRowAt(e, vm) : null;
        ShowNewPageDrop(vm, newPage);
        if (newPage is not null)
        {
            e.DragEffects = IsCopyRequested(e) ? DragDropEffects.Copy : DragDropEffects.Move;
            return;
        }

        if (fromControl && TryGetDropLayout(e, vm, sourceIds, sameLayout, out var layout))
        {
            // Onto a page in the list, a Folder key, a Back key or the Back button: to that page or folder.
            // Allowed even when it's full, so the drop arrives and says why it stays where it was.
            e.DragEffects = layout is null ? DragDropEffects.None : IsCopyRequested(e) ? DragDropEffects.Copy : DragDropEffects.Move;
            return;
        }

        if (fromControl && vm.HasDropPlaces && IsInside(e, DropPlacesArea))
        {
            return;
        }

        if (!TryGetDropTargetControl(e, out var targetControl))
        {
            // An assignment dragged off its control can be dropped anywhere to remove it.
            e.DragEffects = fromControl ? DragDropEffects.Move : DragDropEffects.None;
            return;
        }

        if (fromControl)
        {
            // Onto another control: allowed even when it doesn't fit there, so the drop says why it stays where it was.
            var allowed = !sameLayout || !string.Equals(sourceId, targetControl.Id, StringComparison.OrdinalIgnoreCase);
            if (allowed)
            {
                e.DragEffects = IsCopyRequested(e) ? DragDropEffects.Copy : DragDropEffects.Move;
            }

            return;
        }

        if (vm.CanDropAction(action, targetControl))
        {
            e.DragEffects = DragDropEffects.Copy;
        }
    }

    private void OnControlDrop(object? sender, DragEventArgs e)
    {
        HideGhost();
        if (e.Handled)
        {
            return;
        }

        e.Handled = true;

        if (DataContext is not MainViewModel vm || !TryGetDraggedAction(e, out var action))
        {
            return;
        }

        var fromControl = TryGetDraggedSourceControl(e, out var sourceId);
        if (DropPlaceAt(e) is { } place)
        {
            if (!fromControl)
            {
                vm.PlaceOnKey(place.Place, action);
            }
            else if (vm.DraggedKey is { } key)
            {
                vm.PlaceOnKey(place.Place, key, copy: IsCopyRequested(e));
            }

            return;
        }

        if (fromControl && vm.HasDropPlaces && IsInside(e, DropPlacesArea))
        {
            // Beside the places: not a place to remove it.
            return;
        }

        var source = SourceLayout(e, vm) ?? vm.SelectedProfile;
        var sameLayout = source is null || source == vm.SelectedProfile;
        var sourceIds = DraggedControls(e, sourceId);
        var several = sourceIds.Count > 1;
        if (fromControl && source is not null && NewPageRowAt(e, vm) is not null)
        {
            vm.MoveToNewPage(source, sourceIds, copy: IsCopyRequested(e));
            return;
        }

        if (fromControl && source is not null && TryGetDropLayout(e, vm, sourceIds, sameLayout, out var layout))
        {
            if (layout is not null && several)
            {
                vm.MoveToLayout(source, sourceIds, layout, copy: IsCopyRequested(e));
            }
            else if (layout is not null)
            {
                // Refused (a full folder): the binding stays and a warning says why.
                vm.MoveToLayout(source, sourceId, layout, copy: IsCopyRequested(e));
            }

            return;
        }

        if (!TryGetDropTargetControl(e, out var targetControl))
        {
            if (fromControl && source is not null)
            {
                vm.RemoveFromLayout(source, sourceIds);
            }

            return;
        }

        if (fromControl)
        {
            if (several)
            {
                if (!sameLayout || !string.Equals(sourceId, targetControl.Id, StringComparison.OrdinalIgnoreCase))
                {
                    vm.MoveSeveral(source!, sourceIds, sourceId, targetControl.Id, copy: IsCopyRequested(e));
                }
            }
            else if (!sameLayout)
            {
                vm.MoveFromLayout(source!, sourceId, targetControl.Id, copy: IsCopyRequested(e));
            }
            else if (!string.Equals(sourceId, targetControl.Id, StringComparison.OrdinalIgnoreCase))
            {
                vm.MoveBinding(sourceId, targetControl.Id, copy: IsCopyRequested(e));
            }

            return;
        }

        // The actions stay open for the next one.
        _showsLooks = false;
        vm.PlaceAction(targetControl, action);
    }

    /// <summary>
    /// Whether a control is dropped where it goes to another layout: a page or folder in the list, the folder's Back
    /// button, or another control that is a Folder key or a Back key. <paramref name="layout"/> is
    /// that page or folder (null when there is none, e.g. a Back key outside a folder).
    /// </summary>
    private static bool TryGetDropLayout(DragEventArgs e, MainViewModel vm, IReadOnlyList<string> sourceIds, bool sameLayout, out ProfileItemViewModel? layout)
    {
        layout = null;
        if (e.Source is not Visual visual)
        {
            return false;
        }

        foreach (var ancestor in visual.GetSelfAndVisualAncestors())
        {
            switch (ancestor)
            {
                case Control { DataContext: ProfileTreeRowViewModel row }:
                    // Another profile's rows take nothing (and dropping there doesn't remove it either).
                    layout = !row.IsProfile && row.Layout.RootProfile == vm.SelectedRootProfile ? row.Layout : null;
                    return true;
                case Control { Name: "FolderBackButton" }:
                    layout = vm.FolderParent;
                    return true;
                case Control { DataContext: ControlItemViewModel controlItem }:
                    if ((sameLayout && sourceIds.Contains(controlItem.Id, StringComparer.OrdinalIgnoreCase)) || vm.LayoutBehind(controlItem.Id) is not { } behind)
                    {
                        return false;
                    }

                    layout = behind;
                    return true;
            }
        }

        return false;
    }

    /// <summary>The page or folder a dragged control came from (null for an action from the list).</summary>
    private static ProfileItemViewModel? SourceLayout(DragEventArgs e, MainViewModel vm) =>
        vm.FindLayout(e.DataTransfer.TryGetValue(DragFormats.Layout));

    /// <summary>The New page row under the drag, in the profile on the canvas.</summary>
    private static ProfileTreeRowViewModel? NewPageRowAt(DragEventArgs e, MainViewModel vm) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(static control => control.Tag is "TreeRow")?.DataContext
            is ProfileTreeRowViewModel { IsNewPage: true } row && row.Layout == vm.SelectedRootProfile ? row : null;

    /// <summary>The New page row says that a drop makes a page, as long as a control is over it.</summary>
    private static void ShowNewPageDrop(MainViewModel vm, ProfileTreeRowViewModel? over)
    {
        foreach (var row in vm.ProfileTree.Rows)
        {
            row.IsDropTarget = row == over;
        }
    }

    /// <summary>Every control of the drag: the grabbed one, and the ones selected with it.</summary>
    private static IReadOnlyList<string> DraggedControls(DragEventArgs e, string sourceId) =>
        e.DataTransfer.TryGetValue(DragFormats.Controls) is { Length: > 0 } together ? together : [sourceId];

    /// <summary>Ctrl, or Cmd on macOS (where Ctrl+click is a right-click).</summary>
    private static KeyModifiers CommandModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private static bool IsCopyRequested(DragEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Control);

    private static bool TryGetDraggedSourceControl(DragEventArgs e, out string controlId)
    {
        controlId = e.DataTransfer.TryGetValue(DragFormats.Control) ?? string.Empty;
        return controlId.Length > 0;
    }

    /// <summary>Right-click → Try it: the action runs as if the control was pressed (a swipe bar: swiped right).</summary>
    private void ControlTry_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !TryGetMenuControl(sender, out var controlItem))
        {
            return;
        }

        vm.TryControl(controlItem);
    }

    private void ControlDocs_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetMenuControl(sender, out var controlItem) && controlItem.AssignedBinding?.Model.Action.PluginId is { } pluginId)
        {
            OpenPluginDocs(pluginId);
        }
    }

    private void GroupDocs_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PluginActionGroupViewModel group })
        {
            OpenPluginDocs(group.PluginId);
        }
    }

    private void ActionDocs_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ActionItemViewModel action })
        {
            OpenPluginDocs(action.PluginId);
        }
    }

    /// <summary>The page of a plugin with its documentation (right-click on a control, an action or a plugin in the list).</summary>
    public void OpenPluginDocs(string pluginId)
    {
        if (TryResolve<PluginManagerViewModel>()?.CreatePage(pluginId) is { } page)
        {
            OpenPage(page.Plugin.Name, new PluginPageView { DataContext = page });
        }
    }

    private void ControlRemove_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !TryGetMenuControl(sender, out var controlItem))
        {
            return;
        }

        if (vm.IsInMultiSelection(controlItem))
        {
            vm.DeleteSelection();
            return;
        }

        vm.DeleteControl(controlItem.Id);
    }

    private void ControlCut_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && TryGetMenuControl(sender, out var controlItem))
        {
            if (!vm.IsInMultiSelection(controlItem))
            {
                vm.SelectControl(controlItem.Control);
            }

            vm.CutSelection();
        }
    }

    private void ControlCopy_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && TryGetMenuControl(sender, out var controlItem))
        {
            if (!vm.IsInMultiSelection(controlItem))
            {
                vm.SelectControl(controlItem.Control);
            }

            vm.CopySelection();
        }
    }

    private void ControlPaste_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && TryGetMenuControl(sender, out var controlItem))
        {
            if (vm.IsInMultiSelection(controlItem))
            {
                vm.PasteToSelection();
                return;
            }

            vm.PasteToControl(controlItem.Id);
        }
    }

    /// <summary>Paste is only offered when something was cut or copied, and names it; the others say when they take several controls.</summary>
    private void ControlMenu_OnOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || DataContext is not MainViewModel vm)
        {
            return;
        }

        foreach (var item in menu.Items.OfType<MenuItem>().Where(static item => item.Tag is "paste"))
        {
            item.IsEnabled = vm.CanPaste;
            item.Header = vm.CanPaste ? T($"Paste {vm.ClipboardName}") : T("Paste");
        }

        if (!TryGetMenuControl(menu, out var controlItem))
        {
            return;
        }

        var several = vm.IsInMultiSelection(controlItem);
        var count = several ? vm.SelectedInUseCount : 0;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is "Cut" or "Copy" or "Delete")
            {
                item.IsEnabled = several ? count > 0 : controlItem.HasAssignment;
                item.Header = several ? $"{item.Tag} {count} controls" : item.Tag;
            }
        }
    }

    /// <summary>Right-click on Undo or Redo: the steps, to take several at once.</summary>
    private void Undo_OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || sender is not Button button)
        {
            return;
        }

        e.Handled = true;
        var list = new UndoListView { DataContext = button == RedoButton ? vm.RedoSteps() : vm.UndoSteps() };
        var flyout = new Flyout { Content = list, Placement = PlacementMode.BottomEdgeAlignedRight };
        list.Taken += (_, _) => flyout.Hide();
        flyout.ShowAt(button);
    }

    /// <summary>The place in Setup under a dragged action.</summary>
    private static DropPlaceViewModel? DropPlaceAt(DragEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(static control => control.Tag is "DropPlace")?.DataContext as DropPlaceViewModel;

    private static bool IsInside(DragEventArgs e, Visual area) => e.Source is Visual visual && (visual == area || area.IsVisualAncestorOf(visual));

    private static bool TryGetDraggedAction(DragEventArgs e, out IDeckAction action)
    {
        if (e.DataTransfer.TryGetValue(DragFormats.Action) is { } draggedAction)
        {
            action = draggedAction;
            return true;
        }

        action = null!;
        return false;
    }

    private static bool TryGetDropTargetControl(DragEventArgs e, out PhysicalControl targetControl)
    {
        if (e.Source is Visual visual)
        {
            foreach (var ancestor in visual.GetSelfAndVisualAncestors())
            {
                if (ancestor is Control { DataContext: ControlItemViewModel controlItem })
                {
                    targetControl = controlItem.Control;
                    return true;
                }
            }
        }

        targetControl = null!;
        return false;
    }

    private static bool TryGetMenuControl(object? sender, out ControlItemViewModel controlItem)
    {
        if (sender is StyledElement { DataContext: ControlItemViewModel item })
        {
            controlItem = item;
            return true;
        }

        controlItem = null!;
        return false;
    }
}
