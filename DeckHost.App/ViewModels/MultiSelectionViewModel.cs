using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The editor on the right while several controls are selected: what they have in common of their
/// look (text style, background, picture fit). A field that differs between them says so, and only the
/// field that is changed goes to all of them; the rest of each control stays its own.
/// </summary>
public partial class MultiSelectionViewModel : ViewModelBase
{
    /// <summary>The background a control gets when "A color of my own" is picked.</summary>
    private const string FirstColor = "#1E293B";

    private const int NamesShown = 6;

    private readonly MainViewModel _owner;
    private readonly Dictionary<string, ControlBinding> _styled;

    internal MultiSelectionViewModel(MainViewModel owner, IReadOnlyList<(ControlItemViewModel Control, ControlBinding? Binding)> selection)
    {
        _owner = owner;
        _styled = selection.Where(static item => item.Control.SupportsAppearance && item.Binding is not null)
            .ToDictionary(static item => item.Control.Id, static item => item.Binding!, StringComparer.OrdinalIgnoreCase);

        Title = T($"{selection.Count} controls selected");
        var names = string.Join(", ", selection.Take(NamesShown).Select(static item => item.Control.DisplayName));
        Names = selection.Count > NamesShown ? T($"{names} and {selection.Count - NamesShown} more") : names;
        HasActions = selection.Any(static item => item.Binding is not null);

        var unstyled = selection.Count - _styled.Count;
        StyleHint = _styled.Count == 0 ? T("Put actions on these controls first; then you can style them together here.")
            : unstyled == 0 ? T("What you change here goes to all of them; everything else stays as it is.")
            : T($"What you change here goes to the ones with an action and a display ({_styled.Count}); everything else stays as it is.");

        BackgroundModes = ControlCustomizationViewModel.AllBackgroundModes(
            selection.Any(static item => ControlCustomizationViewModel.CanHaveTile(item.Control.Control, item.Control.AssignedBinding?.PrimaryAction)));

        var looks = _styled.Values.Select(static binding => binding.Appearance).ToList();
        var texts = looks.Select(static look => look.TextStyle ?? new TextStyle()).ToList();
        (_textColor, _textColorDiffers) = Common(texts, static text => text.Color ?? string.Empty, string.Empty);
        (_fontFamily, _fontFamilyDiffers) = Common(texts, static text => text.FontFamily ?? string.Empty, string.Empty);
        (_fontSize, _fontSizeDiffers) = Common(texts, static text => text.Size?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, string.Empty);
        _bold = CommonFlag(texts, static text => text.Bold);
        _italic = CommonFlag(texts, static text => text.Italic);
        _wrap = CommonFlag(texts, static text => text.Wrap);
        _horizontal = Common(texts, static text => text.Horizontal?.ToString() ?? ControlCustomizationViewModel.AutomaticAlignment, null).Value;
        _vertical = Common(texts, static text => text.Vertical?.ToString() ?? ControlCustomizationViewModel.AutomaticAlignment, null).Value;
        _backgroundMode = Common(looks, ModeOf, null).Value;
        (_backgroundColor, _backgroundColorDiffers) = Common(looks, static look => look.BackgroundColor ?? string.Empty, string.Empty);
        (_tileFrom, _tileFromDiffers) = Common(looks, static look => look.Tile?.From ?? string.Empty, string.Empty);
        (_tileTo, _tileToDiffers) = Common(looks, static look => look.Tile?.To ?? string.Empty, string.Empty);
        _tileCorner = Common(looks, static look => (look.Tile?.CornerPercent ?? TileStyle.DefaultCornerPercent).ToString(CultureInfo.InvariantCulture), null).Value is { } corner
            ? double.Parse(corner, CultureInfo.InvariantCulture)
            : TileStyle.DefaultCornerPercent;
        _imageFit = Common(looks, static look => look.ImageFit ?? ImageFits.Auto, null).Value;
    }

    public string Title { get; }

    /// <summary>Which controls, by name (the first few).</summary>
    public string Names { get; }

    public string StyleHint { get; }

    /// <summary>At least one of them does something: Cut, Copy and Delete have something to take.</summary>
    public bool HasActions { get; }

    /// <summary>At least one of them has a look to change.</summary>
    public bool CanStyle => _styled.Count > 0;

    // ---------------------------------------------------------------- what is done with all of them

    [RelayCommand]
    private void Copy() => _owner.CopySelection();

    [RelayCommand]
    private void Cut() => _owner.CutSelection();

    [RelayCommand]
    private void Delete() => _owner.DeleteSelection();

