using System.IO.Compression;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>Wind rigs: the gust, bending a frond layer, baking frames and the MCP tools.</summary>
public class WindRigTests
{
    private const uint Stem = 0xFF206020, Leaf = 0xFF40A040;

    /// <summary>A 32x32 cel with a vertical stem from (16, 30) up to (16, 4) and short leaves every 4 px.</summary>
    private static PixelBuffer Frond()
    {
        var cel = new PixelBuffer(32, 32);
        for (int y = 4; y <= 30; y++) cel.Set(16, y, Stem);
        for (int y = 6; y <= 26; y += 4)
        {
            cel.Set(15, y, Leaf);
            cel.Set(17, y, Leaf);
            cel.Set(14, y - 1, Leaf);
            cel.Set(18, y - 1, Leaf);
        }
        return cel;
    }

    private static WindRig Rig(double amplitude = 0.4, double gain = 1, bool integer = false) => new()
    {
        Root = (16, 30),
        Bones = [new WindBone { Points = [(16, 30), (16, 22), (16, 13), (16, 4)], Gain = gain }],
        AmplitudeRad = amplitude,
        IntegerOffsets = integer,
    };

    private static int Opaque(PixelBuffer cel) => cel.Pixels.Count(p => p >> 24 != 0);

    [Fact]
    public void Gust_IsPeriodic()
    {
        for (double t = -500; t < 3000; t += 37.5)
            Assert.Equal(Warp.Gust(t, 1600), Warp.Gust(t + 1600, 1600), 9);
    }

    [Fact]
    public void ZeroAmplitude_LeavesTheCelUnchanged()
    {
        var cel = Frond();
        foreach (bool integer in new[] { false, true })
        foreach (double t in new[] { 0.0, 400, 1234 })
            Assert.True(Warp.BendCel(Rig(0, integer: integer), cel, t).ContentEquals(cel));
    }

    [Fact]
    public void TimeZero_IsTheRestPose_SoBakingAgainDoesNotCompound()
    {
        var cel = Frond();
        foreach (bool integer in new[] { false, true })
        {
            var rig = Rig(integer: integer);
            rig.Bones[0].Lag = 0.3;
            Assert.True(Warp.BendCel(rig, cel, 0).ContentEquals(cel));
            Assert.True(Warp.BendCel(rig, cel, 1600).ContentEquals(cel));
        }
    }

    [Fact]
    public void RootPixels_NeverMove()
    {
        var cel = Frond();
        for (double t = 0; t < 1600; t += 100)
        {
            var bent = Warp.BendCel(Rig(), cel, t);
            Assert.Equal(Stem, bent.Get(16, 30));
            Assert.Equal(Stem, bent.Get(16, 29));
        }
    }

    [Fact]
    public void Tip_MovesMoreThanMidBone()
    {
        var rig = Rig();
        double maxTip = 0, maxMid = 0;
        for (double t = 0; t < 1600; t += 50)
        {
            var joints = Warp.PoseAt(rig, t)[0];
            maxMid = Math.Max(maxMid, Math.Abs(joints[1].X - 16));
            maxTip = Math.Max(maxTip, Math.Abs(joints[3].X - 16));
        }
        Assert.True(maxTip > maxMid * 2, $"tip {maxTip}, mid {maxMid}");
        Assert.True(maxTip > 2);
    }

