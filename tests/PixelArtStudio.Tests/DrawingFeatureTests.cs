using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public class DrawingFeatureTests
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF, White = 0xFFFFFFFF, Black = 0xFF000000;

    private static int Count(PixelBuffer buffer, uint color) => buffer.Pixels.Count(p => p == color);

    [Theory]
    [InlineData(Dither.Quarter, 16)]
    [InlineData(Dither.Half, 32)]
    [InlineData(Dither.ThreeQuarters, 48)]
    [InlineData(0, 64)]
    public void Dither_CoversTheRightShareOfPixels(int level, int expected)
    {
        var cel = new PixelBuffer(8, 8);
        Raster.Rectangle(cel, 0, 0, 7, 7, Red, filled: true, new PaintOptions(DitherLevel: level));
        Assert.Equal(expected, Count(cel, Red));

        var filled = new PixelBuffer(8, 8);
        Assert.True(Raster.FloodFill(filled, 3, 3, Red, contiguous: true, new PaintOptions(DitherLevel: level)));
        Assert.Equal(expected, Count(filled, Red));
    }

    [Fact]
    public void Dither_KeepsWhatIsUnderTheGaps()
    {
        var cel = new PixelBuffer(4, 4);
        cel.Clear(Blue);
        Raster.Line(cel, 0, 0, 3, 0, Red, new PaintOptions(DitherLevel: Dither.Half));
        Assert.Equal(2, Count(cel, Red));
        Assert.Equal(14, Count(cel, Blue));
    }

    [Theory]
    [InlineData(DitherKind.None)]
    [InlineData(DitherKind.Bayer)]
    [InlineData(DitherKind.Checker)]
    public void Gradient_Linear_UsesOnlyTheColoursInOrder(DitherKind dither)
    {
        uint[] colors = [Red, Green, Blue, White];
        var cel = new PixelBuffer(40, 8);
        Gradient.Fill(cel, colors, 0, 0, 39, 0, new GradientOptions(GradientShape.Linear, dither));

        Assert.All(cel.Pixels, p => Assert.Contains(p, colors));
        Assert.Equal(Red, cel.Get(0, 3));
        Assert.Equal(White, cel.Get(39, 3));
        // Moving one dither period (4 px) along the gradient never goes back to an earlier colour.
        for (int y = 0; y < cel.Height; y++)
        for (int x = 0; x + 4 < cel.Width; x++)
            Assert.True(Array.IndexOf(colors, cel.Get(x + 4, y)) >= Array.IndexOf(colors, cel.Get(x, y)), $"({x}, {y}) went back");
    }

    [Fact]
    public void Gradient_NoDither_GivesEqualBands()
    {
        var cel = new PixelBuffer(4, 1);
        Gradient.Fill(cel, [Red, Green], 0, 0, 3, 0, new GradientOptions(GradientShape.Linear, DitherKind.None));
        Assert.Equal([Red, Red, Green, Green], cel.Pixels);
    }

    [Fact]
    public void Gradient_RadialRepeat_PaintsRings()
    {
        uint[] ramp = [Red, Green, Blue, White];
        var cel = new PixelBuffer(30, 21);
        Gradient.Fill(cel, ramp, 10, 10, 18, 10, new GradientOptions(GradientShape.Radial, DitherKind.None, Repeat: true));

        // Ring width 8 / 4 = 2 pixels, wrapping every 8.
        Assert.Equal([Red, Red, Green, Green, Blue, Blue, White, White, Red, Red, Green],
            Enumerable.Range(10, 11).Select(x => cel.Get(x, 10)));
        Assert.Equal(cel.Get(12, 10), cel.Get(10, 12));   // round
    }

    [Fact]
    public void Gradient_Distance_GoesFromTheEdgeInward()
    {
        var cel = new PixelBuffer(15, 15);
        Raster.Rectangle(cel, 3, 3, 11, 11, Black, filled: true, default);   // 9x9 square, centre (7, 7)
        var painted = Gradient.Fill(cel, [Red, Green, Blue], 7, 7, 7, 7,
            new GradientOptions(GradientShape.Distance, DitherKind.None, Region: GradientRegion.Opaque));

        Assert.Equal(new RectI(3, 3, 9, 9), painted);
        Assert.Equal(Red, cel.Get(3, 7));      // edge
        Assert.Equal(Blue, cel.Get(7, 7));     // deepest point
        Assert.Equal(0u, cel.Get(1, 1));       // outside the opaque region
    }

    [Fact]
    public void Gradient_Contiguous_StaysInTheRegionAndClip()
    {
        var cel = new PixelBuffer(10, 10);
        Raster.Line(cel, 5, 0, 5, 9, Black, default);
        Gradient.Fill(cel, [Red, Green], 0, 0, 4, 0,
            new GradientOptions(Region: GradientRegion.Contiguous, Clip: new RectI(0, 0, 10, 5)));

        Assert.Equal(0u, cel.Get(7, 2));       // other side of the line
        Assert.Equal(0u, cel.Get(2, 7));       // outside the clip
        Assert.Equal(Black, cel.Get(5, 2));
        Assert.Equal(25, cel.Pixels.Count(p => p is Red or Green));
    }

    [Fact]
    public void Fonts_EveryGlyphHasTheFontSize()
    {
        foreach (var font in PixelFont.All)
        foreach (char c in font.Characters)
        {
            var rows = font.Glyph(c);
            Assert.True(rows.Length == font.Height, $"{font.Name} '{c}' has {rows.Length} rows");
            Assert.All(rows, row => Assert.True(row.Length == font.Width && row.All(ch => ch is '#' or '.'),
                $"{font.Name} '{c}' row '{row}'"));
        }
        Assert.Equal(95, PixelFont.Regular5x7.Characters.Count());
        Assert.Same(PixelFont.Bold9x11.Glyph('A'), PixelFont.Bold9x11.Glyph('a'));     // lower case falls back
        Assert.Same(PixelFont.Small3x5.Glyph('?'), PixelFont.Small3x5.Glyph('é'));  // others fall back to ?
        Assert.Same(PixelFont.Bold9x11, PixelFont.Find("bold"));
    }

    [Fact]
    public void Text_MeasuresAndRenders()
    {
        var font = PixelFont.Regular5x7;
        Assert.Equal((22, 14), TextRenderer.Measure("AB", font, new TextStyle(Red, Scale: 2)));
        Assert.Equal((11, 15), TextRenderer.Measure("AB\nC", font, new TextStyle(Red)));

        var plain = TextRenderer.Render("I", font, new TextStyle(Red));
        Assert.Equal((5, 7), (plain.Width, plain.Height));
        Assert.Equal(Red, plain.Get(2, 3));    // the stem of I
        Assert.Equal(0u, plain.Get(0, 3));

        var styled = TextRenderer.Render("I", font, new TextStyle(Red, Outline: White, Shadow: Black, ShadowDx: 1, ShadowDy: 1));
        Assert.Equal((8, 10), (styled.Width, styled.Height));
        Assert.Equal(Red, styled.Get(3, 4));
        Assert.Equal(White, styled.Get(2, 4));                      // outline next to the stem
        Assert.Equal(Black, styled.Get(6, 9));                      // shadow of the outline's bottom-right corner
        Assert.Equal(0u, styled.Get(0, 0));
    }

    [Fact]
    public void Outline_OuterInnerAndCorners()
    {
        PixelBuffer Square()
        {
            var cel = new PixelBuffer(7, 7);
            Raster.Rectangle(cel, 2, 2, 4, 4, Red, filled: true, default);
            return cel;
        }

        var outer = Square();
        Effects.Outline(outer, Black, inner: false, corners: false);
        Assert.Equal(12, Count(outer, Black));     // 3 per side, no corners
        Assert.Equal(0u, outer.Get(1, 1));

        var corners = Square();
        Assert.Equal(new RectI(1, 1, 5, 5), Effects.Outline(corners, Black, inner: false, corners: true));
        Assert.Equal(16, Count(corners, Black));

        var inner = Square();
        Effects.Outline(inner, Black, inner: true, corners: false);
        Assert.Equal(8, Count(inner, Black));      // the ring of the 3x3 square
        Assert.Equal(Red, inner.Get(3, 3));

        var region = Square();
        Effects.Outline(region, Black, inner: false, corners: false, region: new RectI(0, 0, 3, 7));
        Assert.Equal(Black, region.Get(1, 3));     // left of the column inside the region
        Assert.Equal(0u, region.Get(5, 3));        // right side is outside the region's reach
    }

    [Fact]
    public void DropShadow_PaintsOnlyWhereTransparent()
    {
        var cel = new PixelBuffer(6, 6);
        Raster.Rectangle(cel, 1, 1, 2, 2, Red, filled: true, default);
        Effects.DropShadow(cel, Black, 1, 1);

        Assert.Equal(Red, cel.Get(2, 2));          // not painted over the sprite
        Assert.Equal(Black, cel.Get(3, 3));
        Assert.Equal(Black, cel.Get(3, 2));
        Assert.Equal(3, Count(cel, Black));
        Assert.Null(Effects.DropShadow(new PixelBuffer(2, 2), Black, 1, 1));
    }
}