    /// <summary>Text style, background and picture fit back to the actions' own.</summary>
    [RelayCommand]
    private void ResetStyle()
    {
        Apply("reset", static look => look with { TextStyle = null, BackgroundColor = null, ShowTile = false, Tile = null, ImageFit = null });
        (_textColor, _textColorDiffers) = (string.Empty, false);
        (_fontFamily, _fontFamilyDiffers) = (string.Empty, false);
        (_fontSize, _fontSizeDiffers) = (string.Empty, false);
        (_bold, _italic, _wrap) = (false, false, true);
        (_horizontal, _vertical) = (ControlCustomizationViewModel.AutomaticAlignment, ControlCustomizationViewModel.AutomaticAlignment);
        _backgroundMode = ControlCustomizationViewModel.BackgroundModeTransparent;
        (_backgroundColor, _backgroundColorDiffers) = (string.Empty, false);
        ForgetTile();
        _imageFit = ImageFits.Auto;
        OnPropertyChanged(string.Empty);
    }

    // ---------------------------------------------------------------- text style

    private string _textColor;
    private bool _textColorDiffers;
    private string _fontFamily;
    private bool _fontFamilyDiffers;
    private string _fontSize;
    private bool _fontSizeDiffers;
    private bool? _bold;
    private bool? _italic;
    private bool? _wrap;
    private string? _horizontal;
    private string? _vertical;

    /// <summary>What a choice shows while the controls differ.</summary>
    public string DiffersText => T("Different");

    public string TextColorLabel => Label(T("Color"), _textColorDiffers);

    public string TextColor
    {
        get => _textColor;
        set
        {
            var color = value ?? string.Empty;
            if (SetProperty(ref _textColor, color) && TryColor(color, allowAlpha: false, out var parsed))
            {
                _textColorDiffers = false;
                OnPropertyChanged(nameof(TextColorLabel));
                ApplyText(nameof(TextColor), text => text with { Color = parsed });
            }
        }
    }

    public string FontSizeLabel => Label(T("Size (px)"), _fontSizeDiffers);

    public string FontSize
    {
        get => _fontSize;
        set
        {
            var typed = value ?? string.Empty;
            if (!SetProperty(ref _fontSize, typed))
            {
                return;
            }

            float? size = float.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 6 and <= 200 ? parsed : null;
            if (size is null && !string.IsNullOrWhiteSpace(typed))
            {
                // Half typed ("1" of "18"): wait for a size that can be used.
                return;
            }

            _fontSizeDiffers = false;
            OnPropertyChanged(nameof(FontSizeLabel));
            ApplyText(nameof(FontSize), text => text with { Size = size });
        }
    }

    public IReadOnlyList<string> FontFamilies => ControlCustomizationViewModel.Fonts.Value;

    public string FontLabel => Label(T("Font"), _fontFamilyDiffers);

    public string FontFamily
    {
        get => _fontFamily;
        set
        {
            var family = value ?? string.Empty;
            if (!SetProperty(ref _fontFamily, family))
            {
                return;
            }

            // Only a whole name (or none): every letter typed would restyle all of them.
            var known = FontFamilies.FirstOrDefault(name => string.Equals(name, family.Trim(), StringComparison.OrdinalIgnoreCase));
            if (known is not null || string.IsNullOrWhiteSpace(family))
            {
                _fontFamilyDiffers = false;
                OnPropertyChanged(nameof(FontLabel));
                ApplyText(nameof(FontFamily), text => text with { FontFamily = known });
            }
        }
    }

    /// <summary>Null while the controls differ, like <see cref="Italic"/> and <see cref="Wrap"/>.</summary>
    public bool? Bold => _bold;

    public bool? Italic => _italic;

    public bool? Wrap => _wrap;

    /// <summary>A click turns it on for all of them when they differ.</summary>
    [RelayCommand]
    private void ToggleBold()
    {
        _bold = _bold != true;
        OnPropertyChanged(nameof(Bold));
        ApplyText(nameof(Bold), text => text with { Bold = _bold == true });
    }

    [RelayCommand]
    private void ToggleItalic()
    {
        _italic = _italic != true;
        OnPropertyChanged(nameof(Italic));
        ApplyText(nameof(Italic), text => text with { Italic = _italic == true });
    }

    [RelayCommand]
    private void ToggleWrap()
    {
        _wrap = _wrap != true;
        OnPropertyChanged(nameof(Wrap));
        ApplyText(nameof(Wrap), text => text with { Wrap = _wrap == true });
    }

    public IReadOnlyList<string> HorizontalOptions { get; } = [ControlCustomizationViewModel.AutomaticAlignment, .. Enum.GetNames<TextHorizontalAlignment>()];

