using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using DeckHost.App.Platform;
using DeckHost.App.Profiles;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The list on the left, the panel on the right (Setup, Actions, Ask), and remembering how the window was left.</summary>
public partial class MainWindow
{
    /// <summary>The place of the panel in <c>Workspace</c>'s columns.</summary>
    private const int PanelColumn = 3;

    /// <summary>The actions next to Setup.</summary>
    private const double SideBySideWidth = 300;

    /// <summary>Below this the deck would get too small with the actions next to Setup.</summary>
    private const double SideBySideMinimum = 1280;

    /// <summary>What Wider makes of the panel, for a plugin's settings page.</summary>
    private const double WidePanel = 640;

    private bool _showsLooks;
    private RadioButton? _panelTab;
    private double? _panelBeforeWide;
    private string? _layoutPath;
    private WindowLayout _layout = new();
    private DispatcherTimer? _layoutTimer;
    private (ProfileTreeRowViewModel Row, bool WasExpanded)? _pressedRow;

    // ---------------------------------------------------------------- Setup, Actions, Ask

    private bool IsSideBySide => SideBySideButton.IsChecked == true && Bounds.Width >= SideBySideMinimum;

    /// <summary>Shows Setup: what the selected control does and how it looks.</summary>
    public void ShowSetup() => SetupTab.IsChecked = true;

    /// <summary>Shows the actions, ready to search.</summary>
    public void ShowActions()
    {
        if (!IsSideBySide)
        {
            ActionsTab.IsChecked = true;
        }

        ActionSearch.Focus();
    }

    /// <summary>The next editor, and the one that is shown, open on "What it does".</summary>
    private void ShowDoes()
    {
        _showsLooks = false;
        if (EditorHost.Content is ControlCustomizationView view)
        {
            view.ShowsLooks = false;
        }
    }

    private void StopPicking_OnClick(object? sender, RoutedEventArgs e)
    {
        (DataContext as MainViewModel)?.StopPicking();
        ShowSetup();
    }

    private void OnPickRequested(object? sender, EventArgs e) => OpenSearch();

    private void PanelTab_OnChanged(object? sender, RoutedEventArgs e)
    {
        // Each change comes from both buttons, and once before the panels exist.
        if (sender is RadioButton { IsChecked: true } tab && ActionsArea is not null)
        {
            // The tab before this one is unchecked only after this event.
            _panelTab = tab;
            if (tab != ActionsTab && !IsSideBySide)
            {
                (DataContext as MainViewModel)?.StopPicking();
            }

            ArrangePanels();
        }
    }

    private void SideBySide_OnChanged(object? sender, RoutedEventArgs e)
    {
        ArrangePanels();
        RememberLayoutSoon();
    }

    private void ArrangePanels()
    {
        var sideBySide = IsSideBySide;
        if (sideBySide && _panelTab == ActionsTab)
        {
            // Actions has its own place now.
            SetupTab.IsChecked = true;
            return;
        }

        ActionsTab.IsVisible = !sideBySide;
        var ask = _panelTab == AssistantButton;
        if (ask && AssistantArea.Child is null && TryResolve<AssistantViewModel>() is { } assistant)
        {
            var view = new AssistantView { DataContext = assistant };
            AssistantArea.Child = view;
        }

        AssistantArea.IsVisible = ask;
        SetupArea.IsVisible = !ask && _panelTab != ActionsTab;
        ActionsArea.IsVisible = sideBySide || _panelTab == ActionsTab;
        Grid.SetColumn(ActionsArea, sideBySide ? PanelColumn + 1 : PanelColumn);
        Grid.SetRow(ActionsArea, sideBySide ? 0 : 1);
        Grid.SetRowSpan(ActionsArea, sideBySide ? 2 : 1);
        ActionsArea.Width = sideBySide ? SideBySideWidth : double.NaN;
        ActionsArea.BorderThickness = new Thickness(sideBySide ? 1 : 0, 0, 0, 0);
        if (ask)
        {
            GoHome();
            (AssistantArea.Child as AssistantView)?.FocusQuestion();
        }
    }

