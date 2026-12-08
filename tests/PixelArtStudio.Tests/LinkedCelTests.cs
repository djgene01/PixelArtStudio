using PixelArtStudio.Core.History;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public class LinkedCelTests
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF;

    /// <summary>4x3, two layers, three frames; layer 0 is one cel linked over all frames with red at (0, 0).</summary>
    private static SpriteDocument CreateLinked()
    {
        var doc = SpriteDocument.Create(4, 3);
        doc.AddLayer(0, "Top");
        doc.AddFrame(0);
        doc.AddFrame(1);
        doc.GetCel(0, 0).Set(0, 0, Red);
        doc.LinkCels(0, 0, 2);
        return doc;
    }

    private static void AssertLinked(SpriteDocument doc)
    {
        Assert.Same(doc.GetCel(0, 0), doc.GetCel(1, 0));
        Assert.Same(doc.GetCel(0, 0), doc.GetCel(2, 0));
        Assert.NotSame(doc.GetCel(0, 1), doc.GetCel(1, 1));
    }

    [Fact]
    public void LinkCels_SharesOneCelAndCountsItOnce()
    {
        var doc = CreateLinked();
        AssertLinked(doc);
        Assert.True(doc.IsLinked(1, 0));
        Assert.False(doc.IsLinked(1, 1));
        Assert.Equal(3, doc.LinkCount(2, 0));
        Assert.Equal([0, 1, 2], doc.FramesSharing(1, 0));
        Assert.Equal(4, doc.DistinctCels().Count());

        Assert.True(doc.UnlinkCel(1, 0));
        Assert.NotSame(doc.GetCel(0, 0), doc.GetCel(1, 0));
        Assert.Equal(Red, doc.GetCel(1, 0).Get(0, 0));
        Assert.False(doc.UnlinkCel(1, 0));
    }

    [Fact]
    public void Links_SurviveCloneResizeAndRotate()
    {
        var doc = CreateLinked();
        var copy = doc.Clone();
        AssertLinked(copy);
        Assert.NotSame(doc.GetCel(0, 0), copy.GetCel(0, 0));

        doc.Resize(6, 5, Anchor.TopLeft);
        AssertLinked(doc);
        doc.Rotate90(clockwise: true);
        AssertLinked(doc);
        Assert.Equal((5, 6), (doc.Width, doc.Height));
        Assert.Equal(Red, doc.GetCel(2, 0).Get(4, 0));
    }

    [Fact]
    public void Links_SurviveSnapshotUndoRedo()
    {
        var doc = SpriteDocument.Create(4, 3);
        doc.AddFrame(0);
        var before = doc.Clone();
        doc.LinkCels(0, 0, 1);
        var snapshot = DocumentSnapshot.Capture("Link", before, doc);

        snapshot.Undo(doc);
        Assert.False(doc.IsLinked(0, 0));
        snapshot.Redo(doc);
        Assert.True(doc.IsLinked(0, 0));
    }

    [Fact]
    public void Snapshot_OfUnlinkKeepsCelsSeparate()
    {
        // Before: linked. After: unlinked but with equal pixels. The snapshot must not reuse one cel for both.
        var doc = CreateLinked();
        var before = doc.Clone();
        doc.UnlinkCel(1, 0);
        var snapshot = DocumentSnapshot.Capture("Unlink", before, doc);

        snapshot.Undo(doc);
        Assert.True(doc.IsLinked(1, 0));
        snapshot.Redo(doc);
        Assert.False(doc.IsLinked(1, 0));
        Assert.True(doc.IsLinked(2, 0));
    }

    [Fact]
    public void Flip_ChangesASharedCelOnce()
    {
        var doc = CreateLinked();
        doc.FlipHorizontal();
        Assert.Equal(Red, doc.GetCel(1, 0).Get(3, 0));
        doc.FlipVertical();
        Assert.Equal(Red, doc.GetCel(2, 0).Get(3, 2));
        Assert.Equal(1, doc.ReplaceColor(Red, Blue));   // one shared pixel, changed and counted once
    }

    [Fact]
    public void MergeDown_WithSharedLowerCel_MergesPerFrame()
    {
        var doc = CreateLinked();
        doc.GetCel(0, 1).Set(1, 0, Blue);
        doc.GetCel(1, 1).Set(2, 0, Green);
        doc.LinkCels(1, 1, 2);   // frames 1 and 2 of the top layer share one cel

        Assert.True(doc.MergeDown(1));

        Assert.Single(doc.Layers);
        Assert.Equal((Red, Blue, 0u), (doc.GetCel(0, 0).Get(0, 0), doc.GetCel(0, 0).Get(1, 0), doc.GetCel(0, 0).Get(2, 0)));
        Assert.Equal((Red, 0u, Green), (doc.GetCel(1, 0).Get(0, 0), doc.GetCel(1, 0).Get(1, 0), doc.GetCel(1, 0).Get(2, 0)));
        Assert.Same(doc.GetCel(1, 0), doc.GetCel(2, 0));       // same pair, merged once and still linked
        Assert.NotSame(doc.GetCel(0, 0), doc.GetCel(1, 0));
    }

    [Fact]
    public void AddLinkedFrame_SharesEveryCel_DuplicateFrameCopies()
    {
        var doc = CreateLinked();
        int linked = doc.AddLinkedFrame(0);
        Assert.Equal(1, linked);
        Assert.Same(doc.GetCel(0, 1), doc.GetCel(1, 1));

        int copy = doc.DuplicateFrame(0);
        Assert.NotSame(doc.GetCel(0, 0), doc.GetCel(copy, 0));
        Assert.True(doc.FitsBudgetWith(2));
    }

    [Fact]
    public void DuplicateLayer_KeepsTheLinkPattern()
    {
        var doc = CreateLinked();
        int index = doc.DuplicateLayer(0);
        Assert.Same(doc.GetCel(0, index), doc.GetCel(2, index));
        Assert.NotSame(doc.GetCel(0, 0), doc.GetCel(0, index));
    }

    [Fact]
    public void Links_RoundTripThroughProjectFile()
    {
        var doc = CreateLinked();
        using var stream = new MemoryStream();
        ProjectFile.Write(doc, stream);

        stream.Position = 0;
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.NotNull(zip.GetEntry("f0_l0.png"));
            Assert.Null(zip.GetEntry("f1_l0.png"));
            Assert.NotNull(zip.GetEntry("f1_l1.png"));
        }

        stream.Position = 0;
        var loaded = ProjectFile.Read(stream);
        AssertLinked(loaded);
        Assert.Equal(Red, loaded.GetCel(2, 0).Get(0, 0));
    }

    [Fact]
    public void AddReferenceLayer_FitsCentresAndLinks()
    {
        var doc = SpriteDocument.Create(8, 4);
        doc.AddFrame(0);
        var image = new PixelBuffer(2, 2);
        image.Clear(Red);

        int index = doc.AddReferenceLayer(image);

        var layer = doc.Layers[index];
        Assert.Equal((1, true, true, 0.5), (index, layer.IsReference, layer.Locked, layer.Opacity));
        Assert.Same(doc.GetCel(0, index), doc.GetCel(1, index));
        var cel = doc.GetCel(0, index);
        Assert.Equal((0u, Red, Red, 0u), (cel.Get(1, 0), cel.Get(2, 0), cel.Get(5, 3), cel.Get(6, 0)));   // 4x4, centred
    }

    [Fact]
    public void TweenLayer_MovesAcrossFrames()
    {
        var doc = SpriteDocument.Create(20, 4);
        for (int i = 0; i < 4; i++) doc.AddFrame(i);
        doc.GetCel(0, 0).Set(0, 0, Red);
        doc.LinkCels(0, 0, 4);

        doc.TweenLayer(0, 0, 4, dx: 8, dy: 2, Easing.Linear);

        Assert.Equal(Red, doc.GetCel(0, 0).Get(0, 0));
        Assert.Equal(Red, doc.GetCel(1, 0).Get(2, 1));   // 8 * 1/4 = 2, 2 * 1/4 = 0.5 rounds to 1
        Assert.Equal(Red, doc.GetCel(2, 0).Get(4, 1));
        Assert.Equal(Red, doc.GetCel(4, 0).Get(8, 2));
        Assert.False(doc.IsLinked(1, 0));

        doc.TweenLayer(0, 0, 4, dx: 8, dy: 0, Easing.EaseInOut);
        Assert.Equal(Red, doc.GetCel(1, 0).Get(1, 0));   // ease(0.25) = 0.15625 -> 1.25 -> 1
        Assert.Equal(Red, doc.GetCel(2, 0).Get(4, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.TweenLayer(0, 2, 2, 1, 1, Easing.Linear));
    }
}
