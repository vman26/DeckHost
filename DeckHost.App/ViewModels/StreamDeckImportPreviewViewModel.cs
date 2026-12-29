using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Profiles;
using DeckHost.App.Views;
using DeckHost.Contracts.Models;
using DeckHost.Core.Icons;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DeckHost.App.ViewModels;

/// <summary>
/// What a Stream Deck profile brings before it is imported: each page and folder drawn on the device, and the keys that
/// need something. Nothing changes until Import.
/// </summary>
public sealed partial class StreamDeckImportPreviewViewModel : ViewModelBase
{
    private StreamDeckPreviewLayout _selectedLayout;

    /// <param name="result">The profile as the importer read it; its pictures are read here and not needed afterwards.</param>
    public StreamDeckImportPreviewViewModel(string path, StreamDeckImportResult result, DeviceDefinition device)
    {
        Path = path;
        DeviceId = device.Id;
        Title = $"Import “{result.Layouts[0].Name}” onto {device.Name}?";
        Geometry = DeviceGeometry.Of(device);
        var placed = result.Keys.Where(static key => key.ControlId is not null).ToLookup(static key => key.LayoutId);
        Layouts = [.. result.Layouts.Select((layout, index) => new StreamDeckPreviewLayout(
            LabelOf(layout, index, result.Layouts),
            [.. device.Controls.Select(control => TileOf(control, layout, placed[layout.Id]))]))];
        _selectedLayout = Layouts[0];

        var names = result.Layouts.Select((layout, index) => (layout.Id, Label: LabelOf(layout, index, result.Layouts))).ToDictionary(static pair => pair.Id, static pair => pair.Label);
        Issues = [.. result.Keys
            .Where(static key => key.State != StreamDeckKeyState.Ready)
            .OrderBy(static key => key.State)
            .Select(key => new StreamDeckPreviewIssue(key.Name, WhereOf(key, device, names), key.Note ?? string.Empty, key.State))];

        var ready = Count(StreamDeckKeyState.Ready);
        var parts = new List<string> { $"{ready} of {result.Keys.Count} {(result.Keys.Count == 1 ? "key" : "keys and dials")} ready to use" };
        AddPart(StreamDeckKeyState.NeedsAttention, "to check");
        AddPart(StreamDeckKeyState.MissingPlugin, "waiting for a plugin");
        AddPart(StreamDeckKeyState.NotPlaced, "left out");
        Summary = string.Join(", ", parts) + ".";
        HasPluginSettings = result.PluginSettings.Count > 0;

        int Count(StreamDeckKeyState state) => result.Keys.Count(key => key.State == state);

        void AddPart(StreamDeckKeyState state, string text)
        {
            if (Count(state) is > 0 and var count)
            {
                parts.Add($"{count} {text}");
            }
        }
    }

    public event EventHandler? ImportRequested;

    public event EventHandler? CancelRequested;

    /// <summary>The file.</summary>
    public string Path { get; }

    public string DeviceId { get; }

    public string Title { get; }

    /// <summary>"8 of 10 keys and dials ready to use, 2 waiting for a plugin."</summary>
    public string Summary { get; }

    /// <summary>Whether plugins' keys come along: their accounts and other shared settings aren't in the file.</summary>
    public bool HasPluginSettings { get; }

    public DeviceGeometry Geometry { get; }

    /// <summary>The profile, then its pages and folders.</summary>
    public IReadOnlyList<StreamDeckPreviewLayout> Layouts { get; }

    public bool HasSeveralLayouts => Layouts.Count > 1;

    public StreamDeckPreviewLayout SelectedLayout
    {
        get => _selectedLayout;
        set
        {
            if (value is not null)
            {
                SetProperty(ref _selectedLayout, value);
            }
        }
    }

    /// <summary>The keys that don't simply work, those to check first.</summary>
    public IReadOnlyList<StreamDeckPreviewIssue> Issues { get; }

    public bool HasIssues => Issues.Count > 0;

    [RelayCommand]
    private void Import() => ImportRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Cancel() => CancelRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>"Page 1", "Page 2", "Folder: Tools".</summary>
    private static string LabelOf(DeviceProfile layout, int index, IReadOnlyList<DeviceProfile> layouts) =>
        layout.Kind == ProfileKinds.Folder
            ? $"Folder: {layout.Name}"
            : $"Page {layouts.Take(index).Count(static other => other.Kind != ProfileKinds.Folder) + 1}";

    private static string WhereOf(StreamDeckImportedKey key, DeviceDefinition device, Dictionary<string, string> layoutNames)
    {
        var layout = layoutNames.Count > 1 ? layoutNames.GetValueOrDefault(key.LayoutId) : null;
        var control = device.Controls.FirstOrDefault(control => control.Id == key.ControlId)?.DisplayName;
        return string.Join(" · ", new[] { layout, control }.OfType<string>());
    }

    private StreamDeckPreviewTile TileOf(PhysicalControl control, DeviceProfile layout, IEnumerable<StreamDeckImportedKey> keys)
    {
        var bounds = Geometry.Place(control);
        if (keys.FirstOrDefault(key => key.ControlId == control.Id) is not { } imported)
        {
            return new StreamDeckPreviewTile(bounds, control.DisplayName, string.Empty, null, null);
        }

        var binding = layout.Bindings.FirstOrDefault(candidate => candidate.ControlId == control.Id);
        var picture = binding?.Appearance.ImagePath is { } path ? LoadPicture(path) : null;
        var text = picture is null ? imported.Name : binding?.Appearance.Text ?? string.Empty;
        var tip = $"{control.DisplayName}: {imported.Name}{(imported.Note is { } note ? "\n" + note : string.Empty)}";
        return new StreamDeckPreviewTile(bounds, tip, text, picture, imported.State);
    }

    private const int PictureSize = 144;

    private static Bitmap? LoadPicture(string path)
    {
        if (IconPreview.FromFile(path, PictureSize) is not { } png)
        {
            return null;
        }

        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }
}

/// <summary>A page or folder of the previewed profile.</summary>
public sealed record StreamDeckPreviewLayout(string Name, IReadOnlyList<StreamDeckPreviewTile> Tiles);

/// <summary>A control of the device in the preview; without a state it stays empty.</summary>
public sealed record StreamDeckPreviewTile(Rect Bounds, string Tip, string Text, Bitmap? Picture, StreamDeckKeyState? State)
{
    public bool HasText => Text.Length > 0;

    public bool HasPicture => Picture is not null;

    public bool IsEmpty => State is null;

    public bool NeedsAttention => State == StreamDeckKeyState.NeedsAttention;

    public bool NeedsPlugin => State == StreamDeckKeyState.MissingPlugin;

    public bool IsMarked => NeedsAttention || NeedsPlugin;
}

/// <summary>A key that doesn't simply work after the import, and why.</summary>
public sealed record StreamDeckPreviewIssue(string Name, string Where, string Note, StreamDeckKeyState State)
{
    public bool HasWhere => Where.Length > 0;
}