    /// <summary>Makes the panel wide for a plugin's settings page, or as wide as it was.</summary>
    public void ToggleWidePanel()
    {
        var column = Workspace.ColumnDefinitions[PanelColumn];
        if (_panelBeforeWide is { } before)
        {
            _panelBeforeWide = null;
            column.Width = new GridLength(before);
            return;
        }

        _panelBeforeWide = column.ActualWidth > 0 ? column.ActualWidth : _layout.PanelWidth;
        column.Width = new GridLength(WidePanel);
    }

    private void PanelSplitter_OnDragCompleted(object? sender, VectorEventArgs e)
    {
        _panelBeforeWide = null;
        RememberLayoutSoon();
    }

    /// <summary>
    /// A new editor view for each control, never a reused one: a reused view's choice boxes keep the
    /// previous control's selection while their items change, and wrote it into the new control
    /// (selecting a tile key after a transparent one turned its tile off). The tab stays the same.
    /// </summary>
    private void ShowEditor()
    {
        switch (_workflowSource)
        {
            case { Editor: { } editor }:
                var view = new ControlCustomizationView { DataContext = editor, ShowsLooks = _showsLooks };
                view.TabChanged += (_, _) => _showsLooks = view.ShowsLooks;
                EditorHost.Content = view;
                break;
            case { MultiEditor: { } several }:
                EditorHost.Content = new MultiSelectionView { DataContext = several };
                break;
            default:
                EditorHost.Content = null;
                break;
        }

        // The profile's own settings while nothing is selected; its view lets go of the view model when it is taken out.
        if (_workflowSource is { ShowsProfile: true } main)
        {
            if (ProfileHost.Content is not ProfilePanelView)
            {
                ProfileHost.Content = new ProfilePanelView { DataContext = TryResolve<ProfileManagerViewModel>() ?? new ProfileManagerViewModel(main) };
            }
        }
        else if (_workflowSource is { ShowsPage: true } onPage)
        {
            if (ProfileHost.Content is not PagePanelView)
            {
                ProfileHost.Content = new PagePanelView { DataContext = new ProfileManagerViewModel(onPage, TryResolve<Core.State.VariableStore>(), forPage: true) };
            }
        }
        else
        {
            ProfileHost.Content = null;
        }
    }

    // ---------------------------------------------------------------- the list on the left

