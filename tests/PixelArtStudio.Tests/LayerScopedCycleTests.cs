using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelArtStudio.Tests;

public sealed class LayerScopedCycleTests : IDisposable
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF;

    private readonly string _dir = Directory.CreateTempSubdirectory("pxs-scope-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A 3x1 sprite with two layers, red at (0,0) on layer 0 and at (1,0) on layer 1, and an RGB cycle.</summary>
    private static SpriteDocument TwoLayers(List<int>? scope)
    {
        var doc = SpriteDocument.Create(3, 1);
        doc.Palette = new Palette { Colors = { Red, Green, Blue } };
        doc.AddLayer(0, "Water");
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 2, StepMs = 100, Layers = scope });
        doc.GetCel(0, 0).Set(0, 0, Red);
        doc.GetCel(0, 1).Set(1, 0, Red);
        return doc;
    }

    [Fact]
    public void ScopedCycle_LeavesOtherLayersStill()
    {
        var doc = TwoLayers([1]);
        var map = ColorCycleMap.Build(doc.Palette, doc.Cycles, 100);
        var frame = Compositor.Flatten(doc, 0, cycle: map);
        Assert.Equal(Red, frame.Get(0, 0));
        Assert.NotEqual(Red, frame.Get(1, 0));
        Assert.True(map!.IsScoped);
        Assert.Null(map.ForLayer(0));

        var scaled = Compositor.FlattenScaled(doc, 0, 1, map);   // the sampled path picks the layer map too
        Assert.Equal(Red, scaled.Get(0, 0));
    }

    [Fact]
    public void UnscopedCycle_IsUnchanged()
    {
        var doc = TwoLayers(null);
        var map = ColorCycleMap.Build(doc.Palette, doc.Cycles, 100)!;
        Assert.False(map.IsScoped);
        Assert.Same(map, map.ForLayer(0));
        var frame = Compositor.Flatten(doc, 0, cycle: map);
        Assert.Equal(map.Map(Red), frame.Get(0, 0));
        Assert.Equal(map.Map(Red), frame.Get(1, 0));
    }

    [Fact]
    public void ScopedCycles_OnDifferentLayers_ShareColoursWithoutWarning()
    {
        var doc = TwoLayers([1]);
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 2, StepMs = 200, Reverse = true, Layers = [0] });
        Assert.Empty(doc.CycleWarnings());

        var map = ColorCycleMap.Build(doc.Palette, doc.Cycles, 200)!;
        var frame = Compositor.Flatten(doc, 0, cycle: map);
        Assert.Equal(Green, frame.Get(0, 0));   // layer 0: one step back from red
        Assert.Equal(Green, frame.Get(1, 0));   // layer 1: two steps forward from red

        doc.Cycles[1].Layers = null;
        Assert.NotEmpty(doc.CycleWarnings());
    }

    [Fact]
    public void Scope_FollowsLayerMoveAndDelete()
    {
        var doc = TwoLayers([1]);
        doc.AddLayer(1, "Top");               // layers: 0, Water, Top
        Assert.Equal([1], doc.Cycles[0].Layers!);
        doc.MoveLayer(1, 2);                  // Water to the top
        Assert.Equal([2], doc.Cycles[0].Layers!);
        doc.DuplicateLayer(2);
        Assert.Equal([2, 3], doc.Cycles[0].Layers!);
        doc.DeleteLayer(0);
        Assert.Equal([1, 2], doc.Cycles[0].Layers!);
        doc.DeleteLayer(1);
        doc.DeleteLayer(1);
        Assert.Empty(doc.Cycles[0].Layers!);
    }

    [Fact]
    public void Scope_RoundTripsAndNeedsVersion4()
    {
        string path = Path.Combine(_dir, "scope.pxs");
        ProjectFile.Save(TwoLayers([1]), path);
        Assert.Equal([1], ProjectFile.Load(path).Cycles[0].Layers!);
        Assert.Equal(4, ReadVersion(path));

        ProjectFile.Save(TwoLayers(null), path);
        Assert.Null(ProjectFile.Load(path).Cycles[0].Layers);
        Assert.True(ReadVersion(path) < 4);
    }

    private static int ReadVersion(string path)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        using var json = System.Text.Json.JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        return json.RootElement.GetProperty("version").GetInt32();
    }

    [Fact]
    public async Task McpTools_SetAndClearScope()
    {
        var studio = new FakeStudio(4, 2);
        var canvas = new CanvasTools(studio);
        await new LayerTools(studio).AddLayer("Water");
        await canvas.SetPalette(["#000000", "#404040", "#808080"]);
        string added = await canvas.AddColorCycle(0, 2, layers: [1]);
        Assert.Contains("only on layer(s) 1", added);
        Assert.Equal([1], studio.Document.Cycles[0].Layers!);
        await Assert.ThrowsAnyAsync<Exception>(() => canvas.SetColorCycle(0, layers: [5]));
        await canvas.SetColorCycle(0, layers: []);
        Assert.Null(studio.Document.Cycles[0].Layers);
        Assert.Contains("\"layers\":null", await new DocumentTools(studio).GetState());
    }

    [Fact]
    public async Task MiniScene_BakesTheWaterOnly()
    {
        var studio = new FakeStudio(32, 24);
        var doc = studio.Document;
        var canvas = new CanvasTools(studio);
        await new LayerTools(studio).AddLayer("Water", below: 0);
        await canvas.SetPalette(["#10203A", "#1C3F6E", "#2E6BA8", "#5AA0D8", "#A8D8F0", "#3A2A1A"]);
        await canvas.AddColorCycle(0, 4, step_ms: 100, interpolation: "dither", layers: [1]);
        // The background uses a water colour too; the scoped cycle must leave it alone.
        doc.GetCel(0, 0).Pixels.AsSpan().Fill(0xFF10203A);
        await new ArtTools(studio).FlowFill(0, [[16, 0, 16, 23]], band_length: 10, region: "all", x: 8, y: 0, w: 16, h: 24, layer: 1);

        var (_, images, _) = CycleTimeline.Describe(doc, 0, doc.Frames.Count - 1);
        string path = Path.Combine(_dir, "scene.gif");
        await new DocumentTools(studio).Export(path, "gif", bake_cycles: true);
        using (var gif = Image.Load<Rgba32>(path)) Assert.Equal(images, gif.Frames.Count);

        var segments = CycleTimeline.Build(doc, 0, 0, out _);
        var first = Compositor.Flatten(doc, 0, cycle: ColorCycleMap.Build(doc.Palette, doc.Cycles, segments[0].ElapsedMs));
        var second = Compositor.Flatten(doc, 0, cycle: ColorCycleMap.Build(doc.Palette, doc.Cycles, segments[1].ElapsedMs));
        bool waterMoved = false;
        for (int y = 0; y < 24; y++)
            for (int x = 0; x < 32; x++)
            {
                bool water = x >= 8 && x < 24;
                if (water) waterMoved |= first.Get(x, y) != second.Get(x, y);
                else
                {
                    Assert.Equal(0xFF10203Au, first.Get(x, y));
                    Assert.Equal(0xFF10203Au, second.Get(x, y));
                }
            }
        Assert.True(waterMoved);
    }
}