    public IReadOnlyList<string> VerticalOptions { get; } = [ControlCustomizationViewModel.AutomaticAlignment, .. Enum.GetNames<TextVerticalAlignment>()];

    public string? Horizontal
    {
        get => _horizontal;
        set
        {
            if (value is not null && SetProperty(ref _horizontal, value))
            {
                TextHorizontalAlignment? alignment = Enum.TryParse<TextHorizontalAlignment>(value, out var parsed) ? parsed : null;
                ApplyText(nameof(Horizontal), text => text with { Horizontal = alignment });
            }
        }
    }

    public string? Vertical
    {
        get => _vertical;
        set
        {
            if (value is not null && SetProperty(ref _vertical, value))
            {
                TextVerticalAlignment? alignment = Enum.TryParse<TextVerticalAlignment>(value, out var parsed) ? parsed : null;
                ApplyText(nameof(Vertical), text => text with { Vertical = alignment });
            }
        }
    }

    // ---------------------------------------------------------------- background and pictures

    private string? _backgroundMode;
    private string _backgroundColor;
    private bool _backgroundColorDiffers;
    private string _tileFrom;
    private bool _tileFromDiffers;
    private string _tileTo;
    private bool _tileToDiffers;
    private double _tileCorner;
    private string? _imageFit;

    /// <summary>With the colored tile when one of them can have it.</summary>
    public IReadOnlyList<ActionSettingOption> BackgroundModes { get; }

    /// <summary>Null while the controls differ.</summary>
    public ActionSettingOption? SelectedBackgroundMode
    {
        get => BackgroundModes.FirstOrDefault(mode => mode.Value == _backgroundMode);
        set
        {
            if (value is null || value.Value == _backgroundMode)
            {
                return;
            }

            _backgroundMode = value.Value;
            var isColor = value.Value == ControlCustomizationViewModel.BackgroundModeColor;
            var isTile = value.Value == ControlCustomizationViewModel.BackgroundModeTile;
            (_backgroundColor, _backgroundColorDiffers) = (isColor ? FirstColor : string.Empty, false);
            ForgetTile();
            OnPropertyChanged();
            foreach (var name in new[] { nameof(ShowBackgroundColor), nameof(ShowTileSettings), nameof(BackgroundColor), nameof(BackgroundColorLabel), nameof(TileFrom), nameof(TileFromLabel), nameof(TileTo), nameof(TileToLabel), nameof(TileCorner), nameof(TileCornerText) })
            {
                OnPropertyChanged(name);
            }

            Apply(nameof(SelectedBackgroundMode), look => look with { BackgroundColor = isColor ? FirstColor : null, ShowTile = isTile, Tile = null });
        }
    }

    public bool ShowBackgroundColor => _backgroundMode == ControlCustomizationViewModel.BackgroundModeColor;

    public bool ShowTileSettings => _backgroundMode == ControlCustomizationViewModel.BackgroundModeTile;

    public string BackgroundColorLabel => Label(T("Background color"), _backgroundColorDiffers);

    public string BackgroundColor
    {
        get => _backgroundColor;
        set
        {
            var color = value ?? string.Empty;
            if (SetProperty(ref _backgroundColor, color) && ShowBackgroundColor && TryColor(color, allowAlpha: true, out var parsed))
            {
                _backgroundColorDiffers = false;
                OnPropertyChanged(nameof(BackgroundColorLabel));
                Apply(nameof(BackgroundColor), look => look with { BackgroundColor = parsed ?? FirstColor });
            }
        }
    }

    public string TileFromLabel => Label(T("Color"), _tileFromDiffers);

    public string TileFrom
    {
        get => _tileFrom;
        set
        {
            var color = value ?? string.Empty;
            if (SetProperty(ref _tileFrom, color) && TryColor(color, allowAlpha: true, out var parsed))
            {
                _tileFromDiffers = false;
                OnPropertyChanged(nameof(TileFromLabel));
                ApplyTile(nameof(TileFrom), tile => tile with { From = parsed });
            }
        }
    }

    public string TileToLabel => Label(T("Fades to"), _tileToDiffers);

