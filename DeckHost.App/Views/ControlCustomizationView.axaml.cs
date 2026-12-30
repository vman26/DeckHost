using System;
using System.IO;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DeckHost.App.Platform;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

public partial class ControlCustomizationView : UserControl
{
    private HotkeySettingField? _recordingField;
    private bool _showsLooks;

    public ControlCustomizationView()
    {
        InitializeComponent();

        // Tunnel so Tab, Enter or Esc reach the recorder before focus navigation or dialog keys.
        AddHandler(KeyDownEvent, OnRecorderKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnRecorderKeyUp, RoutingStrategies.Tunnel);

        StepsDropZone.AddHandler(DragDrop.DragOverEvent, Steps_OnDragOver);
        StepsDropZone.AddHandler(DragDrop.DragLeaveEvent, Steps_OnDragLeave);
        StepsDropZone.AddHandler(DragDrop.DropEvent, Steps_OnDrop);
    }

    /// <summary>Raised when the user picks the other tab, so the next control opens on it.</summary>
    public event EventHandler? TabChanged;

    /// <summary>"How it looks" is shown instead of "What it does".</summary>
    public bool ShowsLooks
    {
        get => _showsLooks;
        set => (value ? LooksTab : DoesTab).IsChecked = true;
    }

    private void Tab_OnChanged(object? sender, RoutedEventArgs e)
    {
        // Each change comes from both buttons, and once before the page itself is made.
        if (sender is not RadioButton { IsChecked: true } || LooksScroll is null)
        {
            return;
        }

        // The other button is unchecked only after this one was checked.
        _showsLooks = sender == LooksTab;
        LooksScroll.IsVisible = _showsLooks;
        DoesScroll.IsVisible = !_showsLooks;
        TabChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ChooseAction_OnClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.ShowActions();

    private void Wider_OnClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.ToggleWidePanel();

    // ---------------------------------------------------------------- Multi Action steps: drag and drop

    private async void StepHandle_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: MultiActionStepEditorViewModel step } ||
            DataContext is not ControlCustomizationViewModel vm ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormats.Step, vm.Steps.IndexOf(step).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        DragGhost.Show(this, step.Action.Name, step.Action.Action);
        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        finally
        {
            DragGhost.Hide(this);
            vm.DropIndex = null;
        }
    }

    private void Steps_OnDragOver(object? sender, DragEventArgs e)
    {
        if (DataContext is not ControlCustomizationViewModel vm)
        {
            return;
        }

        var isStep = e.DataTransfer.TryGetValue(DragFormats.Step) is not null;
        var action = e.DataTransfer.TryGetValue(DragFormats.Action);
        if (!isStep && (action is null || e.DataTransfer.TryGetValue(DragFormats.Control) is not null || !vm.CanInsertStep(action)))
        {
            return; // Not for the steps: the main window decides.
        }

        e.Handled = true;
        e.DragEffects = isStep ? DragDropEffects.Move : DragDropEffects.Copy;
        vm.DropIndex = DropIndexAt(e);
        DragGhost.Move(this, e);
    }

    private void Steps_OnDragLeave(object? sender, DragEventArgs e)
    {
        if (DataContext is ControlCustomizationViewModel vm)
        {
            vm.DropIndex = null;
        }
    }

    private void Steps_OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not ControlCustomizationViewModel vm)
        {
            return;
        }

        var index = DropIndexAt(e);
        vm.DropIndex = null;
        if (e.DataTransfer.TryGetValue(DragFormats.Step) is { } from &&
            int.TryParse(from, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var fromIndex))
        {
            e.Handled = true;
            vm.MoveStepTo(fromIndex, index);
        }
        else if (e.DataTransfer.TryGetValue(DragFormats.Control) is null &&
                 e.DataTransfer.TryGetValue(DragFormats.Action) is { } action && vm.CanInsertStep(action))
        {
            e.Handled = true;
            vm.InsertStep(action, index);
        }
    }

    /// <summary>The step the pointer is above (by the middle of each step), or the end.</summary>
    private int DropIndexAt(DragEventArgs e)
    {
        var count = StepsList.ItemCount;
        for (var index = 0; index < count; index++)
        {
            if (StepsList.ContainerFromIndex(index) is { } container &&
                e.GetPosition(container).Y < container.Bounds.Height / 2)
            {
                return index;
            }
        }

        return count;
    }

    private void HotkeyRecord_OnIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: HotkeySettingField field } button)
        {
            return;
        }

        if (button.IsChecked == true)
        {
            if (_recordingField is not null && !ReferenceEquals(_recordingField, field))
            {
                _recordingField.IsRecording = false;
            }

            _recordingField = field;
            button.Focus();
        }
        else if (ReferenceEquals(_recordingField, field))
        {
            _recordingField = null;
        }
    }

    private void OnRecorderKeyDown(object? sender, KeyEventArgs e)
    {
        if (_recordingField is not { } field)
        {
            return;
        }

        e.Handled = true;

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            StopRecording();
            return;
        }

        if (HotkeyRecorder.IsModifier(e.Key))
        {
            field.RecordingPreview = HotkeyRecorder.ModifierPrefix(e.KeyModifiers) + "…";
            return;
        }

        // Windows sends Print Screen only on key-up; that is handled there.
        if (e.Key == Key.PrintScreen)
        {
            return;
        }

        Complete(field, e.Key, e.KeyModifiers);
    }

    private void OnRecorderKeyUp(object? sender, KeyEventArgs e)
    {
        if (_recordingField is not { } field)
        {
            return;
        }

        e.Handled = true;
        if (e.Key == Key.PrintScreen)
        {
            Complete(field, e.Key, e.KeyModifiers);
        }
        else if (HotkeyRecorder.IsModifier(e.Key))
        {
            var prefix = HotkeyRecorder.ModifierPrefix(e.KeyModifiers);
            field.RecordingPreview = prefix.Length == 0 ? string.Empty : prefix + "…";
        }
    }

    private void Complete(HotkeySettingField field, Key key, KeyModifiers modifiers)
    {
        if (HotkeyRecorder.Describe(key, modifiers) is { } hotkey)
        {
            field.Value = hotkey;
            StopRecording();
        }
        else
        {
            field.RecordingPreview = T($"{key} can't be used; try another key.");
        }
    }

    private void StopRecording()
    {
        if (_recordingField is { } field)
        {
            _recordingField = null;
            field.IsRecording = false;
        }
    }

    private async void ChooseIcon_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ControlCustomizationViewModel viewModel ||
            CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService(typeof(DeckHost.Core.Icons.IconLibrary)) is not DeckHost.Core.Icons.IconLibrary library)
        {
            return;
        }

        var iconify = CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService(typeof(DeckHost.Core.Icons.IconifyClient)) as DeckHost.Core.Icons.IconifyClient;
        var picker = new IconPickerWindow { DataContext = new IconPickerViewModel(library, iconify) };
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        if (await picker.ShowDialog<IconChoice?>(owner) is { } choice)
        {
            if (choice.AsPicture)
            {
                viewModel.ImagePath = choice.Path;
            }
            else
            {
                viewModel.IconPath = choice.Path;
            }
        }
    }

    private async void BrowseImage_OnClick(object? sender, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Select control image"),
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });

        if (DataContext is ControlCustomizationViewModel vm && files.Count > 0)
        {
            vm.ImagePath = files[0].TryGetLocalPath() ?? files[0].Name;
        }
    }

    private async void BrowseSettingFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: FilePathSettingField field })
        {
            return;
        }

        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T($"Select {InSentence(field.Label)}"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(T("Programs and shortcuts")) { Patterns = ["*.exe", "*.lnk", "*.bat", "*.cmd", "*.ps1", "*.url"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            field.Value = path;
        }
    }

    private void FontBox_OnGotFocus(object? sender, RoutedEventArgs e) => FontBox.IsDropDownOpen = true;

    /// <summary>Opens the whole font list (scroll), while typing in the box still filters it.</summary>
    private void FontList_OnClick(object? sender, RoutedEventArgs e)
    {
        if (FontBox.IsDropDownOpen)
        {
            FontBox.IsDropDownOpen = false;
            return;
        }

        FontBox.Focus();
        FontBox.IsDropDownOpen = true;
    }

}
