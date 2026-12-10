using ModelContextProtocol;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

public class CopyFramesTests
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF, Green = 0xFF00FF00, Yellow = 0xFFFFFF00;

    /// <summary>A sprite of <paramref name="count"/> frames, each with a different pixel at (0, 0) and its own duration.</summary>
    private static FakeStudio Animation(int count)
    {
        var studio = new FakeStudio(8, 8);
        uint[] colours = [Red, Blue, Green, Yellow, 0xFFFF00FF, 0xFF00FFFF];
        for (int i = 0; i < count; i++)
        {
            if (i > 0) new FrameTools(studio).AddFrame(after: i - 1).Wait();
            studio.Document.GetCel(i, 0).Set(0, 0, colours[i]);
            studio.Document.Frames[i].DurationMs = 100 + i * 10;
        }
        return studio;
    }

    [Fact]
    public async Task Insert_RepeatsTheRangeWithCopiedPixelsAndDurations()
    {
        var studio = Animation(4);

        string reply = await new FrameTools(studio).CopyFrames(first: 0, last: 3, times: 4);

        var doc = studio.Document;
        Assert.Equal(20, doc.Frames.Count);
        Assert.Contains("new frames 4-19", reply);
        foreach (int copy in new[] { 4, 8, 12, 16 })
            Assert.Equal(doc.GetCel(0, 0).Pixels, doc.GetCel(copy, 0).Pixels);
        for (int i = 0; i < 20; i++)
            Assert.Equal(100 + (i % 4) * 10, doc.Frames[i].DurationMs);

        studio.Undo();
        Assert.Equal(4, studio.Document.Frames.Count);
    }

    [Fact]
    public async Task LayersFilterLeavesTheOthersBlank()
    {
        var studio = Animation(1);
        studio.Document.AddLayer(0);
        studio.Document.GetCel(0, 1).Set(0, 0, Blue);

        await new FrameTools(studio).CopyFrames(first: 0, layers: [0]);

        var doc = studio.Document;
        Assert.Equal(Red, doc.GetCel(1, 0).Get(0, 0));
        Assert.True(doc.GetCel(1, 1).IsTransparent());
        Assert.Equal(Blue, doc.GetCel(0, 1).Get(0, 0));   // the source keeps its layer 1
    }

    [Fact]
    public async Task Overwrite_ReplacesTheTargetFramesAndExtendsWhenTheyRunOut()
    {
        var studio = Animation(4);

        await new FrameTools(studio).CopyFrames(first: 0, last: 1, to: 3, times: 2, insert: false);

        var doc = studio.Document;
        Assert.Equal(7, doc.Frames.Count);
        Assert.Equal(Red, doc.GetCel(3, 0).Get(0, 0));     // frame 3 now holds a copy of frame 0
        Assert.Equal(Blue, doc.GetCel(4, 0).Get(0, 0));    // appended: a copy of frame 1
        Assert.Equal(Red, doc.GetCel(5, 0).Get(0, 0));
        Assert.Equal(Blue, doc.GetCel(6, 0).Get(0, 0));
        Assert.Equal(Green, doc.GetCel(2, 0).Get(0, 0));   // before the target: untouched
    }

    [Fact]
    public async Task InsertBeforeATag_ShiftsTheTag()
    {
        var studio = Animation(4);
        studio.Document.Tags.Add(new FrameTag("walk", 2, 3));

        await new FrameTools(studio).CopyFrames(first: 0, to: 1);

        var tag = Assert.Single(studio.Document.Tags);
        Assert.Equal((3, 4), (tag.First, tag.Last));
    }

    [Fact]
    public async Task OutOfRangeOrTooManyFramesThrow()
    {
        var studio = Animation(4);
        var frames = new FrameTools(studio);
        int historyBefore = studio.History.Count;

        await Assert.ThrowsAsync<McpException>(() => frames.CopyFrames(first: 9));
        await Assert.ThrowsAsync<McpException>(() => frames.CopyFrames(first: 3, last: 1));
        await Assert.ThrowsAsync<McpException>(() => frames.CopyFrames(first: 0, last: 3, times: 0));
        await Assert.ThrowsAsync<McpException>(() => frames.CopyFrames(first: 0, last: 3, times: 70));   // 280 > 256
        Assert.Equal(4, studio.Document.Frames.Count);
        Assert.Equal(historyBefore, studio.History.Count);
    }
}
