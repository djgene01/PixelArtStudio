using ModelContextProtocol;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>Flow-field cycle fill: arrival times along guides, the Flow gradient shape and the flow_fill tool.</summary>
public class FlowFieldTests
{
    private static readonly uint[] Ramp = [0xFF000010, 0xFF000020, 0xFF000030, 0xFF000040, 0xFF000050];

    private static FlowField Field(double bandLength = 12, double jitter = 0, int seed = 0, params (double X, double Y)[][] guides) =>
        new(guides.Select(g => new FlowGuide(g)).ToList(), bandLength, jitter, seed);

    private static bool[] Full(int width, int height) => Enumerable.Repeat(true, width * height).ToArray();

    [Fact]
    public void Strip_ArrivalTimeIsTheDistanceDownTheGuide()
    {
        var field = Field(guides: [[(0, 0), (0, 19)]]);
        var time = field.ArrivalTimes(Full(1, 20), new RectI(0, 0, 1, 20));
        for (int y = 0; y < 20; y++) Assert.Equal(y, time[y], 6);
    }

    [Fact]
    public void Strip_SlotsRepeatEveryBandLength()
    {
        var cel = new PixelBuffer(1, 20);
        var options = new GradientOptions(GradientShape.Flow, DitherKind.None, Field: Field(10, guides: [[(0, 0), (0, 19)]]));
        Assert.NotNull(Gradient.Fill(cel, Ramp, 0, 0, 0, 0, options));
        for (int y = 0; y < 20; y++) Assert.Equal(Ramp[y / 2 % 5], cel.Get(0, y));
    }

    [Fact]
    public void ManySegmentsOverABigRegion_AreRefusedBeforeTheWork()
    {
        var zigzag = Enumerable.Range(0, 1000).Select(i => ((double)i * 2, (double)(i % 2 == 0 ? 0 : 40))).ToArray();
        var field = Field(guides: [zigzag]);
        Assert.True((long)2048 * 2048 * 999 > FlowField.MaxWork);
        Assert.Throws<ArgumentException>(() => field.ArrivalTimes(Full(2048, 2048), new RectI(0, 0, 2048, 2048)));
    }

    [Fact]
    public void ReversedStroke_ReversesTheOrder()
    {
        var time = Field(guides: [[(0, 19), (0, 0)]]).ArrivalTimes(Full(1, 20), new RectI(0, 0, 1, 20));
        for (int y = 0; y < 20; y++) Assert.Equal(19 - y, time[y], 6);
    }

    [Fact]
    public void FasterGuide_ArrivesSooner()
    {
        var field = new FlowField([new FlowGuide([(0, 0), (0, 19)], Speed: 2)]);
        var time = field.ArrivalTimes(Full(1, 20), new RectI(0, 0, 1, 20));
        Assert.Equal(9.5, time[19], 6);
    }

    [Fact]
    public void WideStream_BandsLieStraightAcrossTheFlow()
    {
        var time = Field(guides: [[(4, 0), (4, 29)]]).ArrivalTimes(Full(9, 30), new RectI(0, 0, 9, 30));
        for (int y = 0; y < 30; y++)
        for (int x = 0; x < 9; x++)
            Assert.Equal(y, time[y * 9 + x], 6);
    }

    [Fact]
    public void LShape_MonotonicThroughTheCornerAndConstantAcrossEachArm()
    {
        // A 9-wide fall (x 0-8, y 0-20) turning right into a 9-high river (y 12-20, x 0-40).
        const int W = 41, H = 21;
        var mask = new bool[W * H];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
            mask[y * W + x] = x <= 8 || y >= 12;
        var time = Field(guides: [[(4, 0), (4, 16), (40, 16)]]).ArrivalTimes(mask, new RectI(0, 0, W, H));
        double T(int x, int y) => time[y * W + x];

        var path = Enumerable.Range(0, 17).Select(y => T(4, y)).Concat(Enumerable.Range(5, 36).Select(x => T(x, 16))).ToList();
        for (int i = 1; i < path.Count; i++) Assert.True(path[i] > path[i - 1], $"not increasing at step {i}");

        for (int y = 0; y < 8; y++)
        for (int x = 0; x <= 8; x++)
            Assert.Equal(T(4, y), T(x, y), 6);
        for (int x = 14; x < W; x++)
        for (int y = 12; y < H; y++)
            Assert.Equal(T(x, 16), T(x, y), 6);
        for (int i = 0; i < mask.Length; i++) Assert.Equal(!mask[i], double.IsNaN(time[i]));
    }

    [Fact]
    public void EdgeCost_AcrossTheFlowCostsMoreThanDownstream()
    {
        double down = FlowField.EdgeCost(0, 1, 0, 1, 1, 4);
        double across = FlowField.EdgeCost(1, 0, 0, 1, 1, 4);
        double up = FlowField.EdgeCost(0, -1, 0, 1, 1, 4);
        Assert.Equal(1, down, 9);
        Assert.True(across > down);
        Assert.True(up >= across);
    }

    [Fact]
    public void PastTheEndOfTheGuide_TheFlowCarriesOn()
    {
        var time = Field(guides: [[(0, 0), (0, 9)]]).ArrivalTimes(Full(1, 20), new RectI(0, 0, 1, 20));
        for (int y = 10; y < 20; y++) Assert.Equal(y, time[y], 6);
    }

