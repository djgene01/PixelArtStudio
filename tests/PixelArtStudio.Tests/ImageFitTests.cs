using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public class ImageFitTests
{
    [Fact]
    public void Contain_KeepsTheProportionsAndCentres()
    {
        var plan = ImageFit.Compute(100, 50, 32, 32, 32, 32, FitMode.Contain, FitAnchor.Center);

        Assert.Equal((32, 16), (plan.ShrinkWidth, plan.ShrinkHeight));
        Assert.Equal(new RectI(0, 0, 32, 16), plan.Crop);
        Assert.Equal((0, 8), (plan.CanvasX, plan.CanvasY));
    }

    [Fact]
    public void Contain_TopAnchorSitsAtTheTop()
    {
        var plan = ImageFit.Compute(100, 50, 32, 32, 32, 32, FitMode.Contain, FitAnchor.Top);

        Assert.Equal((0, 0), (plan.CanvasX, plan.CanvasY));
    }

    [Fact]
    public void Cover_FillsTheBoxAndCropsByAnchor()
    {
        var centred = ImageFit.Compute(100, 50, 32, 32, 32, 32, FitMode.Cover, FitAnchor.Center);
        Assert.Equal((64, 32), (centred.ShrinkWidth, centred.ShrinkHeight));
        Assert.Equal(new RectI(16, 0, 32, 32), centred.Crop);
        Assert.Equal((0, 0), (centred.CanvasX, centred.CanvasY));

        var left = ImageFit.Compute(100, 50, 32, 32, 32, 32, FitMode.Cover, FitAnchor.TopLeft);
        Assert.Equal(new RectI(0, 0, 32, 32), left.Crop);
    }

    [Fact]
    public void Stretch_UsesTheExactBox()
    {
        var plan = ImageFit.Compute(100, 50, 32, 32, 32, 32, FitMode.Stretch, FitAnchor.Center);

        Assert.Equal((32, 32), (plan.ShrinkWidth, plan.ShrinkHeight));
        Assert.Equal(new RectI(0, 0, 32, 32), plan.Crop);
    }

    [Fact]
    public void XAndY_PlaceTheResultDirectly()
    {
        var plan = ImageFit.Compute(10, 10, null, null, 32, 32, FitMode.Contain, FitAnchor.Center, x: 5, y: 7, upscale: false);

        Assert.Equal(new RectI(0, 0, 10, 10), plan.Crop);
        Assert.Equal((5, 7), (plan.CanvasX, plan.CanvasY));
    }

    [Fact]
    public void XAndY_OverhangIsClipped()
    {
        var plan = ImageFit.Compute(10, 10, null, null, 32, 32, FitMode.Contain, FitAnchor.Center, x: 5, y: -2, upscale: false);

        Assert.Equal(new RectI(0, 2, 10, 8), plan.Crop);
        Assert.Equal((5, 0), (plan.CanvasX, plan.CanvasY));
    }

    [Fact]
    public void Placement_EntirelyOffCanvasGivesAnEmptyCrop()
    {
        var plan = ImageFit.Compute(10, 10, null, null, 32, 32, FitMode.Contain, FitAnchor.Center, x: 40, y: 0, upscale: false);

        Assert.Equal(0, plan.Crop.Width);
    }

    [Fact]
    public void UpscaleFalse_KeepsASmallPictureAtItsSize()
    {
        var plan = ImageFit.Compute(10, 10, null, null, 32, 32, FitMode.Contain, FitAnchor.Center, upscale: false);

        Assert.Equal((10, 10), (plan.ShrinkWidth, plan.ShrinkHeight));
        Assert.Equal((11, 11), (plan.CanvasX, plan.CanvasY));
    }

    [Fact]
    public void Upscale_EnlargesByDefault()
    {
        var plan = ImageFit.Compute(10, 10, null, null, 32, 32, FitMode.Contain, FitAnchor.Center);

        Assert.Equal((32, 32), (plan.ShrinkWidth, plan.ShrinkHeight));
    }

    [Fact]
    public void ParsersAcceptTheNamesAndRejectOthers()
    {
        Assert.True(ImageFit.TryParseFit(" Cover ", out var cover));
        Assert.Equal(FitMode.Cover, cover);
        Assert.False(ImageFit.TryParseFit("zoom", out _));
        Assert.False(ImageFit.TryParseFit("5", out _));

        Assert.True(ImageFit.TryParseAnchor("bottom_right", out var corner));
        Assert.Equal(FitAnchor.BottomRight, corner);
        Assert.True(ImageFit.TryParseAnchor("centre", out _));
        Assert.False(ImageFit.TryParseAnchor("middle", out _));
    }

    [Fact]
    public void Crop_CopiesTheRequestedPixels()
    {
        var image = new PixelBuffer(4, 4);
        image.Set(2, 1, 0xFFFF0000);

        var cropped = ImageFit.Crop(image, new RectI(1, 1, 2, 2));

        Assert.Equal(2, cropped.Width);
        Assert.Equal(0xFFFF0000u, cropped.Get(1, 0));
    }
}
