using System.Text.Json;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public sealed class CycleInterpolationTests : IDisposable
{
    private static readonly uint[] Ramp = [0xFF000000, 0xFF404040, 0xFF808080, 0xFFC0C0C0, 0xFFFFFFFF];

    private readonly string _dir = Directory.CreateTempSubdirectory("pxs-interp-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Palette RampPalette()
    {
        var palette = new Palette();
        palette.Colors.Clear();
        palette.Colors.AddRange(Ramp);
        return palette;
    }

    private static ColorCycle Cycle(CycleInterpolation mode, int subSteps = 4, bool pingPong = false) => new()
    {
        First = 0, Last = 4, StepMs = 100, Interpolation = mode, SubSteps = subSteps, PingPong = pingPong,
    };

    [Fact]
    public void StepMode_MatchesWholeSteps()
    {
        var c = Cycle(CycleInterpolation.Step);
        c.Offset = 2;
        for (long t = 0; t < 2000; t += 7)
            Assert.Equal(c.RotationAt(t / c.StepMs), c.PhaseAt(t));
    }

    [Fact]
    public void SubSteps_ChangeEveryQuarterStep()
    {
        var palette = RampPalette();
        ColorCycle[] cycles = [Cycle(CycleInterpolation.Dither)];
        int[] previous = ColorCycleMap.StepsAt(palette, cycles, 0);
        var changes = new List<long>();
        for (long t = 1; t <= 200; t++)
        {
            var steps = ColorCycleMap.StepsAt(palette, cycles, t);
            if (!steps.SequenceEqual(previous)) changes.Add(t);
            previous = steps;
        }
        Assert.Equal([25L, 50, 75, 100, 125, 150, 175, 200], changes);
    }

    [Fact]
    public void Blend_HalfwayGivesTheChannelMidpoint()
    {
        var map = ColorCycleMap.Build(RampPalette(), [Cycle(CycleInterpolation.Blend)], [2])!;
        // Slot 1 shows slot 1 at rotation 0 and slot 0 at rotation 1: halfway between 0x40 and 0x00.
        Assert.Equal(0xFF202020u, map.Map(Ramp[1]));
        Assert.False(map.NeedsPosition);
    }

    [Fact]
    public void Dither_HalfwayFlipsHalfOfEachTile_PaletteOnly()
    {
        var map = ColorCycleMap.Build(RampPalette(), [Cycle(CycleInterpolation.Dither)], [2])!;
        Assert.True(map.NeedsPosition);
        int flipped = 0;
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
        {
            uint shown = map.MapAt(Ramp[1], x, y);
            Assert.Contains(shown, Ramp);
            if (shown == Ramp[0]) flipped++;
            else Assert.Equal(Ramp[1], shown);
        }
        Assert.Equal(8, flipped);
    }

    [Fact]
    public void Dither_OnAWholeStepEqualsStepMode()
    {
        var palette = RampPalette();
        var dither = ColorCycleMap.Build(palette, [Cycle(CycleInterpolation.Dither)], [8])!;
        var step = ColorCycleMap.Build(palette, [Cycle(CycleInterpolation.Step)], [2])!;
        Assert.False(dither.NeedsPosition);
        foreach (uint c in Ramp)
            Assert.Equal(step.Map(c), dither.MapAt(c, 1, 2));
    }

    [Fact]
    public void PingPong_BlendsTowardsTheRightNeighbourOnTheWayBack()
    {
        var c = Cycle(CycleInterpolation.Blend, pingPong: true);
        // Period 8 steps = 800 ms; at 450 ms the cycle is halfway back from rotation 4 to rotation 3.
        Assert.Equal(14, c.PhaseAt(450));
        var forward = ColorCycleMap.Build(RampPalette(), [c], [c.PhaseAt(350)])!;
        var back = ColorCycleMap.Build(RampPalette(), [c], [c.PhaseAt(450)])!;
        Assert.Equal(forward.Map(Ramp[0]), back.Map(Ramp[0]));
    }

    [Fact]
    public void StepOnlyMaps_DoNotNeedPositions()
    {
        var map = ColorCycleMap.Build(RampPalette(), [Cycle(CycleInterpolation.Step)], [1])!;
        Assert.False(map.NeedsPosition);
    }

    [Fact]
    public void Compositor_DitherUsesCanvasPositions()
    {
        var doc = SpriteDocument.Create(4, 4);
        doc.Palette = RampPalette();
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
            doc.GetCel(0, 0).Set(x, y, Ramp[1]);
        doc.Cycles.Add(Cycle(CycleInterpolation.Dither));
        var image = Compositor.Flatten(doc, 0, cycle: ColorCycleMap.Build(doc.Palette, doc.Cycles, 50));
        Assert.Equal(8, image.Pixels.Count(p => p == Ramp[0]));
        Assert.Equal(8, image.Pixels.Count(p => p == Ramp[1]));
    }

    [Fact]
    public void Timeline_HasFourTimesTheSegments_AndIsCapped()
    {
        var doc = SpriteDocument.Create(2, 2);
        doc.Palette = RampPalette();
        doc.Cycles.Add(Cycle(CycleInterpolation.Dither));
        var segments = CycleTimeline.Build(doc, 0, 0, out bool truncated);
        Assert.False(truncated);
        Assert.Equal(20, segments.Count);
        Assert.All(segments, s => Assert.Equal(25, s.DurationMs));

        doc.Cycles[0].StepMs = 2000;
        doc.Cycles[0].SubSteps = 16;
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 2, StepMs = 30, Interpolation = CycleInterpolation.Blend, SubSteps = 16 });
        var capped = CycleTimeline.Build(doc, 0, 0, out truncated);
        Assert.True(truncated);
        Assert.Equal(CycleTimeline.MaxSegments, capped.Count);
    }

    private static int ManifestVersion(string path)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        using var stream = zip.GetEntry("manifest.json")!.Open();
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.GetProperty("version").GetInt32();
    }

    [Fact]
    public void ProjectFile_RoundTripsInterpolation_AsVersion4()
    {
        var doc = SpriteDocument.Create(4, 4);
        doc.Palette = RampPalette();
        doc.Cycles.Add(Cycle(CycleInterpolation.Dither, subSteps: 6));
        string path = Path.Combine(_dir, "dither.pxs");
        ProjectFile.Save(doc, path);

        Assert.Equal(4, ManifestVersion(path));
        var cycle = ProjectFile.Load(path).Cycles.Single();
        Assert.Equal((CycleInterpolation.Dither, 6), (cycle.Interpolation, cycle.SubSteps));
    }

    [Fact]
    public void ProjectFile_StepOnlyCyclesKeepTheirVersion()
    {
        var doc = SpriteDocument.Create(4, 4);
        doc.Palette = RampPalette();
        doc.Cycles.Add(Cycle(CycleInterpolation.Step, subSteps: 9));
        string path = Path.Combine(_dir, "step.pxs");
        ProjectFile.Save(doc, path);
        Assert.Equal(2, ManifestVersion(path));

        doc.Cycles[0].PingPong = true;
        ProjectFile.Save(doc, path);
        Assert.Equal(3, ManifestVersion(path));
        var cycle = ProjectFile.Load(path).Cycles.Single();
        // A step cycle keeps a non-default sub-step count, so switching back to blend or dither restores it.
        Assert.Equal((CycleInterpolation.Step, 9), (cycle.Interpolation, cycle.SubSteps));
    }

    [Fact]
    public void Clone_CopiesInterpolation()
    {
        var clone = Cycle(CycleInterpolation.Blend, subSteps: 12).Clone();
        Assert.Equal((CycleInterpolation.Blend, 12), (clone.Interpolation, clone.SubSteps));
        Assert.Equal(16, new ColorCycle { SubSteps = 99 }.SubSteps);
    }
}