    [Fact]
    public void Fill_TouchesOnlyTheMaskAndWritesOnlyRampColours()
    {
        var cel = new PixelBuffer(12, 12);
        for (int y = 2; y < 10; y++)
        for (int x = 3; x < 8; x++)
            cel.Set(x, y, 0xFFFF0000);
        var options = new GradientOptions(GradientShape.Flow, DitherKind.Bayer, Region: GradientRegion.Opaque,
            Field: Field(6, jitter: 1, guides: [[(5, 2), (5, 9)]]));
        var painted = Gradient.Fill(cel, Ramp, 0, 0, 0, 0, options, null, out int count);

        Assert.Equal(new RectI(3, 2, 5, 8), painted);
        Assert.Equal(40, count);
        for (int y = 0; y < 12; y++)
        for (int x = 0; x < 12; x++)
        {
            uint c = cel.Get(x, y);
            if (x is >= 3 and < 8 && y is >= 2 and < 10) Assert.Contains(c, Ramp);
            else Assert.Equal(0u, c);
        }
    }

    [Fact]
    public void Fill_IsDeterministic()
    {
        PixelBuffer Run()
        {
            var cel = new PixelBuffer(24, 24);
            var field = Field(8, jitter: 1.5, seed: 7, guides: [[(2, 2), (12, 20), (22, 4)], [(20, 20), (2, 22)]]);
            Gradient.Fill(cel, Ramp, 0, 0, 0, 0, new GradientOptions(GradientShape.Flow, Field: field));
            return cel;
        }
        Assert.Equal(Run().Pixels, Run().Pixels);
    }

    [Fact]
    public void FlowWithoutAField_PaintsNothing()
    {
        var cel = new PixelBuffer(4, 4);
        Assert.Null(Gradient.Fill(cel, Ramp, 0, 0, 3, 3, new GradientOptions(GradientShape.Flow)));
        Assert.All(cel.Pixels, p => Assert.Equal(0u, p));
    }

    [Fact]
    public void BadGuides_AreRefused()
    {
        Assert.Throws<ArgumentException>(() => new FlowField([]));
        Assert.Throws<ArgumentException>(() => new FlowField([new FlowGuide([(1, 1), (1, 1)])]));
        Assert.Throws<ArgumentException>(() => new FlowField([new FlowGuide([(0, 0), (1, 1)], Speed: 0)]));
        Assert.Throws<ArgumentException>(() => Field(0.5, guides: [[(0, 0), (1, 1)]]));
    }

    [Fact]
    public void Cycling_MovesColoursDownstream()
    {
        var doc = SpriteDocument.Create(1, 40);
        doc.Palette.Colors.Clear();
        doc.Palette.Colors.AddRange(Ramp);
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 4, StepMs = 100 });
        var options = new GradientOptions(GradientShape.Flow, DitherKind.None, Field: Field(10, guides: [[(0, 0), (0, 39)]]));
        Gradient.Fill(doc.GetCel(0, 0), Ramp, 0, 0, 0, 0, options);

        var before = Compositor.Flatten(doc, 0, cycle: ColorCycleMap.Build(doc.Palette, doc.Cycles, 0));
        var after = Compositor.Flatten(doc, 0, cycle: ColorCycleMap.Build(doc.Palette, doc.Cycles, 100));
        for (int y = 2; y < 40; y++) Assert.Equal(before.Get(0, y - 2), after.Get(0, y));
    }

    [Fact]
    public async Task FlowFillTool_OneUndoStepAndRefusals()
    {
        var studio = new FakeStudio(16, 16);
        var canvas = new CanvasTools(studio);
        await canvas.SetPalette(["#000000", "#102030", "#203040", "#304050", "#405060", "#506070"]);
        await canvas.AddColorCycle(1, 5);
        await new DrawingTools(studio).Draw([new DrawOp { Type = "rect", Color = "#000000", X0 = 4, Y0 = 0, X1 = 10, Y1 = 15, Filled = true }]);
        int steps = studio.History.Count;

        var art = new ArtTools(studio);
        string result = await art.FlowFill(0, [[7, 0, 7, 15]], band_length: 10);
        Assert.Contains("112 pixel(s)", result);
        Assert.Equal(steps + 1, studio.History.Count);
        var ramp = studio.Document.Palette.Range(1, 5);
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            uint c = studio.Document.GetCel(0, 0).Get(x, y);
            if (x is >= 4 and <= 10) Assert.Contains(c, ramp);
            else Assert.Equal(0u, c);
        }

        await Assert.ThrowsAsync<McpException>(() => art.FlowFill(3, [[7, 0, 7, 15]]));          // no such cycle
        await Assert.ThrowsAsync<McpException>(() => art.FlowFill(0, [[7, 0, 7]]));              // odd coordinates
        await Assert.ThrowsAsync<McpException>(() => art.FlowFill(0, [[7, 0, 7, 15]], speeds: [1, 2]));
        await Assert.ThrowsAsync<McpException>(() => art.GradientFill(0, 0, 1, 1, cycle: 0, shape: "flow"));
        await new LayerTools(studio).SetLayer(locked: true);
        await Assert.ThrowsAsync<McpException>(() => art.FlowFill(0, [[7, 0, 7, 15]]));
    }

    [Fact]
    public async Task ViewFlowField_ReturnsAnImageWithoutEditing()
    {
        var studio = new FakeStudio(16, 16);
        var blocks = (await new ArtTools(studio).ViewFlowField([[2, 2, 2, 14, 14, 14]])).ToList();
        Assert.Equal(2, blocks.Count);
        Assert.Equal(0, studio.History.Count);
    }
}
