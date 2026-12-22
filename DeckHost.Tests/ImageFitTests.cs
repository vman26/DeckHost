using DeckHost.Contracts.Models;
using DeckHost.Core.Rendering;
using SkiaSharp;

namespace DeckHost.Tests;

/// <summary>How pictures are fitted to a control's shape (<see cref="ControlAppearance.ImageFit"/>).</summary>
public sealed class ImageFitTests
{
    // A wide touch zone and a Stream Deck Neo information-bar picture (about 4:1) and key picture (1:1).
    private const int ZoneWidth = 200;
    private const int ZoneHeight = 100;
    private const int WidePictureWidth = 248;
    private const int WidePictureHeight = 58;
    private const int KeyPicture = 144;

    [Test]
    public void FitImage_AutoWithAMuchWiderPicture_ShowsItWhole()
    {
        // Act
        var target = SkiaRenderContext.FitImage(WidePictureWidth, WidePictureHeight, ZoneWidth, ZoneHeight, null);

        // Assert
        Assert.That(target.Width, Is.EqualTo(ZoneWidth).Within(0.01));
        Assert.That(target.Height, Is.LessThan(ZoneHeight));
        Assert.That(target.Top, Is.GreaterThan(0));
    }

    [Test]
    public void FitImage_AutoWithAboutTheControlsShape_FillsIt()
    {
        // Arrange
        const int pictureWidth = 220;
        const int pictureHeight = 100;

        // Act
        var target = SkiaRenderContext.FitImage(pictureWidth, pictureHeight, ZoneWidth, ZoneHeight, ImageFits.Auto);

        // Assert
        Assert.That(target.Height, Is.EqualTo(ZoneHeight).Within(0.01));
        Assert.That(target.Width, Is.GreaterThanOrEqualTo(ZoneWidth));
    }

    [Test]
    public void FitImage_Fill_CoversTheControlAndCropsTheRest()
    {
        // Act
        var target = SkiaRenderContext.FitImage(KeyPicture, KeyPicture, ZoneWidth, ZoneHeight, ImageFits.Fill);

        // Assert
        Assert.That(target.Width, Is.EqualTo(ZoneWidth).Within(0.01));
        Assert.That(target.Height, Is.EqualTo(ZoneWidth).Within(0.01));
    }

    [Test]
    public void FitImage_Fit_KeepsTheWholeSquarePictureCentered()
    {
        // Act
        var target = SkiaRenderContext.FitImage(KeyPicture, KeyPicture, ZoneWidth, ZoneHeight, ImageFits.Fit);

        // Assert
        Assert.That(target, Is.EqualTo(SKRect.Create((ZoneWidth - ZoneHeight) / 2f, 0, ZoneHeight, ZoneHeight)));
    }

    [Test]
    public void FitImage_Stretch_TakesTheControlsShape()
    {
        // Act
        var target = SkiaRenderContext.FitImage(KeyPicture, KeyPicture, ZoneWidth, ZoneHeight, ImageFits.Stretch);

        // Assert
        Assert.That(target, Is.EqualTo(SKRect.Create(0, 0, ZoneWidth, ZoneHeight)));
    }
}
