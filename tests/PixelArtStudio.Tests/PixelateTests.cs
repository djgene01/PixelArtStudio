using ModelContextProtocol;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

public class PixelateTests : IDisposable
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF, White = 0xFFFFFFFF, Black = 0xFF000000;

    private readonly string _dir = Directory.CreateTempSubdirectory("pas-pixelate-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PixelBuffer Solid(int width, int height, uint color)
    {
        var image = new PixelBuffer(width, height);
        image.Clear(color);
        return image;
    }

    private string Save(PixelBuffer image, string name = "in.png")
    {
        string path = Path.Combine(_dir, name);
        using var stream = File.Create(path);
        ImageExporter.WritePng(image, stream);
        return path;
    }

    /// <summary>A white picture with a red square in the middle.</summary>
    private static PixelBuffer RedOnWhite(int size)
    {
        var image = Solid(size, size, White);
        for (int y = size / 4; y < size * 3 / 4; y++)
        for (int x = size / 4; x < size * 3 / 4; x++)
            image.Set(x, y, Red);
        return image;
    }

    [Fact]
    public void Shrink_AveragesTheCoveredPixels()
    {
        var image = new PixelBuffer(4, 2);
        for (int x = 0; x < 4; x++) { image.Set(x, 0, Red); image.Set(x, 1, Blue); }

        var small = Pixelate.Shrink(image, 2, 1);

        Assert.Equal([0xFF7F007Fu, 0xFF7F007Fu], small.Pixels);
    }

    [Fact]
    public void Shrink_KeepsTransparentAreasTransparent()
    {
        var image = new PixelBuffer(4, 4);
        image.Set(0, 0, Red);   // one opaque pixel in a 2x2 block is under half coverage

        var small = Pixelate.Shrink(image, 2, 2);

        Assert.True(small.IsTransparent());
    }

    [Fact]
    public void RemoveBackground_OnlyRemovesWhatTouchesTheEdge()
    {
        var image = RedOnWhite(16);
        image.Set(8, 8, White);   // a white pixel inside the red square must stay

        int removed = Pixelate.RemoveBackground(image, tolerance: 10);

        Assert.Equal(16 * 16 - 8 * 8, removed);
        Assert.Equal(0u, image.Get(0, 0));
        Assert.Equal(Red, image.Get(5, 5));
        Assert.Equal(White, image.Get(8, 8));
    }

    [Fact]
    public void BuildPalette_FindsTheDominantColoursDarkFirst()
    {
        var image = RedOnWhite(16);

        var palette = Pixelate.BuildPalette(image, 2);

        Assert.Equal([Red, White], palette);
        Assert.Single(Pixelate.BuildPalette(image, 1));
        Assert.Empty(Pixelate.BuildPalette(new PixelBuffer(4, 4), 8));
    }

    [Fact]
    public void Remap_SnapsToThePaletteAndReportsWhatItUsed()
    {
        var image = new PixelBuffer(2, 1);
        image.Set(0, 0, 0xFFF01010);   // near red
        image.Set(1, 0, 0xFF2020E0);   // near blue

        var used = Pixelate.Remap(image, [Black, Red, Blue, White]);

        Assert.Equal([Red, Blue], image.Pixels);
        Assert.Equal([Red, Blue], used);
    }

    [Fact]
    public void Remap_DitherMixesTwoColoursAcrossAMidTone()
    {
        var image = Solid(8, 8, 0xFF808080);

        Pixelate.Remap(image, [Black, White], dither: 75);

        int white = image.Pixels.Count(p => p == White);
        Assert.InRange(white, 8, 56);   // a pattern, not a flat block
        Assert.Throws<ArgumentOutOfRangeException>(() => Pixelate.Remap(Solid(2, 2, Red), [Red], dither: 30));
    }

    [Fact]
    public async Task Tool_PixelatesCentredAndSetsThePalette()
    {
        var studio = new FakeStudio(16, 16);
        string path = Save(RedOnWhite(64));

        string result = await new ArtTools(studio).PixelateImage(path, width: 8, height: 8, max_colors: 2);

        var cel = studio.Document.GetCel(0, 0);
        Assert.Equal(Red, cel.Get(8, 8));
        Assert.Equal(White, cel.Get(4, 4));
        Assert.Equal(0u, cel.Get(0, 0));   // outside the 8x8 block placed at (4, 4)
        Assert.Equal([Red, White], studio.Document.Palette.Colors);
        Assert.Contains("8x8", result);
        Assert.Equal(2, studio.History.Count);   // pixels, then palette
    }

    [Fact]
    public async Task Tool_RemoveBackgroundLeavesTheCelUnderneathAlone()
    {
        var studio = new FakeStudio(16, 16);
        studio.Document.GetCel(0, 0).Set(1, 1, Blue);   // under the removed background
        string path = Save(RedOnWhite(16));

        await new ArtTools(studio).PixelateImage(path, remove_background: true, set_palette: false, use_current_palette: true);

        var cel = studio.Document.GetCel(0, 0);
        Assert.Equal(Blue, cel.Get(1, 1));
        Assert.NotEqual(0u, cel.Get(8, 8));
        Assert.Contains(cel.Get(8, 8), studio.Document.Palette.Colors);
        Assert.Equal(1, studio.History.Count);
    }

    [Fact]
    public async Task Tool_KeepsTheProportionsAndNeverExceedsTheCanvas()
    {
        var studio = new FakeStudio(16, 16);
        var wide = Solid(64, 16, Red);

        string result = await new ArtTools(studio).PixelateImage(Save(wide), width: 100, set_palette: false);

        Assert.Contains("16x4", result);
        var cel = studio.Document.GetCel(0, 0);
        Assert.Equal(Red, cel.Get(0, 6));
        Assert.Equal(0u, cel.Get(0, 5));
    }

    [Fact]
    public async Task Tool_RefusesBadInput()
    {
        var studio = new FakeStudio(16, 16);
        var art = new ArtTools(studio);
        string path = Save(RedOnWhite(16));

        await Assert.ThrowsAsync<McpException>(() => art.PixelateImage(Path.Combine(_dir, "missing.png")));
        await Assert.ThrowsAsync<McpException>(() => art.PixelateImage("relative.png"));
        await Assert.ThrowsAsync<McpException>(() => art.PixelateImage(path, max_colors: 0));
        await Assert.ThrowsAsync<McpException>(() => art.PixelateImage(path, dither: 10));
        await Assert.ThrowsAsync<McpException>(() => art.PixelateImage(path, width: 0));

        await new LayerTools(studio).SetLayer(locked: true);
        await Assert.ThrowsAsync<McpException>(() => art.PixelateImage(path));
    }

    [Fact]
    public async Task Tool_RefusesToReplaceThePaletteUnderColourCycles()
    {
        var studio = new FakeStudio(16, 16);
        await new CanvasTools(studio).AddColorCycle(0, 3);

        var ex = await Assert.ThrowsAsync<McpException>(() => new ArtTools(studio).PixelateImage(Save(RedOnWhite(16))));
        Assert.Contains("colour cycles", ex.Message);

        await new ArtTools(studio).PixelateImage(Save(RedOnWhite(16)), use_current_palette: true);
        Assert.Single(studio.Document.Cycles);
    }

    [Fact]
    public async Task Tool_StretchAtAnExplicitPosition()
    {
        var studio = new FakeStudio(16, 16);

        await new ArtTools(studio).PixelateImage(Save(Solid(64, 16, Red)), width: 8, height: 8, fit: "stretch", x: 2, y: 3, set_palette: false);

        var cel = studio.Document.GetCel(0, 0);
        Assert.Equal(Red, cel.Get(2, 3));
        Assert.Equal(Red, cel.Get(9, 10));
        Assert.Equal(0u, cel.Get(10, 3));
        Assert.Equal(0u, cel.Get(2, 2));
    }

    [Fact]
    public async Task Tool_RejectsUnknownFitAndAnchor()
    {
        var studio = new FakeStudio(16, 16);
        string path = Save(RedOnWhite(16));

        var badFit = await Assert.ThrowsAsync<McpException>(() => new ArtTools(studio).PixelateImage(path, fit: "zoom"));
        Assert.Contains("contain, cover, stretch, none", badFit.Message);
        var badAnchor = await Assert.ThrowsAsync<McpException>(() => new ArtTools(studio).PixelateImage(path, anchor: "middle"));
        Assert.Contains("top_left", badAnchor.Message);
        Assert.Equal(0, studio.History.Count);
    }
}