    [Fact]
    public void DifferentGains_GiveDifferentTips()
    {
        var a = Warp.PoseAt(Rig(gain: 1), 400)[0][^1];
        var b = Warp.PoseAt(Rig(gain: 2), 400)[0][^1];
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Bending_WritesOnlySourceColours_AndKeepsTheOpaqueCount()
    {
        var cel = Frond();
        var colours = cel.Pixels.Where(p => p != 0).ToHashSet();
        int count = Opaque(cel);
        foreach (bool integer in new[] { false, true })
        for (double t = 0; t < 1600; t += 200)
        {
            var bent = Warp.BendCel(Rig(integer: integer), cel, t);
            Assert.All(bent.Pixels.Where(p => p != 0), p => Assert.Contains(p, colours));
            Assert.True(Opaque(bent) >= count * 0.9 && Opaque(bent) <= count * 1.1, $"{integer} {t}: {Opaque(bent)} of {count}");
            Assert.False(bent.ContentEquals(cel) && t == 400);
        }
    }

    [Fact]
    public void Bend_IsDeterministic_AndLoops()
    {
        var cel = Frond();
        Assert.True(Warp.BendCel(Rig(), cel, 300).ContentEquals(Warp.BendCel(Rig(), cel, 300)));
        Assert.True(Warp.BendCel(Rig(), cel, 300).ContentEquals(Warp.BendCel(Rig(), cel, 1900)));
    }

    /// <summary>Three fronds fanning up from a shared root at (16, 30): left, middle and right, each with side leaves.</summary>
    private static (PixelBuffer Cel, WindRig Rig) Fan()
    {
        var cel = new PixelBuffer(32, 32);
        var tips = new[] { (4, 8), (16, 3), (28, 8) };
        var rig = new WindRig { Root = (16, 30), AmplitudeRad = 0.45 };
        foreach (var (tx, ty) in tips)
        {
            for (int i = 0; i <= 40; i++)
            {
                double u = i / 40.0;
                int x = (int)Math.Round(16 + (tx - 16) * u), y = (int)Math.Round(30 + (ty - 30) * u);
                cel.Set(x, y, Stem);
                if (i % 8 == 4 && i > 4) { cel.Set(x - 1, y - 1, Leaf); cel.Set(x + 1, y - 1, Leaf); }
            }
            rig.Bones.Add(new WindBone { Points = [(16, 30), ((16 + tx) / 2.0, (30 + ty) / 2.0), (tx, ty)] });
        }
        return (cel, rig);
    }

    [Fact]
    public void Fan_KeepsColoursAndCount_AndIsIdentityAtZeroAmplitude()
    {
        var (cel, rig) = Fan();
        var colours = cel.Pixels.Where(p => p != 0).ToHashSet();
        int count = Opaque(cel);
        foreach (bool integer in new[] { false, true })
        {
            rig.IntegerOffsets = integer;
            for (double t = 0; t < 1600; t += 160)
            {
                var bent = Warp.BendCel(rig, cel, t);
                Assert.All(bent.Pixels.Where(p => p != 0), p => Assert.Contains(p, colours));
                Assert.True(Opaque(bent) >= count * 0.9 && Opaque(bent) <= count * 1.1, $"{integer} {t}: {Opaque(bent)} of {count}");
                Assert.Equal(Stem, bent.Get(16, 30));
            }
            var still = rig.Clone();
            still.AmplitudeRad = 0;
            Assert.True(Warp.BendCel(still, cel, 700).ContentEquals(cel));
        }
    }

    [Fact]
    public void Fan_Preview()
    {
        var (cel, rig) = Fan();
        var path = Environment.GetEnvironmentVariable("WIND_PREVIEW");
        if (string.IsNullOrEmpty(path)) return;
        var sheet = new PixelBuffer(32 * 5, 32 * 2);
        for (int i = 0; i < 5; i++)
        {
            rig.IntegerOffsets = false;
            Selection.Paste(sheet, Warp.BendCel(rig, cel, i * 320), i * 32, 0, skipTransparent: false);
            rig.IntegerOffsets = true;
            Selection.Paste(sheet, Warp.BendCel(rig, cel, i * 320), i * 32, 32, skipTransparent: false);
        }
        var big = Compositor.Scale(sheet, 8);
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Bgra32>(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(big.Pixels.AsSpan()), big.Width, big.Height);
        SixLabors.ImageSharp.ImageExtensions.SaveAsPng(image, path);
    }

    private static SpriteDocument Scene()
    {
        var doc = SpriteDocument.Create(32, 32);
        doc.GetCel(0, 0).Set(0, 0, 0xFF0000FF);       // background layer 0
        doc.AddLayer(0, "Fern");
        doc.Frames[0].Cels[1] = Frond();
        var rig = Rig();
        rig.Layer = 1;
        doc.WindRigs.Add(rig);
        return doc;
    }

    [Fact]
    public void BakeWind_AddsFrames_KeepsOtherLayersLinked_AndLoopsOnePeriod()
    {
        var doc = Scene();
        doc.BakeWind(0, 8, addFrames: true, fromFrame: 0);
        Assert.Equal(8, doc.Frames.Count);
        Assert.Equal(1600, doc.Frames.Sum(f => f.DurationMs));
        Assert.Equal(8, doc.LinkCount(0, 0));
        Assert.Equal(1, doc.LinkCount(3, 1));
        Assert.False(doc.GetCel(2, 1).ContentEquals(doc.GetCel(6, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.BakeWind(0, 10, addFrames: false, fromFrame: 0));
    }

    [Fact]
    public void LayerChanges_RemapRigs()
    {
        var doc = Scene();
        doc.AddLayer(-1, "Below");
        Assert.Equal(2, doc.WindRigs[0].Layer);
        doc.MoveLayer(2, 0);
        Assert.Equal(0, doc.WindRigs[0].Layer);
        doc.DeleteLayer(1);
        Assert.Equal(0, doc.WindRigs[0].Layer);
        doc.DeleteLayer(0);
        Assert.Empty(doc.WindRigs);
    }

    private static int ManifestVersion(MemoryStream stream)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        using var s = zip.GetEntry("manifest.json")!.Open();
        return JsonDocument.Parse(s).RootElement.GetProperty("version").GetInt32();
    }

    [Fact]
    public void ProjectFile_RoundTripsRigs_AndRigFreeFilesKeepTheirVersion()
    {
        var doc = Scene();
        doc.WindRigs[0].Bones[0].Lag = 0.3;
        doc.WindRigs[0].PeriodMs = 1200;
        doc.WindRigs[0].IntegerOffsets = true;
        var stream = new MemoryStream();
        ProjectFile.Write(doc, stream);
        Assert.Equal(4, ManifestVersion(stream));
        stream.Position = 0;
        var loaded = ProjectFile.Read(stream);
        var rig = Assert.Single(loaded.WindRigs);
        Assert.Equal(1, rig.Layer);
        Assert.Equal((16.0, 30.0), rig.Root);
        Assert.Equal(doc.WindRigs[0].Bones[0].Points, rig.Bones[0].Points);
        Assert.Equal(0.3, rig.Bones[0].Lag);
        Assert.Equal(1200, rig.PeriodMs);
        Assert.True(rig.IntegerOffsets);

        doc.WindRigs.Clear();
        var plain = new MemoryStream();
        ProjectFile.Write(doc, plain);
        Assert.Equal(1, ManifestVersion(plain));
    }

    [Fact]
    public void Undo_RestoresRigs()
    {
        var studio = new FakeStudio(32, 32);
        studio.EditMeta("Rig", d => d.WindRigs.Add(Rig()));
        Assert.Single(studio.Document.WindRigs);
        studio.Undo();
        Assert.Empty(studio.Document.WindRigs);
        studio.Redo();
        Assert.Single(studio.Document.WindRigs);
    }

    [Fact]
    public async Task Tools_SetBakeViewAndRemove()
    {
        var studio = new FakeStudio(32, 32);
        studio.Document.AddLayer(0, "Fern");
        studio.Document.Frames[0].Cels[1] = Frond();
        var tools = new AnimationTools(studio);

        string set = await tools.SetWindRig([[16, 30, 16, 22, 16, 13, 16, 4]], layer: 1, amplitude: 0.4);
        Assert.Contains("Wind rig 0", set);
        Assert.Single(studio.Document.WindRigs);
        int steps = studio.History.Count;

        var view = (await tools.ViewWindPose(0, 400)).ToList();
        Assert.Equal(2, view.Count);
        Assert.IsType<ImageContentBlock>(view[1]);
        Assert.Equal(steps, studio.History.Count);
        Assert.True(studio.Document.GetCel(0, 1).ContentEquals(Frond()));

        await tools.BakeWind(0, frames: 6);
        Assert.Equal(6, studio.Document.Frames.Count);
        Assert.Equal(steps + 1, studio.History.Count);
        Assert.Equal(6, studio.Document.LinkCount(0, 0));
        studio.Undo();
        Assert.Single(studio.Document.Frames);

        await Assert.ThrowsAsync<McpException>(() => tools.BakeWind(1));
        await Assert.ThrowsAsync<McpException>(() => tools.BakeWind(0, frames: 6, add_frames: false));
        await Assert.ThrowsAsync<McpException>(() => tools.SetWindRig([[16, 30, 16]], layer: 1));
        studio.Document.Layers[1].Locked = true;
        await Assert.ThrowsAsync<McpException>(() => tools.BakeWind(0));
        studio.Document.Layers[1].Locked = false;

        await tools.RemoveWindRig(0);
        Assert.Empty(studio.Document.WindRigs);
    }
}
