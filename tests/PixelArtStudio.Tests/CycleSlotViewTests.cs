using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

public sealed class CycleSlotViewTests
{
    private static readonly uint[] Ramp = [0xFF000000, 0xFF404040, 0xFF808080, 0xFFC0C0C0, 0xFFFFFFFF];

    private static Palette RampPalette(params uint[] extra)
    {
        var palette = new Palette();
        palette.Colors.Clear();
        palette.Colors.AddRange(Ramp);
        palette.Colors.AddRange(extra);
        return palette;
    }

    [Fact]
    public void SlotOf_FollowsTheFirstClaimRuleOfMap()
    {
        // Slot 5 repeats slot 1's colour: cycle 0 claims it first, as Map does.
        var palette = RampPalette(0xFF404040, 0xFF112233);
        ColorCycle[] cycles =
        [
            new() { First = 0, Last = 4 },
            new() { First = 5, Last = 6 },
        ];
        var lookup = ColorCycleMap.BuildSlotLookup(palette, cycles);
        Assert.Equal(0 << 8 | 1, lookup.SlotOf(0xFF404040));
        Assert.Equal(1 << 8 | 1, lookup.SlotOf(0xFF112233));
        Assert.Equal(-1, lookup.SlotOf(0xFF123456));
        Assert.Equal(-1, lookup.SlotOf(0));

        var map = ColorCycleMap.Build(palette, cycles, [1, 1])!;
        Assert.Equal(Ramp[0], map.Map(0xFF404040));   // cycle 0's slot 1 after one step
    }

    [Fact]
    public void SlotOf_SkipsDisabledCycles()
    {
        var lookup = ColorCycleMap.BuildSlotLookup(RampPalette(), [new ColorCycle { First = 0, Last = 4, Enabled = false }]);
        Assert.True(lookup.IsEmpty);
        Assert.Equal(0, lookup.LengthOf(0));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SourceSlot_MatchesBuild(bool reverse, bool pingPong)
    {
        var palette = RampPalette();
        var cycle = new ColorCycle { First = 0, Last = 4, StepMs = 100, Reverse = reverse, PingPong = pingPong };
        for (long t = 0; t < 1600; t += 100)
        {
            int[] steps = ColorCycleMap.StepsAt(palette, [cycle], t);
            var map = ColorCycleMap.Build(palette, [cycle], steps);
            for (int k = 0; k < 5; k++)
            {
                uint expected = Ramp[ColorCycleMap.SourceSlot(cycle, k, steps[0])];
                Assert.Equal(expected, map?.Map(Ramp[k]) ?? Ramp[k]);
            }
        }
    }

    private static SpriteDocument Scene()
    {
        var doc = new FakeStudio(4, 2).Document;
        doc.Palette.Colors.Clear();
        doc.Palette.Colors.AddRange(RampPalette(0xFFFF0000).Colors);
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 4 });
        var cel = doc.GetCel(0, 0);
        cel.Set(0, 0, Ramp[0]);
        cel.Set(1, 0, Ramp[2]);
        cel.Set(2, 0, Ramp[4]);
        cel.Set(3, 0, 0xFFFF0000);
        return doc;
    }

    [Fact]
    public void SlotOverlay_MarksCyclePixelsAndDimsTheRest()
    {
        var doc = Scene();
        var lookup = ColorCycleMap.BuildSlotLookup(doc.Palette, doc.Cycles);
        var region = new RectI(0, 0, doc.Width, doc.Height);

        var marks = Compositor.SlotOverlay(doc, 0, region, lookup, perSlotHue: false);
        Assert.Equal((4, 2), (marks.Width, marks.Height));
        for (int x = 0; x < 3; x++) Assert.Equal(0xFF000000 | Compositor.SlotMark, marks.Get(x, 0));
        uint dim = marks.Get(3, 0);
        Assert.Equal(0xFFu, dim >> 24);
        Assert.True((dim & 0xFF) < 0x40 && ((dim >> 16) & 0xFF) == (dim & 0xFF));   // dark grey
        Assert.Equal(0u, marks.Get(0, 1));   // transparent stays transparent

        var hues = Compositor.SlotOverlay(doc, 0, region, lookup);
        Assert.Equal(3, new[] { hues.Get(0, 0), hues.Get(1, 0), hues.Get(2, 0) }.Distinct().Count());

        var filtered = Compositor.SlotOverlay(doc, 0, region, lookup, cycleFilter: 1);
        Assert.NotEqual(0xFF000000 | Compositor.SlotMark, filtered.Get(0, 0));
        Assert.Equal(Ramp[2], doc.GetCel(0, 0).Get(1, 0));   // the document is untouched
    }

    [Fact]
    public async Task ViewFrame_SlotsOverlayCountsPixels()
    {
        var studio = new FakeStudio(4, 2);
        var canvas = new CanvasTools(studio);
        await canvas.SetPalette(["#000000", "#404040", "#808080", "#FF0000"]);
        await canvas.AddColorCycle(0, 2);
        await new DrawingTools(studio).Draw(
        [
            new DrawOp { Type = "pixels", Color = "#000000", Points = [[0, 0], [1, 0]] },
            new DrawOp { Type = "pixels", Color = "#808080", Points = [[2, 0]] },
            new DrawOp { Type = "pixels", Color = "#FF0000", Points = [[3, 0]] },
        ]);

        var blocks = (await new ViewTools(studio).ViewFrame(scale: 1, overlay: "slots", swatch_strip: true)).ToList();
        string text = Assert.Single(blocks.OfType<TextContentBlock>()).Text;
        Assert.Contains("3 px (slots 0: 2, 1: 0, 2: 1)", text);
        var image = ImageImporter.LoadPixels(new MemoryStream(Assert.Single(blocks.OfType<ImageContentBlock>()).DecodedData.ToArray()));
        Assert.Equal(0xFF000000 | Compositor.SlotMark, image.Get(0, 0));
        Assert.Equal(2 + ViewTools.SwatchSize, image.Height);   // one swatch row appended

        var state = await new DocumentTools(studio).GetState();
        Assert.Contains("\"pixels_in_cycle\":3", state);
    }
}
