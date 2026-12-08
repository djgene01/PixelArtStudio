using System.Text.Json;
using ModelContextProtocol;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>The MCP tools for text, gradients, effects, linked cels, tags, tweening, layer options, cycles and export.</summary>
public class McpFeatureToolTests : IDisposable
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF, Black = 0xFF000000;

    private readonly FakeStudio _studio = new(16, 16);
    private readonly string _dir = Directory.CreateTempSubdirectory("pas-mcp2-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SpriteDocument Doc => _studio.Document;
    private PixelBuffer Cel(int frame = 0, int layer = 0) => Doc.GetCel(frame, layer);
    private static int Count(PixelBuffer cel, uint color) => cel.Pixels.Count(p => p == color);

    [Fact]
    public async Task Draw_DitherPaintsAPattern()
    {
        await new DrawingTools(_studio).Draw([new DrawOp { Type = "rect", Color = "#FF0000", X0 = 0, Y0 = 0, X1 = 3, Y1 = 3, Filled = true, Dither = 50 }]);
        Assert.Equal(8, Count(Cel(), Red));
        await Assert.ThrowsAsync<McpException>(() => new DrawingTools(_studio).Draw([new DrawOp { Type = "fill", Color = "#FF0000", X = 0, Y = 0, Dither = 30 }]));
    }

    [Fact]
    public async Task LockedLayers_RefuseEdits()
    {
        await new LayerTools(_studio).SetLayer(locked: true);
        var ex = await Assert.ThrowsAsync<McpException>(() => new DrawingTools(_studio).Draw([new DrawOp { Type = "clear" }]));
        Assert.Contains("set_layer", ex.Message);
        await Assert.ThrowsAsync<McpException>(() => new ArtTools(_studio).DrawText("A", 0, 0, "#FF0000"));
        await Assert.ThrowsAsync<McpException>(() => new ArtTools(_studio).Outline("#000000"));

        await new LayerTools(_studio).SetLayer(locked: false);
        await new ArtTools(_studio).DrawText("A", 0, 0, "#FF0000");
        Assert.True(Count(Cel(), Red) > 0);
    }

    [Fact]
    public async Task DrawText_RendersWithOutlineAsOneStep()
    {
        string result = await new ArtTools(_studio).DrawText("I", 2, 2, "#FF0000", font: "regular", outline: "#000000");

        Assert.Contains("7x9", result);
        Assert.Equal(Red, Cel().Get(5, 5));     // the stem of I, at (2 + 1 + 2, 2 + 1 + 2)
        Assert.Equal(Black, Cel().Get(4, 5));
        Assert.Equal(1, _studio.History.Count);
        await Assert.ThrowsAsync<McpException>(() => new ArtTools(_studio).DrawText("A", 0, 0, "#FF0000", font: "comic"));
    }

    [Fact]
    public async Task GradientFill_FromColoursAndFromACycle()
    {
        var art = new ArtTools(_studio);
        await art.GradientFill(0, 0, 15, 0, colors: ["#FF0000", "#0000FF"], dither: "none");
        Assert.Equal(Red, Cel().Get(0, 5));
        Assert.Equal(Blue, Cel().Get(15, 5));

        await new CanvasTools(_studio).SetPalette(["#000000", "#FF0000", "#00FF00", "#0000FF", "#FFFFFF"]);
        await new CanvasTools(_studio).AddColorCycle(1, 3);
        string result = await art.GradientFill(8, 8, 12, 8, cycle: 0, shape: "radial", repeat: true);
        Assert.Contains("colour cycle 0", result);
        Assert.All(Cel().Pixels, p => Assert.Contains(p, new[] { Red, Green, Blue }));

        await Assert.ThrowsAsync<McpException>(() => art.GradientFill(0, 0, 1, 1));                                    // no source
        await Assert.ThrowsAsync<McpException>(() => art.GradientFill(0, 0, 1, 1, colors: ["#FF0000"], cycle: 0));   // two sources
        await Assert.ThrowsAsync<McpException>(() => art.GradientFill(0, 0, 1, 1, colors: ["#FF0000"], shape: "conic"));
    }

    [Fact]
    public async Task OutlineAndShadow_InOneFrameOrAll()
    {
        await new DrawingTools(_studio).Draw([new DrawOp { Type = "rect", Color = "#FF0000", X0 = 4, Y0 = 4, X1 = 6, Y1 = 6, Filled = true }]);
        await new FrameTools(_studio).AddFrame(duplicate_of: 0);

        await new ArtTools(_studio).Outline("#000000", frame: 0);
        Assert.Equal(12, Count(Cel(0), Black));
        Assert.Equal(0, Count(Cel(1), Black));

        await new ArtTools(_studio).DropShadow("#0000FF", 2, 2, all_frames: true);
        Assert.Equal(Blue, Cel(1).Get(8, 8));
        Assert.Equal(Blue, Cel(0).Get(8, 8));
        Assert.Contains("nothing", await new ArtTools(_studio).Outline("#000000", x: 12, y: 12, width: 2, height: 2));
    }

    [Fact]
    public async Task LinkAndUnlinkCels()
    {
        var frames = new FrameTools(_studio);
        await new DrawingTools(_studio).Draw([new DrawOp { Type = "pixels", Color = "#FF0000", Points = [[1, 1]] }]);
        await frames.AddFrame();
        await frames.AddFrame(linked: true);
        Assert.Same(Cel(1), Cel(2));

        var anim = new AnimationTools(_studio);
        await anim.LinkCels(first_frame: 0);
        Assert.Same(Cel(0), Cel(2));
        Assert.Equal(Red, Cel(1).Get(1, 1));

        using (var json = JsonDocument.Parse(await new DocumentTools(_studio).GetState()))
        {
            var link = Assert.Single(json.RootElement.GetProperty("links").EnumerateArray());
            Assert.Equal(3, link.GetProperty("frames").GetArrayLength());
            Assert.Equal(1, json.RootElement.GetProperty("distinct_cels").GetInt32());
        }

        await anim.UnlinkCel(frame: 1);
        Assert.NotSame(Cel(0), Cel(1));
        Assert.Contains("not linked", await anim.UnlinkCel(frame: 1));
        await new DocumentTools(_studio).Undo();
        Assert.Same(Cel(0), Cel(1));
    }

    [Fact]
    public async Task TweenLayer_AddsFramesAndMoves()
    {
        await new DrawingTools(_studio).Draw([new DrawOp { Type = "pixels", Color = "#FF0000", Points = [[0, 0]] }]);
        var anim = new AnimationTools(_studio);
        await Assert.ThrowsAsync<McpException>(() => anim.TweenLayer(4, 8, 4));      // past the end without add_frames

        await anim.TweenLayer(4, 8, 4, add_frames: true);

        Assert.Equal(5, Doc.Frames.Count);
        Assert.Equal(Red, Cel(2).Get(4, 2));
        Assert.Equal(Red, Cel(4).Get(8, 4));
        await Assert.ThrowsAsync<McpException>(() => anim.TweenLayer(1, 1, 1, easing: "bounce"));
    }

    [Fact]
    public async Task Tags_SetRemoveAndExport()
    {
        var frames = new FrameTools(_studio);
        for (int i = 0; i < 3; i++) await frames.AddFrame();
        var anim = new AnimationTools(_studio);
        await anim.SetTag("idle", 0, 1);
        await anim.SetTag("run", 2, 3);
        await anim.SetTag("idle", 0, 0);   // moves the tag
        Assert.Equal((0, 0), (Doc.FindTag("idle")!.First, Doc.FindTag("idle")!.Last));

        string result = await new DocumentTools(_studio).Export(Path.Combine(_dir, "hero.gif"), "gif", split_by_tags: true);
        Assert.Contains("hero_idle.gif", result);
        Assert.Contains("run: loop 200 ms, 2 image(s)", result);

        string one = await new DocumentTools(_studio).Export(Path.Combine(_dir, "run.gif"), "gif", tag: "run");
        Assert.Contains("loop 200 ms", one);
        await Assert.ThrowsAsync<McpException>(() => new DocumentTools(_studio).Export(Path.Combine(_dir, "x.gif"), "gif", tag: "jump"));

        await anim.RemoveTag("RUN");
        Assert.Single(Doc.Tags);
        await Assert.ThrowsAsync<McpException>(() => anim.RemoveTag("run"));
    }

    [Fact]
    public async Task SetLayer_BlendLockAndGroup()
    {
        var layers = new LayerTools(_studio);
        await layers.AddLayer("Glow");
        string result = await layers.SetLayer(blend: "add", group: "FX", group_opacity: 0.5);
        Assert.Contains("blend add", result);
        Assert.Contains("group 'FX'", result);
        Assert.Equal(BlendMode.Add, Doc.Layers[1].Blend);
        Assert.Equal(0.5, Doc.FindGroup("FX")!.Opacity);

        using (var json = JsonDocument.Parse(await new DocumentTools(_studio).GetState()))
        {
            var layer = json.RootElement.GetProperty("layers")[1];
            Assert.Equal(("add", "FX"), (layer.GetProperty("blend").GetString(), layer.GetProperty("group").GetString()));
            Assert.Equal("FX", json.RootElement.GetProperty("groups")[0].GetProperty("name").GetString());
        }

        await layers.SetLayer(group: "");
        Assert.Empty(Doc.Groups);
        await Assert.ThrowsAsync<McpException>(() => layers.SetLayer(blend: "overlay"));
        await Assert.ThrowsAsync<McpException>(() => layers.SetLayer(group_visible: false));   // not in a group
    }

    [Fact]
    public async Task AddReferenceImage_IsLockedAndNotExported()
    {
        string png = Path.Combine(_dir, "ref.png");
        var image = new PixelBuffer(4, 4);
        image.Clear(Red);
        using (var stream = File.Create(png)) ImageExporter.WritePng(image, stream);

        await new AnimationTools(_studio).SetTag("all", 0, 0);
        await new LayerTools(_studio).AddReferenceImage(png);

        var layer = Doc.Layers[^1];
        Assert.True(layer.IsReference && layer.Locked);
        Assert.Equal(Red, Cel(0, 1).Get(8, 8));

        string exported = Path.Combine(_dir, "out.png");
        await new DocumentTools(_studio).Export(exported, "png");
        Assert.Equal(0u, ImageImporter.LoadPixels(exported).Get(8, 8));
        await Assert.ThrowsAsync<McpException>(() => new LayerTools(_studio).MergeDown());
    }

    [Fact]
    public async Task ColorCycles_PingPongOffsetAndWarnings()
    {
        var canvas = new CanvasTools(_studio);
        await canvas.SetPalette(["#FF0000", "#00FF00", "#0000FF"]);
        string added = await canvas.AddColorCycle(0, 2, step_ms: 100, ping_pong: true, offset: 1);
        Assert.Contains("One loop takes 400 ms", added);
        Assert.Equal((true, 1), (Doc.Cycles[0].PingPong, Doc.Cycles[0].Offset));

        string overlap = await canvas.AddColorCycle(1, 2);
        Assert.Contains("is in both", overlap);

        await canvas.SetColorCycle(0, ping_pong: false, offset: 0);
        Assert.False(Doc.Cycles[0].PingPong);
        using var json = JsonDocument.Parse(await new DocumentTools(_studio).GetState());
        Assert.Equal(2, json.RootElement.GetProperty("cycle_warnings").GetArrayLength());
    }

    [Fact]
    public async Task Export_IcoWithOwnFrame()
    {
        await new DrawingTools(_studio).Draw([new DrawOp { Type = "rect", Color = "#FF0000", X0 = 0, Y0 = 0, X1 = 15, Y1 = 15, Filled = true }]);
        await new FrameTools(_studio).AddFrame();
        string path = Path.Combine(_dir, "app.ico");

        string result = await new DocumentTools(_studio).Export(path, "ico", frame: 0, ico_sizes: [32, 48], ico_own_frames: new() { ["16"] = 1 });

        Assert.Contains("app.ico", result);
        using var reader = new BinaryReader(File.OpenRead(path));
        reader.ReadBytes(4);
        Assert.Equal(3, reader.ReadUInt16());
        await Assert.ThrowsAsync<McpException>(() => new DocumentTools(_studio).Export(path, "ico", ico_sizes: [300]));
    }

    [Fact]
    public async Task Export_ReportsBakedLoopLength()
    {
        var canvas = new CanvasTools(_studio);
        await canvas.SetPalette(["#FF0000", "#00FF00", "#0000FF"]);
        await canvas.AddColorCycle(0, 2, step_ms: 100);
        string result = await new DocumentTools(_studio).Export(Path.Combine(_dir, "c.gif"), "gif", bake_cycles: true);
        Assert.Contains("loop 300 ms, 3 image(s) (colour cycling baked)", result);
    }
}
