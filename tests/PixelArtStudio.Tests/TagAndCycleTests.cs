using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public class TagAndCycleTests
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF, White = 0xFFFFFFFF;

    private static SpriteDocument WithFrames(int count)
    {
        var doc = SpriteDocument.Create(2, 2);
        for (int i = 1; i < count; i++) doc.AddFrame(i - 1);
        return doc;
    }

    [Fact]
    public void Tags_ShiftAndGrowWithFrameChanges()
    {
        var doc = WithFrames(5);
        var tag = new FrameTag("run", 1, 3);
        doc.Tags.Add(tag);

        doc.AddFrame(-1);                // new frame 0: the tag moves up
        Assert.Equal((2, 4), (tag.First, tag.Last));
        doc.AddFrame(4);                 // added after the tag's last frame: it joins the tag
        Assert.Equal((2, 5), (tag.First, tag.Last));
        doc.AddFrame(6);                 // after an untagged frame: no change
        Assert.Equal((2, 5), (tag.First, tag.Last));
        doc.DuplicateFrame(2);
        doc.AddLinkedFrame(3);
        Assert.Equal((2, 7), (tag.First, tag.Last));

        doc.DeleteFrame(0);
        Assert.Equal((1, 6), (tag.First, tag.Last));
        doc.MoveFrame(1, 8);             // moving keeps ranges by position
        Assert.Equal((1, 6), (tag.First, tag.Last));
        for (int i = 0; i < 5; i++) doc.DeleteFrame(1);
        Assert.Single(doc.Tags);
        Assert.Equal((1, 1), (tag.First, tag.Last));
        doc.DeleteFrame(1);
        Assert.Empty(doc.Tags);
    }

    [Fact]
    public void NormalizeTags_ClampsAndDropsDuplicates()
    {
        var doc = WithFrames(3);
        doc.Tags.Add(new FrameTag("a", 2, 9));
        doc.Tags.Add(new FrameTag("A", 0, 1));
        doc.Tags.Add(new FrameTag("gone", 5, 6));
        doc.NormalizeTags();

        var tag = Assert.Single(doc.Tags);
        Assert.Equal(("a", 2, 2), (tag.Name, tag.First, tag.Last));
    }

    private static SpriteDocument WithCycle(ColorCycle cycle, params uint[] colors)
    {
        var doc = SpriteDocument.Create(1, 1);
        doc.Palette = new Palette();
        doc.Palette.Colors.AddRange(colors);
        doc.Cycles.Add(cycle);
        return doc;
    }

    [Fact]
    public void PingPong_GoesThereAndBack()
    {
        var cycle = new ColorCycle { First = 0, Last = 3, StepMs = 100, PingPong = true };
        var doc = WithCycle(cycle, Red, Green, Blue, White);

        Assert.Equal(6, cycle.PeriodSteps);
        var steps = Enumerable.Range(0, 8).Select(i => ColorCycleMap.StepsAt(doc.Palette, doc.Cycles, i * 100)[0]);
        Assert.Equal([0, 1, 2, 3, 2, 1, 0, 1], steps);
        Assert.Equal(2, new ColorCycle { First = 0, Last = 1, PingPong = true }.PeriodSteps);
    }

    [Fact]
    public void Offset_StartsTheCycleLater()
    {
        var cycle = new ColorCycle { First = 0, Last = 3, StepMs = 100, Offset = 6 };   // wraps to 2
        var doc = WithCycle(cycle, Red, Green, Blue, White);

        Assert.Equal(2, ColorCycleMap.StepsAt(doc.Palette, doc.Cycles, 0)[0]);
        Assert.Equal(1, ColorCycleMap.StepsAt(doc.Palette, doc.Cycles, 300)[0]);
        Assert.NotNull(ColorCycleMap.Build(doc.Palette, doc.Cycles, 0));   // offset: already rotated at time 0
        cycle.Offset = -1;
        Assert.Equal(3, ColorCycleMap.StepsAt(doc.Palette, doc.Cycles, 0)[0]);
    }

    [Fact]
    public void Describe_ReportsLoopAndImages()
    {
        var cycle = new ColorCycle { First = 0, Last = 2, StepMs = 100 };
        var doc = WithCycle(cycle, Red, Green, Blue);
        Assert.Equal((300L, 3, false), CycleTimeline.Describe(doc, 0, 0));

        cycle.PingPong = true;   // period 4
        Assert.Equal((400L, 4, false), CycleTimeline.Describe(doc, 0, 0));

        doc.Cycles.Add(new ColorCycle { First = 0, Last = 1, StepMs = 9990 });
        doc.Cycles.Add(new ColorCycle { First = 1, Last = 2, StepMs = 9970 });
        var (full, images, truncated) = CycleTimeline.Describe(doc, 0, 0);
        Assert.True(truncated);
        Assert.True(full > CycleTimeline.MaxLoopMs);
        Assert.Equal(CycleTimeline.Build(doc, 0, 0, out _).Count, images);

        doc.Cycles.Clear();
        Assert.Equal((100L, 1, false), CycleTimeline.Describe(doc, 0, 0));
    }

    [Fact]
    public void CycleWarnings_FindRepeatsAndSharedColours()
    {
        var doc = WithCycle(new ColorCycle { Name = "Water", First = 0, Last = 2 }, Red, Green, Red, Blue);
        doc.Cycles.Add(new ColorCycle { Name = "Fire", First = 2, Last = 3 });

        var warnings = doc.CycleWarnings();

        Assert.Equal(2, warnings.Count);
        Assert.Contains("Water has #FF0000 in more than one slot", warnings[0].Message);
        Assert.Contains("#FF0000 is in both Water and Fire", warnings[1].Message);
        Assert.Equal((0, 1), (warnings[0].Cycle, warnings[1].Cycle));
        Assert.Empty(WithCycle(new ColorCycle { First = 0, Last = 1 }, Red, Green).CycleWarnings());
    }
}
