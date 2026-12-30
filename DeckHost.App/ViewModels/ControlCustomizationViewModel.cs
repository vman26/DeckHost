using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Everything the Customize window edits for one control: its text and image, the bound
/// action's settings, Multi Action steps (each with their own settings) and the LED. It never
/// changes the profile itself; <see cref="BuildBinding"/> produces the new binding.
/// </summary>
public partial class ControlCustomizationViewModel : ViewModelBase
{
    private readonly ControlBinding? _original;
    private readonly ActionItemViewModel? _primaryAction;
    private readonly ActionItemViewModel? _displayContentAction;
    private string _displayText;
    private string _imagePath;
    private string _iconPath;
    private string _backgroundColor;
    private string _backgroundMode;
    private string _tileFrom;
    private string _tileTo;
    private double _tileCorner;
    private bool _lightEnabled;
    private string _activeColor;
    private string _activeDurationText;
    private bool _pulseOnActive;

    /// <summary>The inputs this control has (used to offer only the triggers it can produce).</summary>
    public DeckHost.Contracts.Enums.InputCapabilities ControlInputs { get; }

    public ControlCustomizationViewModel(
        ControlItemViewModel control,
        ControlBindingViewModel? binding,
        IEnumerable<ActionItemViewModel> availableActions,
        ActionItemViewModel? displayContentAction,
        string? linkedDisplayName = null)
    {
        LinkedDisplayName = control.Control.HasLinkedDisplay ? linkedDisplayName ?? control.Control.DisplayControlId : null;
        _showOnLinkedDisplay = binding?.Model.Appearance.ShowOnLinkedDisplay ?? true;
        ControlId = control.Id;
        ControlInputs = control.Control.Inputs;
        DisplayName = control.DisplayName;
        ControlType = control.TypeLabel;
        SupportsAppearance = control.SupportsAppearance;
        SupportsLight = control.SupportsLight;

        _original = binding?.Model;
        _primaryAction = binding?.PrimaryAction;
        PlacementWarning = _primaryAction?.AdviceFor(control.Control);
        _displayContentAction = displayContentAction;
        _displayText = binding?.AppearanceText ?? string.Empty;
        _imagePath = binding?.AppearanceImagePath ?? string.Empty;
        _iconPath = binding?.Model.Appearance.IconPath ?? string.Empty;
        _backgroundColor = binding?.Model.Appearance.BackgroundColor ?? string.Empty;
        var tile = binding?.Model.Appearance.Tile;
        _tileFrom = tile?.From ?? string.Empty;
        _tileTo = tile?.To ?? string.Empty;
        _tileCorner = tile?.CornerPercent ?? TileStyle.DefaultCornerPercent;
        var offersTile = CanHaveTile(control.Control, _primaryAction);
        BackgroundModes = AllBackgroundModes(offersTile);
        _imageFit = binding?.Model.Appearance.ImageFit ?? ImageFits.Auto;
        _backgroundMode = !string.IsNullOrWhiteSpace(_backgroundColor) ? BackgroundModeColor
            : binding?.Model.Appearance.ShowTile == true && offersTile ? BackgroundModeTile
            : BackgroundModeTransparent;

        var style = binding?.Model.Appearance.TextStyle;
        _textColor = style?.Color ?? string.Empty;
        _fontFamily = style?.FontFamily ?? string.Empty;
        _fontSizeText = style?.Size?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _bold = style?.Bold ?? false;
        _italic = style?.Italic ?? false;
        _wrap = style?.Wrap ?? true;
        _horizontal = style?.Horizontal?.ToString() ?? AutomaticAlignment;
        _vertical = style?.Vertical?.ToString() ?? AutomaticAlignment;

        LoadList(binding, control.Control, availableActions);
        if (!IsList && binding is not null && binding.PrimaryAction.HasSettings)
        {
            _ownSettings = new SettingsEditorViewModel(binding.PrimaryAction.SettingDefinitions, binding.Settings, ControlInputs);
            _ownSettings.Changed += (_, _) => RaiseChanged();
        }

        var feedback = binding?.LightFeedback;
        _lightEnabled = feedback is not null;
        feedback ??= new RgbFeedback();
        _activeColor = "#" + feedback.ActiveColor.TrimStart('#');
        _activeDurationText = feedback.ActiveDuration.ToString(CultureInfo.InvariantCulture);
        _pulseOnActive = feedback.PulseOnActive;
        IdleLight = new LightStyleEditorViewModel(feedback.IdleStyle);
        IdleLight.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(LightError));
            OnPropertyChanged(nameof(HasLightError));
            RaiseChanged();
        };
    }

    /// <summary>The control's light while idle: effect, colors, custom steps.</summary>
    public LightStyleEditorViewModel IdleLight { get; }

    /// <summary>Raised on every edit, for the live preview on the device.</summary>
    public event EventHandler? Changed;

    public string ControlId { get; }

    /// <summary>Which control this is, and the knob or screen that belongs to it (null outside the main window).</summary>
    public ControlPlaceViewModel? Place { get; init; }

    public string DisplayName { get; }

    public string ControlType { get; }

    public ControlBinding? OriginalBinding => _original;

    // ---------------------------------------------------------------- action

    public bool HasAction => _primaryAction is not null && !_primaryAction.IsDisplayContentAction;

    public string ActionName => _primaryAction?.Name ?? string.Empty;

    public string ActionPluginName => _primaryAction?.PluginName ?? string.Empty;

    /// <summary>What the action can't do on this control because it was made for another kind (a dial action on a key); null when it all works.</summary>
    public string? PlacementWarning { get; }

    public bool HasPlacementWarning => PlacementWarning is not null;

    public string ActionDescription => _primaryAction?.Description ?? string.Empty;

    public bool HasActionDescription => HasAction && !string.IsNullOrWhiteSpace(_primaryAction?.Description);

    private readonly SettingsEditorViewModel? _ownSettings;

    /// <summary>The settings of the one action the control has; null when it has steps.</summary>
    public SettingsEditorViewModel? ActionSettings => IsList ? IsOneAction ? Steps[0].Settings : null : _ownSettings;

    /// <summary>Whether the action has its own settings page (Stream Deck property inspector).</summary>
    public bool HasSettingsPage => IsList ? IsOneAction && Steps[0].HasSettingsPage : HasAction && _primaryAction?.Action.HasSettingsPage == true;

    private Uri? _settingsPageUri;

    /// <summary>The plugin's settings page, shown in the built-in browser next to the editor.</summary>
    public Uri? SettingsPageUri
    {
        get => _settingsPageUri;
        set
        {
            if (SetProperty(ref _settingsPageUri, value))
            {
                OnPropertyChanged(nameof(ShowSettingsPage));
            }
        }
    }

    public bool ShowSettingsPage => SettingsPageUri is not null;

    private MultiActionStepEditorViewModel? _settingsPageStep;

    /// <summary>A step's <b>Plugin settings</b> was clicked: the page for it is loaded and shown with <see cref="ShowStepSettingsPage"/>.</summary>
    public event EventHandler<MultiActionStepEditorViewModel>? StepSettingsPageRequested;

    /// <summary>Above the settings page: which step it belongs to.</summary>
    public string SettingsPageTitle => _settingsPageStep is { } step && !IsOneAction ? T($"Plugin settings of {step.Name}") : T("Plugin settings");

    /// <summary>The plugin whose settings page it is.</summary>
    public string SettingsPagePlugin => (_settingsPageStep?.Action ?? (IsOneAction ? Steps[0].Action : _primaryAction))?.PluginName ?? string.Empty;

    /// <summary>Shows a step's settings page; null closes it.</summary>
    public void ShowStepSettingsPage(MultiActionStepEditorViewModel? step, Uri? uri)
    {
        // The step may be gone by the time its page is there.
        _settingsPageStep = step is not null && uri is not null && Steps.Contains(step) ? step : null;
        SettingsPageUri = _settingsPageStep is null ? null : uri;
        OnPropertyChanged(nameof(SettingsPageTitle));
        OnPropertyChanged(nameof(SettingsPagePlugin));
        foreach (var item in Steps)
        {
            item.IsSettingsPageOpen = ReferenceEquals(item, _settingsPageStep);
        }
    }

    internal void ToggleStepSettingsPage(MultiActionStepEditorViewModel step)
    {
        if (step.IsSettingsPageOpen)
        {
            ShowStepSettingsPage(null, null);
        }
        else
        {
            StepSettingsPageRequested?.Invoke(this, step);
        }
    }

    [RelayCommand]
    private void OpenSettingsPageInBrowser()
    {
        if (SettingsPageUri is { } uri)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    [RelayCommand]
    private void ClearImage() => ImagePath = string.Empty;

    [RelayCommand]
    private void ClearIcon() => IconPath = string.Empty;

    // ---------------------------------------------------------------- text style

    public const string AutomaticAlignment = "Automatic";

    private string _textColor;
    private string _fontFamily;
    private string _fontSizeText;
    private bool _bold;
    private bool _italic;
    private bool _wrap;
    private string _horizontal;
    private string _vertical;

    public IReadOnlyList<string> HorizontalOptions { get; } = [AutomaticAlignment, nameof(TextHorizontalAlignment.Left), nameof(TextHorizontalAlignment.Center), nameof(TextHorizontalAlignment.Right)];

    public IReadOnlyList<string> VerticalOptions { get; } = [AutomaticAlignment, nameof(TextVerticalAlignment.Top), nameof(TextVerticalAlignment.Middle), nameof(TextVerticalAlignment.Bottom)];

    /// <summary>Installed font families (empty = the default font).</summary>
    internal static readonly Lazy<IReadOnlyList<string>> Fonts = new(LoadFontFamilies);

    /// <summary>The installed fonts (read once; the editor is created for every selected control).</summary>
    public IReadOnlyList<string> FontFamilies => Fonts.Value;

    public string TextColor
    {
        get => _textColor;
        set => SetStyle(ref _textColor, value ?? string.Empty);
    }

    public string FontFamily
    {
        get => _fontFamily;
        set => SetStyle(ref _fontFamily, value ?? string.Empty);
    }

    public string FontSizeText
    {
        get => _fontSizeText;
        set => SetStyle(ref _fontSizeText, value ?? string.Empty);
    }

    public bool Bold
    {
        get => _bold;
        set => SetStyle(ref _bold, value);
    }

    public bool Italic
    {
        get => _italic;
        set => SetStyle(ref _italic, value);
    }

    public bool Wrap
    {
        get => _wrap;
        set => SetStyle(ref _wrap, value);
    }

    public string Horizontal
    {
        get => _horizontal;
        set => SetStyle(ref _horizontal, value ?? AutomaticAlignment);
    }

    public string Vertical
    {
        get => _vertical;
        set => SetStyle(ref _vertical, value ?? AutomaticAlignment);
    }

    private void SetStyle<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName))
        {
            RaiseChanged();
        }
    }

    private TextStyle? BuildTextStyle()
    {
        var color = IsHexColor(TextColor) ? "#" + NormalizeColor(TextColor) : null;
        float? size = float.TryParse(FontSizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 6 and <= 200 ? parsed : null;
        TextHorizontalAlignment? horizontal = Enum.TryParse<TextHorizontalAlignment>(Horizontal, out var h) ? h : null;
        TextVerticalAlignment? vertical = Enum.TryParse<TextVerticalAlignment>(Vertical, out var v) ? v : null;
        var family = string.IsNullOrWhiteSpace(FontFamily) ? null : FontFamily.Trim();

        var style = new TextStyle(color, family, size, Bold, Italic, horizontal, vertical, Wrap);
        return style == new TextStyle() ? null : style;
    }

    private static IReadOnlyList<string> LoadFontFamilies()
    {
        try
        {
            return [.. SkiaSharp.SKFontManager.Default.FontFamilies.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException)
        {
            return [];
        }
    }

    public bool HasActionSettings => ActionSettings?.HasFields == true;

    /// <summary>Put the control back as it was when the editor opened.</summary>
    public event EventHandler? RevertRequested;

    /// <summary>Remove the control's binding.</summary>
    public event EventHandler? RemoveRequested;

    public bool HasAssignment => _original is not null;

    /// <summary>The folder a Folder key opens (null for other actions).</summary>
    public string? FolderId =>
        _original?.Action.ActionId == SystemPlugins.FolderAction.ActionId &&
        _original.Action.EffectiveSettings.TryGetValue(SystemPlugins.FolderAction.FolderIdKey, out var id) ? id : null;

    public bool IsFolder => FolderId is not null;

    /// <summary>What its keys show and which apps are hidden is set for all of them, in Settings.</summary>
    public bool IsSoundApp => IsAlone && Steps[0].Action.Id == SystemPlugins.AppVolumeAction.ActionId;

    /// <summary>Show the folder in the editor (its keys can then be set up).</summary>
    public event EventHandler<string>? OpenFolderRequested;

    /// <summary>A visual workflow: its editor opens as a page.</summary>
    public bool IsWorkflow => _original?.ActionKind == ProfileActionKind.Workflow && !IsList;

    /// <summary>Steps or a plain action that can become a workflow doing the same (every action that can be a workflow node).</summary>
    public bool CanConvertToWorkflow => IsList && !IsAlone;

    /// <summary>The workflow in a line: what starts it and how many nodes it has.</summary>
    public string WorkflowSummary
    {
        get
        {
            if (_original?.Workflow is not { } workflow)
            {
                return string.Empty;
            }

            var triggers = DeckHost.Core.Workflows.WorkflowEngine.TriggersOf(workflow).Select(static trigger => InSentence(T(WorkflowTriggers.Describe(trigger)))).ToList();
            var actions = workflow.Nodes.Where(static node => node.Kind == WorkflowNodeKinds.Action)
                .Select(static node => T(node.Action?.ActionName)).OfType<string>().Distinct().ToList();
            return (string.IsNullOrWhiteSpace(workflow.Name) ? string.Empty : $"{workflow.Name}. ") +
                   (triggers.Count == 0 ? T("Nothing starts it yet.") : T($"Starts when {string.Join(" / ", triggers)}.")) +
                   (actions.Count == 0 ? T(" No actions yet.") : T($" Runs {string.Join(", ", actions.Take(6))}{(actions.Count > 6 ? ", …" : string.Empty)}.")) +
                   Plural(workflow.Nodes.Count, $" {workflow.Nodes.Count} node.", $" {workflow.Nodes.Count} nodes.");
        }
    }

    public event EventHandler? OpenWorkflowRequested;

    public event EventHandler? ConvertToWorkflowRequested;

    [RelayCommand]
    private void OpenWorkflow() => OpenWorkflowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ConvertToWorkflow() => ConvertToWorkflowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenFolder()
    {
        if (FolderId is { } id)
        {
            OpenFolderRequested?.Invoke(this, id);
        }
    }

    [RelayCommand]
    private void Revert() => RevertRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Remove() => RemoveRequested?.Invoke(this, EventArgs.Empty);

    // ---------------------------------------------------------------- appearance

    private bool _showOnLinkedDisplay;

    public bool SupportsAppearance { get; }

    /// <summary>Name of the display this control borrows (the touch zone above a knob); null when it has its own or none.</summary>
    public string? LinkedDisplayName { get; }

    public bool HasLinkedDisplay => LinkedDisplayName is not null;

    public string ShowOnLinkedDisplayLabel => T($"Show this on {LinkedDisplayName}");

    public string LinkedDisplayHint =>
        T($"It fills {LinkedDisplayName} while that has no action of its own, and tapping it then works like pressing this control. " +
        $"When {LinkedDisplayName} has its own action, this one gets a strip along the edge.");

    /// <summary>Whether the control's action is drawn on the display it borrows.</summary>
    public bool ShowOnLinkedDisplay
    {
        get => _showOnLinkedDisplay;
        set
        {
            if (SetProperty(ref _showOnLinkedDisplay, value))
            {
                RaiseChanged();
            }
        }
    }

    public string DisplayText
    {
        get => _displayText;
        set
        {
            if (SetProperty(ref _displayText, value))
            {
                RaiseChanged();
            }
        }
    }

    /// <summary>
    /// Background (#RRGGBB, or #AARRGGBB below full opacity) under the image and text, in place of
    /// the action's tile; empty for the action's own look. Transparent shows the profile background.
    /// </summary>
    public string BackgroundColor
    {
        get => _backgroundColor;
        set
        {
            if (SetProperty(ref _backgroundColor, value))
            {
                OnPropertyChanged(nameof(BackgroundColorError));
                OnPropertyChanged(nameof(HasBackgroundColorError));
                RaiseChanged();
            }
        }
    }

    public const string BackgroundModeTransparent = "transparent";
    public const string BackgroundModeTile = "tile";
    public const string BackgroundModeColor = "color";

    /// <summary>The control's background: transparent (the default; the profile background shows), a colored tile where it can have one, or a color.</summary>
    public IReadOnlyList<ActionSettingOption> BackgroundModes { get; }

    internal static IReadOnlyList<ActionSettingOption> AllBackgroundModes(bool withTile) =>
    [
        new(BackgroundModeTransparent, T("Transparent (profile background)")),
        .. withTile ? [new ActionSettingOption(BackgroundModeTile, T("Colored tile"))] : Array.Empty<ActionSettingOption>(),
        new(BackgroundModeColor, T("A color of my own")),
    ];

    /// <summary>A tile is for keys: touch zones and what a knob shows stay one surface, and a plugin's action draws its own key.</summary>
    internal static bool CanHaveTile(PhysicalControl control, ActionItemViewModel? action) =>
        action?.HasTile == true && !control.HasLinkedDisplay && control.RenderWidth <= control.RenderHeight * 1.3;

    public ActionSettingOption SelectedBackgroundMode
    {
        get => BackgroundModes.First(mode => mode.Value == _backgroundMode);
        set
        {
            if (value is null || value.Value == _backgroundMode)
            {
                return;
            }

            _backgroundMode = value.Value;
            if (_backgroundMode == BackgroundModeColor)
            {
                if (string.IsNullOrWhiteSpace(BackgroundColor))
                {
                    BackgroundColor = "#1E293B";
                }
            }
            else
            {
                BackgroundColor = string.Empty;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowBackgroundColor));
            OnPropertyChanged(nameof(ShowTileSettings));
            RaiseChanged();
        }
    }

    public bool ShowBackgroundColor => _backgroundMode == BackgroundModeColor;

    private string _imageFit;

    /// <summary>How pictures (the image below and the action's own, e.g. a plugin made for another device) fit the control.</summary>
    public IReadOnlyList<ActionSettingOption> ImageFitOptions { get; } =
    [
        new(ImageFits.Auto, T("Automatic (fill, or whole when the shape differs)")),
        new(ImageFits.Fill, T("Fill the control (crop the edges)")),
        new(ImageFits.Fit, T("Show the whole picture")),
        new(ImageFits.Stretch, T("Stretch to the control's shape")),
    ];

    public ActionSettingOption SelectedImageFit
    {
        get => ImageFitOptions.FirstOrDefault(option => option.Value == _imageFit) ?? ImageFitOptions[0];
        set
        {
            if (value is null || value.Value == _imageFit)
            {
                return;
            }

            _imageFit = value.Value;
            OnPropertyChanged();
            RaiseChanged();
        }
    }

    public bool ShowTileSettings => _backgroundMode == BackgroundModeTile;

    /// <summary>The tile's (first) color; empty for the action's own colors.</summary>
    public string TileFrom
    {
        get => _tileFrom;
        set
        {
            if (SetProperty(ref _tileFrom, value ?? string.Empty))
            {
                RaiseChanged();
            }
        }
    }

    /// <summary>The tile's second color (a gradient to it); empty for one color (or the action's gradient).</summary>
    public string TileTo
    {
        get => _tileTo;
        set
        {
            if (SetProperty(ref _tileTo, value ?? string.Empty))
            {
                RaiseChanged();
            }
        }
    }

    /// <summary>Corner rounding in percent of the key's width: 0 square, 50 round.</summary>
    public double TileCorner
    {
        get => _tileCorner;
        set
        {
            var snapped = Math.Round(Math.Clamp(value, 0, 50));
            if (SetProperty(ref _tileCorner, snapped))
            {
                OnPropertyChanged(nameof(TileCornerText));
                RaiseChanged();
            }
        }
    }

    public string TileCornerText => _tileCorner switch
    {
        0 => T("Square"),
        >= 50 => T("Round"),
        _ => $"{_tileCorner:0} %",
    };

    [RelayCommand]
    private void ResetTile()
    {
        TileFrom = string.Empty;
        TileTo = string.Empty;
        TileCorner = TileStyle.DefaultCornerPercent;
    }

    public string? BackgroundColorError =>
        string.IsNullOrWhiteSpace(BackgroundColor) || IsHexColor(BackgroundColor, allowAlpha: true) ? null : T("Use #RRGGBB (or #AARRGGBB with opacity), for example #1D4ED8.");

    public bool HasBackgroundColorError => BackgroundColorError is not null;

    public string ImagePath
    {
        get => _imagePath;
        set
        {
            if (SetProperty(ref _imagePath, value))
            {
                RaiseChanged();
            }
        }
    }

    /// <summary>An icon from the icon library on the action's tile, in place of its own icon; empty for the action's own.</summary>
    public string IconPath
    {
        get => _iconPath;
        set
        {
            if (SetProperty(ref _iconPath, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasIcon));
                OnPropertyChanged(nameof(IconName));
                RaiseChanged();
            }
        }
    }

    public bool HasIcon => !string.IsNullOrWhiteSpace(IconPath);

    /// <summary>The icon's file name, shown next to the Choose button.</summary>
    public string IconName => HasIcon ? System.IO.Path.GetFileNameWithoutExtension(IconPath) : T("The action's own icon");

        // ---------------------------------------------------------------- light

    public bool SupportsLight { get; }

    public bool ShowLightEditor => SupportsLight && (HasAction || IsList);

    public bool ShowLightNeedsAction => SupportsLight && !ShowLightEditor;

    public bool LightEnabled
    {
        get => _lightEnabled;
        set
        {
            if (SetProperty(ref _lightEnabled, value))
            {
                RaiseChanged();
            }
        }
    }

    public string ActiveColor
    {
        get => _activeColor;
        set => SetLightField(ref _activeColor, value);
    }

    public string IdleColor
    {
        get => IdleLight.Color;
        set => IdleLight.Color = value;
    }

    public string ActiveDurationText
    {
        get => _activeDurationText;
        set => SetLightField(ref _activeDurationText, value);
    }

    /// <summary>The idle effects for this control's own light.</summary>
    public IReadOnlyList<ActionSettingOption> IdleEffects => IdleLight.Effects;

    public ActionSettingOption SelectedIdleEffect
    {
        get => IdleLight.SelectedEffect;
        set => IdleLight.SelectedEffect = value;
    }

    /// <summary>Seconds per cycle of the idle effect.</summary>
    public double EffectPeriod
    {
        get => IdleLight.PeriodSeconds;
        set => IdleLight.PeriodSeconds = value;
    }

    public bool PulseOnActive
    {
        get => _pulseOnActive;
        set
        {
            if (SetProperty(ref _pulseOnActive, value))
            {
                RaiseChanged();
            }
        }
    }

    public string? LightError =>
        !IsHexColor(ActiveColor) || (IdleLight.ShowColor && !IsHexColor(IdleColor)) ? T("Colors must look like #RRGGBB, for example #00FF00.")
        : !TryParseDuration(out _) ? T("Duration must be a whole number of milliseconds from 0 to 10000.")
        : null;

    public bool HasLightError => LightError is not null;

    /// <summary>Nothing runs when it's used (a text or picture alone counts as nothing).</summary>
    public bool IsEmpty => !HasAction && !IsList;

    /// <summary>Neither a display nor a light: there is nothing under "How it looks".</summary>
    public bool HasNoLooks => !SupportsAppearance && !SupportsLight;

    // ---------------------------------------------------------------- result

    /// <summary>
    /// The binding as currently edited, or null when the control ends up with nothing on it.
    /// Fields with invalid input keep their previous value.
    /// </summary>
    public ControlBinding? BuildBinding()
    {
        var text = SupportsAppearance && !string.IsNullOrWhiteSpace(DisplayText) ? DisplayText : null;
        var image = SupportsAppearance && !string.IsNullOrWhiteSpace(ImagePath) ? ImagePath.Trim() : null;
        var light = BuildLight();
        var background = SupportsAppearance && IsHexColor(BackgroundColor, allowAlpha: true) ? "#" + NormalizeColor(BackgroundColor) : null;
        var icon = SupportsAppearance && !string.IsNullOrWhiteSpace(IconPath) ? IconPath.Trim() : null;
        var appearance = new ControlAppearance(text, image, light, background, SupportsAppearance ? BuildTextStyle() : null)
        {
            ShowOnLinkedDisplay = ShowOnLinkedDisplay,
            IconPath = icon,
            ShowTile = SupportsAppearance && _backgroundMode == BackgroundModeTile,
            Tile = SupportsAppearance && _backgroundMode == BackgroundModeTile ? BuildTileStyle() : null,
            ImageFit = SupportsAppearance && _imageFit != ImageFits.Auto ? _imageFit : null,
        };

        if (_original is null || _primaryAction is null)
        {
            // An empty control that only shows text, an image or an icon.
            return (text is null && image is null && background is null && icon is null) || _displayContentAction is null
                ? null
                : new ControlBinding(ControlId, ProfileActionKind.Single, _displayContentAction.ToActionReference(), appearance, []);
        }

        if (_primaryAction.IsDisplayContentAction && text is null && image is null && background is null && icon is null)
        {
            return null;
        }

        if (IsList)
        {
            return BuildListBinding(_original, appearance);
        }

        var action = _ownSettings is null
            ? _original.Action
            : _primaryAction.ToActionReference(_ownSettings.ToSettings());
        return _original with { Action = action, Appearance = appearance };
    }

    /// <summary>The tile's look; null when nothing differs from the action's own.</summary>
    private TileStyle? BuildTileStyle()
    {
        var from = IsHexColor(TileFrom, allowAlpha: true) ? "#" + NormalizeColor(TileFrom) : null;
        var to = IsHexColor(TileTo, allowAlpha: true) ? "#" + NormalizeColor(TileTo) : null;
        double? corner = Math.Abs(TileCorner - TileStyle.DefaultCornerPercent) < 0.5 ? null : TileCorner;
        return from is null && to is null && corner is null ? null : new TileStyle(from, to, corner);
    }

    private RgbFeedback? BuildLight()
    {
        if (!SupportsLight)
        {
            return null;
        }

        if (HasLightError)
        {
            return _original?.Appearance.RgbFeedback;
        }

        if (!LightEnabled || !TryParseDuration(out var duration))
        {
            return null;
        }

        // The simple fields stay filled, for older DeckHost versions; IdleLight carries everything.
        var idle = IdleLight.ToStyle() ?? new LightStyle(Effect: LightEffects.Off);
        var simple = idle.Colors is null && idle.Steps is null && idle.Spread is null;
        return new RgbFeedback(NormalizeColor(ActiveColor), idle.Color, duration, PulseOnActive)
        {
            IdleEffect = idle.Effect == LightEffects.Solid ? null : idle.Effect,
            EffectPeriodSeconds = LightEffects.IsAnimated(idle.Effect) ? idle.PeriodSeconds : null,
            IdleLight = simple ? null : idle,
        };
    }

    private void SetLightField(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName))
        {
            OnPropertyChanged(nameof(LightError));
            OnPropertyChanged(nameof(HasLightError));
            RaiseChanged();
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private bool TryParseDuration(out int duration) =>
        int.TryParse(ActiveDurationText, NumberStyles.None, CultureInfo.InvariantCulture, out duration) && duration <= 10000;

    internal static string NormalizeColor(string value) => value.Trim().TrimStart('#').ToUpperInvariant();

    internal static bool IsHexColor(string value, bool allowAlpha = false) =>
        (allowAlpha ? HexColorWithAlphaRegex() : HexColorRegex()).IsMatch(value.Trim());

    [GeneratedRegex("^#?[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColorRegex();

    [GeneratedRegex("^#?([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex HexColorWithAlphaRegex();
}
