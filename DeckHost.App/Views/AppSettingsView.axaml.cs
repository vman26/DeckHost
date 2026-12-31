using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>
/// The Settings page: a list on the left with the devices and DeckHost's own sections, one of them shown on the right,
/// and a search that leaves only what has the words. The window adds the pages that are views of their own.
/// </summary>
public partial class AppSettingsView : UserControl
{
    private readonly List<SettingsPage> _pages;
    private SettingsPage? _current;

    /// <param name="devices">The devices' settings and the list of devices, above DeckHost's own.</param>
    /// <param name="more">Other views; they come after "Sleep and lock".</param>
    public AppSettingsView(IReadOnlyList<SettingsPage> devices, IReadOnlyList<SettingsPage> more)
        : this()
    {
        _pages.InsertRange(_pages.FindIndex(static page => page.Key == SettingsPage.Sleep) + 1, more);
        _pages.InsertRange(0, devices);
        Filter();
        Show(_pages[0]);
    }

    public AppSettingsView()
    {
        InitializeComponent();
        _pages = [.. Sections.Children.OfType<StackPanel>().Where(static section => section.Tag is string)
            .Select(section => new SettingsPage((string)section.Tag!, TitleOf(section), "DeckHost", create: null, () => WordsOf(section)))];
        Filter();
        Show(_pages[0]);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is AppSettingsViewModel { LocalApi: { } api })
            {
                api.CopyRequested += text => _ = Copy(text);
            }
        };
    }

    /// <summary>The list of devices changed while the page is open. The page that is shown stays, unless its device is gone.</summary>
    public void ReplaceDevices(IReadOnlyList<SettingsPage> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var shown = CurrentKey;
        _pages.RemoveAll(static page => page.Key == SettingsPage.Devices || page.Key.StartsWith(SettingsPage.Device(string.Empty), StringComparison.Ordinal));
        _pages.InsertRange(0, devices);
        if (_pages.Find(page => page.Key == shown) is { } same)
        {
            // Its view stays: only the entry is new.
            _current = same;
            same.IsCurrent = true;
        }
        else
        {
            Show(_pages[0]);
        }

        Filter();
    }

    /// <summary>What is shown now.</summary>
    public string CurrentKey => _current?.Key ?? string.Empty;

    /// <summary>The entries of the list that the search leaves.</summary>
    public IReadOnlyList<SettingsPage> ShownPages => PageList.ItemsSource as IReadOnlyList<SettingsPage> ?? [];

    /// <summary>Shows a section or page by its key; nothing changes when there is none (a device that was unplugged and removed).</summary>
    public void Show(string key)
    {
        if (_pages.Find(page => page.Key == key) is { } found)
        {
            SearchBox.Text = string.Empty;
            Show(found);
        }
    }

    private void Show(SettingsPage page)
    {
        if (page == _current)
        {
            return;
        }

        _current = page;
        foreach (var other in _pages)
        {
            other.IsCurrent = other == page;
        }

        foreach (var section in Sections.Children.OfType<StackPanel>().Where(static section => section.Tag is string))
        {
            section.IsVisible = (string)section.Tag! == page.Key;
        }

        SectionScroll.IsVisible = page.IsSection;
        SectionScroll.Offset = default;

        // Made each time: these views let go of what they follow when they are taken out.
        PageHost.Content = page.Create();
        PageHost.IsVisible = !page.IsSection;
    }

    private void Page_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SettingsPage page })
        {
            Show(page);
        }
    }

    private void Search_OnTextChanged(object? sender, TextChangedEventArgs e) => Filter();

    private void Filter()
    {
        var words = SearchBox.Text?.Trim() ?? string.Empty;
        var shown = _pages.Where(page => words.Length == 0 || page.Has(words)).ToList();
        for (var index = 0; index < shown.Count; index++)
        {
            shown[index].StartsGroup = index == 0 || shown[index - 1].Group != shown[index].Group;
        }

        PageList.ItemsSource = shown;
        NothingFound.IsVisible = shown.Count == 0;
        if (words.Length > 0 && shown.Count > 0 && !shown.Contains(_current!))
        {
            Show(shown[0]);
        }
    }

    private static string TitleOf(StackPanel section) => section.Children.OfType<TextBlock>().First().Text ?? string.Empty;

    /// <summary>Every text in a section, for the search.</summary>
    private static string WordsOf(Control section) => string.Join('\n', section.GetLogicalDescendants().Select(static item => item switch
    {
        TextBlock text => text.Text,
        TextBox box => box.PlaceholderText,
        ContentControl { Content: string content } => content,
        _ => null,
    }).Where(static text => !string.IsNullOrWhiteSpace(text)));

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as AppSettingsViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private async System.Threading.Tasks.Task Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private async void BrowseLockBackground_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AppSettingsViewModel vm)
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select the lock background"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            vm.LockBackgroundImage = path;
        }
    }

    private void OpenSupport_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow main)
        {
            main.OpenSupport();
        }
        else
        {
            Pages.Open(this, T("Help and support"), new SupportView { DataContext = new ViewModels.SupportViewModel() });
        }
    }
}
