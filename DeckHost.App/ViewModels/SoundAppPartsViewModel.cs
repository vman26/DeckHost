using Avalonia.Media.Imaging;
using DeckHost.App.SystemPlugins;
using DeckHost.Contracts.Models;
using DeckHost.Core.Rendering;
using SkiaSharp;
using System;

namespace DeckHost.App.ViewModels;

/// <summary>
/// What a key with a sound app shows, with a preview: for every key (DeckHost settings) or for one profile
/// (Profiles). It keeps nothing itself; <paramref name="read"/> and <paramref name="write"/> do.
/// </summary>
public sealed class SoundAppPartsViewModel(Func<SoundAppParts> read, Action<SoundAppParts> write) : ViewModelBase
{
    private Bitmap? _preview;

    public bool Icon
    {
        get => read().Icon;
        set => Change(read() with { Icon = value });
    }

    public bool Name
    {
        get => read().Name;
        set => Change(read() with { Name = value });
    }

    public bool Bar
    {
        get => read().Bar;
        set => Change(read() with { Bar = value });
    }

    public bool Border
    {
        get => read().Border;
        set => Change(read() with { Border = value });
    }

    public bool Percentage
    {
        get => read().Percentage;
        set => Change(read() with { Percentage = value });
    }

    public bool PercentageOnIcon
    {
        get => read().PercentageOnIcon;
        set => Change(read() with { PercentageOnIcon = value });
    }

    /// <summary>There is a number, and an icon to put it on.</summary>
    public bool CanBeOnIcon => Percentage && Icon;

    /// <summary>A key with the chosen parts.</summary>
    public Bitmap Preview => _preview ??= DrawPreview(read());

    /// <summary>What <c>read</c> gives changed: another profile, for example.</summary>
    public void Refresh()
    {
        _preview = null;
        OnPropertyChanged(string.Empty);
    }

    private void Change(SoundAppParts parts)
    {
        if (parts != read())
        {
            write(parts);
            Refresh();
        }
    }

    private static Bitmap DrawPreview(SoundAppParts parts)
    {
        const int Size = 224;
        const double Level = 0.6;
        using var bitmap = new SKBitmap(Size, Size);
        using var canvas = new SKCanvas(bitmap);
        using var resources = new SkiaDrawingResources();
        var context = new SkiaRenderContext(canvas, Size, Size, string.Empty, string.Empty, new Core.State.VariableStore(), resources);
        context.Clear(0xFF000000);
        SoundAppLook.Draw(context, parts, new SoundAppPicture(T("App"), Contracts.Icons.Music, Level));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);
    }
}
