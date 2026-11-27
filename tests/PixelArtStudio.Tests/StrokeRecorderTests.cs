using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public class StrokeRecorderTests
{
    private const uint Red = 0xFFFF0000;

    /// <summary>A 200x150 sprite (several tiles, partial edge tiles) with a pattern on its cel.</summary>
    private static SpriteDocument CreatePatterned()
    {
        var doc = SpriteDocument.Create(200, 150);
        var cel = doc.GetCel(0, 0);
        for (int y = 0; y < cel.Height; y++)
        for (int x = 0; x < cel.Width; x++)
            if ((x / 7 + y / 5) % 3 == 0) cel.Set(x, y, 0xFF00FF00);
        return doc;
    }

    /// <summary>Runs <paramref name="draw"/> once through a recorder and checks the result matches a whole-cel copy.</summary>
    private static void AssertMatchesWholeClone(Action<PixelBuffer, PaintOptions> draw, PaintOptions options)
    {
        var doc = CreatePatterned();
        var cel = doc.GetCel(0, 0);
        var before = cel.Clone();
        var recorder = new StrokeRecorder(cel);

        draw(cel, options with { Recorder = recorder });
        var after = cel.Clone();
        var edit = CelEdit.FromRecorder("Stroke", 0, 0, recorder);
        var reference = new CelEdit("Stroke", 0, 0, before, cel);

        Assert.False(edit.IsEmpty);
        Assert.Equal(reference.Bounds, edit.Bounds);
        edit.Undo(doc);
        Assert.True(before.ContentEquals(doc.GetCel(0, 0)));
        edit.Redo(doc);
        Assert.True(after.ContentEquals(doc.GetCel(0, 0)));
    }

    [Fact]
    public void Recorder_Line_MatchesWholeCloneEdit()
    {
        AssertMatchesWholeClone((cel, o) => Raster.Line(cel, 3, 140, 190, 10, Red, o),
            new PaintOptions(BrushSize: 3, MirrorX: true, MirrorY: true));
    }

    [Fact]
    public void Recorder_FillWithMirrors_MatchesWholeCloneEdit()
    {
        AssertMatchesWholeClone((cel, o) => Raster.FloodFill(cel, 1, 1, Red, contiguous: true, o),
            new PaintOptions(MirrorX: true));
        AssertMatchesWholeClone((cel, o) => Raster.FloodFill(cel, 10, 10, Red, contiguous: false, o),
            new PaintOptions(Clip: new RectI(10, 10, 100, 70)));
    }

    [Fact]
    public void Recorder_Restore_PutsBackTheOriginalAndKeepsItSaved()
    {
        var doc = CreatePatterned();
        var cel = doc.GetCel(0, 0);
        var before = cel.Clone();
        var recorder = new StrokeRecorder(cel);
        var options = new PaintOptions(Recorder: recorder);

        Raster.Rectangle(cel, 0, 0, 150, 100, Red, filled: true, options);
        recorder.Restore();
        Assert.True(before.ContentEquals(cel));

        // Draw a smaller shape: the edit still undoes to the original.
        Raster.Rectangle(cel, 5, 5, 20, 20, Red, filled: true, options);
        var edit = CelEdit.FromRecorder("Shape", 0, 0, recorder);
        Assert.Equal(new CelEdit("Shape", 0, 0, before, cel).Bounds, edit.Bounds);
        edit.Undo(doc);
        Assert.True(before.ContentEquals(cel));
    }

    [Fact]
    public void Recorder_NoChange_GivesEmptyEdit()
    {
        var cel = new PixelBuffer(100, 100);
        var recorder = new StrokeRecorder(cel);
        recorder.Touch(cel.Bounds);
        Assert.True(CelEdit.FromRecorder("Nothing", 0, 0, recorder).IsEmpty);
        Assert.Equal(cel.Bounds, recorder.TouchedBounds);
    }

    [Fact]
    public void Recorder_IgnoresWritesToOtherBuffers()
    {
        var cel = new PixelBuffer(10, 10);
        var scratch = new PixelBuffer(10, 10);
        var recorder = new StrokeRecorder(cel);

        Raster.Plot(scratch, 1, 1, Red, new PaintOptions(Recorder: recorder));

        Assert.Null(recorder.TouchedBounds);
        Assert.Equal(Red, scratch.Get(1, 1));
    }
}