    public string TileTo
    {
        get => _tileTo;
        set
        {
            var color = value ?? string.Empty;
            if (SetProperty(ref _tileTo, color) && TryColor(color, allowAlpha: true, out var parsed))
            {
                _tileToDiffers = false;
                OnPropertyChanged(nameof(TileToLabel));
                ApplyTile(nameof(TileTo), tile => tile with { To = parsed });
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
            if (Math.Abs(snapped - Math.Round(_tileCorner)) >= 0.5 && SetProperty(ref _tileCorner, snapped))
            {
                OnPropertyChanged(nameof(TileCornerText));
                double? corner = Math.Abs(snapped - TileStyle.DefaultCornerPercent) < 0.5 ? null : snapped;
                ApplyTile(nameof(TileCorner), tile => tile with { CornerPercent = corner });
            }
        }
    }

    public string TileCornerText => _tileCorner switch
    {
        0 => T("Square"),
        >= 50 => T("Round"),
        _ => $"{_tileCorner:0} %",
    };

    public IReadOnlyList<ActionSettingOption> ImageFitOptions { get; } =
    [
        new(ImageFits.Auto, T("Automatic (fill, or whole when the shape differs)")),
        new(ImageFits.Fill, T("Fill the control (crop the edges)")),
        new(ImageFits.Fit, T("Show the whole picture")),
        new(ImageFits.Stretch, T("Stretch to the control's shape")),
    ];

    /// <summary>Null while the controls differ.</summary>
    public ActionSettingOption? SelectedImageFit
    {
        get => ImageFitOptions.FirstOrDefault(option => option.Value == _imageFit);
        set
        {
            if (value is null || value.Value == _imageFit)
            {
                return;
            }

            _imageFit = value.Value;
            OnPropertyChanged();
            Apply(nameof(SelectedImageFit), look => look with { ImageFit = value.Value == ImageFits.Auto ? null : value.Value });
        }
    }

    // ---------------------------------------------------------------- helpers

    private void ForgetTile()
    {
        (_tileFrom, _tileFromDiffers) = (string.Empty, false);
        (_tileTo, _tileToDiffers) = (string.Empty, false);
        _tileCorner = TileStyle.DefaultCornerPercent;
    }

    private void ApplyText(string field, Func<TextStyle, TextStyle> change) =>
        Apply(field, look => change(look.TextStyle ?? new TextStyle()) is var text && text == new TextStyle()
            ? look with { TextStyle = null }
            : look with { TextStyle = text });

    private void ApplyTile(string field, Func<TileStyle, TileStyle> change)
    {
        if (ShowTileSettings)
        {
            Apply(field, look => change(look.Tile ?? new TileStyle()) is var tile && tile == new TileStyle()
                ? look with { Tile = null }
                : look with { Tile = tile });
        }
    }

    /// <summary>Changes the look of every control that has one and hands the bindings to the editor.</summary>
    private void Apply(string field, Func<ControlAppearance, ControlAppearance> change)
    {
        foreach (var (id, binding) in _styled.ToList())
        {
            _styled[id] = binding with { Appearance = change(binding.Appearance) };
        }

        _owner.ApplyStyles([.. _styled.Select(static pair => (pair.Key, ShowsNothing(pair.Value) ? null : pair.Value))], field);
    }

    /// <summary>A control that only had a background, and lost it: it's empty again (this editor still knows it).</summary>
    private static bool ShowsNothing(ControlBinding binding) =>
        binding.Action.ActionId == EditorActionIds.DisplayContent &&
        binding.Appearance is { Text: null, ImagePath: null, BackgroundColor: null, IconPath: null };

    private static string ModeOf(ControlAppearance look) =>
        !string.IsNullOrWhiteSpace(look.BackgroundColor) ? ControlCustomizationViewModel.BackgroundModeColor
        : look.ShowTile ? ControlCustomizationViewModel.BackgroundModeTile
        : ControlCustomizationViewModel.BackgroundModeTransparent;

    private static string Label(string name, bool differs) => differs ? T($"{name} (different)") : name;

    private static (T Value, bool Differs) Common<TItem, T>(IReadOnlyList<TItem> items, Func<TItem, T> read, T whenDifferent)
    {
        var values = items.Select(read).Distinct().Take(2).ToList();
        return values.Count == 1 ? (values[0], false) : (whenDifferent, values.Count > 1);
    }

    private static bool? CommonFlag(IReadOnlyList<TextStyle> texts, Func<TextStyle, bool> read) => Common<TextStyle, bool?>(texts, text => read(text), null).Value;

    /// <summary>A color to apply (null for none, when the field is empty); false while it's half typed.</summary>
    private static bool TryColor(string typed, bool allowAlpha, out string? color)
    {
        color = ControlCustomizationViewModel.IsHexColor(typed, allowAlpha) ? "#" + ControlCustomizationViewModel.NormalizeColor(typed) : null;
        return color is not null || string.IsNullOrWhiteSpace(typed);
    }
}