    /// <summary>The page or folder on the canvas is another one: its row comes into view.</summary>
    private void OnShownMoved(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (DataContext is MainViewModel { ProfileTree.ShownRow: { } row })
        {
            ProfileTree.ContainerFromItem(row)?.BringIntoView();
        }
    }, Avalonia.Threading.DispatcherPriority.Background);

    private void AddProfile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { SelectedDevice: not null } vm)
        {
            return;
        }

        GoHome();
        var profile = vm.CreateProfile(T("New profile"));
        vm.SelectedProfile = profile;
        vm.ProfileTree.Rows.FirstOrDefault(row => row.IsProfile && row.Layout == profile)?.StartRename();
    }

    private void DeviceChoices_OnTapped(object? sender, TappedEventArgs e)
    {
        DeviceButton.Flyout?.Hide();
        GoHome();
    }

    private void TreeRow_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || sender is not Control { DataContext: ProfileTreeRowViewModel row } control ||
            !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 1)
        {
            // Opening a profile expands it: a double-click turns around what it was before the first click.
            _pressedRow = (row, row.IsExpanded);
            OpenRow(row);
        }
    }

    /// <summary>A profile, page or folder opens on the canvas, and Setup shows its own settings.</summary>
    private void OpenRow(ProfileTreeRowViewModel row)
    {
        GoHome();
        row.Open();
        if (DataContext is not MainViewModel vm || row.IsNewPage)
        {
            return;
        }

        if (row.IsProfile)
        {
            vm.ShowProfile();
        }
        else
        {
            vm.ShowPage();
        }

        ShowSetup();
    }

    private void TreeRowOpen_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProfileTreeRowViewModel row })
        {
            OpenRow(row);
        }
    }

    private void TreeRowSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProfileTreeRowViewModel row })
        {
            OpenRow(row);
        }
    }

    private void TreeRowShare_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProfileTreeRowViewModel row } && DataContext is MainViewModel main)
        {
            ShareLayoutView.Open(this, main, row.Layout, wholeProfile: row.IsProfile);
        }
    }

    private void SharedLayouts_OnClick(object? sender, RoutedEventArgs e) => OpenSharedLayouts();

    /// <summary>The layouts other people shared.</summary>
    internal void OpenSharedLayouts()
    {
        if (DataContext is MainViewModel main)
        {
            OpenSingle(T("Shared layouts"), () => new SharedLayoutsView { DataContext = new SharedLayoutsViewModel(main) });
        }
    }

    /// <summary>
    /// Asks for a profile file. A Stream Deck or StreamDock profile opens a page that shows it first; one of DeckHost is there
    /// at once. With the StreamDock app on this computer the page comes first: it lists that app's profiles.
    /// </summary>
    private async void ImportProfile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (StreamDockProfile.FindInstalled(StreamDockProfile.Folders).Count > 0 && TryResolve<ProfileManagerViewModel>() is { } page)
        {
            page.Section = ProfileManagerViewModel.ManagerSection.Import;
            GoHome();
            OpenPage(T("Import a profile"), new ProfileManagerView { DataContext = page });
            return;
        }

        if (await ProfileManagerView.PickProfileAsync(this) is { } path && TryResolve<ProfileManagerViewModel>() is { } profiles)
        {
            ShowImport(profiles, path);
        }
    }

    /// <summary>Imports a profile file and shows the page for it when there is something to look at.</summary>
    internal void ShowImport(ProfileManagerViewModel profiles, string path)
    {
        profiles.Section = ProfileManagerViewModel.ManagerSection.Import;
        profiles.Import(path);
        if (profiles.HasImportPreview || !profiles.HasImported)
        {
            GoHome();
            OpenPage(T("Import a profile"), new ProfileManagerView { DataContext = profiles });
        }
        else
        {
            profiles.Detach();
        }
    }

    private void TreeRow_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Two quick presses on the arrow already turned it twice.
        if (e.Source is Visual pressed && pressed.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (sender is Control { DataContext: ProfileTreeRowViewModel { IsRenaming: false } row } && _pressedRow is { } first && first.Row == row)
        {
            row.SetExpanded(!first.WasExpanded);
        }
    }

    /// <summary>Enter opens, F2 renames, Delete deletes, left and right collapse and expand, up and down go to the next row.</summary>
    private void TreeRow_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox ||
            sender is not Control { DataContext: ProfileTreeRowViewModel row } || DataContext is not MainViewModel vm)
        {
            return;
        }

        var rows = vm.ProfileTree.Rows;
        var index = rows.IndexOf(row);
        switch (e.Key)
        {
            case Key.Enter or Key.Space:
                OpenRow(row);
                break;
            case Key.F2:
                row.StartRename();
                break;
            case Key.Delete:
                row.Delete();
                FocusRow(Math.Min(index, rows.Count - 1));
                break;
            case Key.Left when row.IsExpanded && row.HasChildren:
                row.SetExpanded(false);
                break;
            case Key.Left:
                FocusRow(rows.Take(index).ToList().FindLastIndex(above => above.Level < row.Level));
                break;
            case Key.Right when row is { HasChildren: true, IsExpanded: false }:
                row.SetExpanded(true);
                break;
            case Key.Right or Key.Down:
                FocusRow(index + 1);
                break;
            case Key.Up:
                FocusRow(index - 1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void FocusRow(int index)
    {
        if (index >= 0 && DataContext is MainViewModel vm && index < vm.ProfileTree.Rows.Count)
        {
            // After the list has made the rows of what was just expanded.
            Dispatcher.UIThread.Post(() =>
            {
                ProfileTree.ScrollIntoView(index);
                ProfileTree.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Border>().FirstOrDefault(static border => border.Tag is "TreeRow")?.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Background);
        }
    }

    private void TreeRename_OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is TextBox box)
        {
            void Start()
            {
                if (box.IsVisible)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        box.Focus();
                        box.SelectAll();
                    }, DispatcherPriority.Background);
                }
            }

            box.PropertyChanged += (_, change) =>
            {
                if (change.Property == IsVisibleProperty)
                {
                    Start();
                }
            };
            Start();
        }
    }

    private void TreeRename_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is (Key.Enter or Key.Escape) && sender is Control { DataContext: ProfileTreeRowViewModel row })
        {
            e.Handled = true;
            row.EndRename(keep: e.Key == Key.Enter);
            FocusRow((DataContext as MainViewModel)?.ProfileTree.Rows.IndexOf(row) ?? -1);
        }
    }

    private void TreeRename_OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProfileTreeRowViewModel row })
        {
            row.EndRename(keep: true);
        }
    }

    // ---------------------------------------------------------------- the window as it was left

    /// <summary>Puts the window back as it was left, and keeps <paramref name="path"/> up to date from then on.</summary>
    public void RememberLayout(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _layout = WindowLayout.Load(path);
        Width = Math.Max(MinWidth, _layout.Width);
        Height = Math.Max(MinHeight, _layout.Height);
        if (_layout.IsReachable(Screens.All.Select(static screen => screen.WorkingArea)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(_layout.X!.Value, _layout.Y!.Value);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (_layout.Maximized)
        {
            WindowState = WindowState.Maximized;
        }

        Workspace.ColumnDefinitions[PanelColumn].Width = new GridLength(_layout.PanelWidth);
        SideBySideButton.IsChecked = _layout.SideBySide;
        if (DataContext is MainViewModel vm)
        {
            vm.ProfileTree.LoadFolded(_layout.Folded);
            vm.ProfileTree.FoldedChanged += OnFoldedChanged;
            vm.ProfileTree.ShownMoved += OnShownMoved;
        }

        // Only now: putting it back is not a change.
        _layoutPath = path;
        PositionChanged += (_, _) => RememberLayoutSoon();
        SizeChanged += (_, _) => RememberLayoutSoon();
    }

    private void OnFoldedChanged(object? sender, EventArgs e) => RememberLayoutSoon();

    /// <summary>Written once, shortly after the last change (a drag changes the size many times).</summary>
    private void RememberLayoutSoon()
    {
        if (_layoutPath is null)
        {
            return;
        }

        if (_layoutTimer is null)
        {
            _layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _layoutTimer.Tick += (_, _) => SaveLayout();
        }

        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    /// <summary>Writes how the window is now (also when DeckHost closes).</summary>
    public void SaveLayout()
    {
        _layoutTimer?.Stop();
        if (_layoutPath is null)
        {
            return;
        }

        // A maximized or minimized window keeps the place and size it had before.
        if (WindowState == WindowState.Normal && IsVisible && Bounds.Width > 0)
        {
            _layout = _layout with { X = Position.X, Y = Position.Y, Width = Bounds.Width, Height = Bounds.Height };
        }

        _layout = _layout with
        {
            Maximized = WindowState == WindowState.Minimized ? _layout.Maximized : WindowState == WindowState.Maximized,
            PanelWidth = WindowLayout.ClampPanel(_panelBeforeWide ?? Workspace.ColumnDefinitions[PanelColumn].Width.Value),
            SideBySide = SideBySideButton.IsChecked == true,
            Folded = (DataContext as MainViewModel)?.ProfileTree.Folded is { Count: > 0 } folded ? folded : null,
        };
        _layout.Save(_layoutPath);
    }
}
