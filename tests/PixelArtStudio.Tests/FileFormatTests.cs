using System.Text.Json;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelArtStudio.Tests;

public sealed class FileFormatTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pxs-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string PathFor(string name) => Path.Combine(_dir, name);

    /// <summary>3 frames, 2 layers, 6x4, with distinct durations and some semi-transparent pixels.</summary>
    private static SpriteDocument CreateSample()
    {
        var doc = SpriteDocument.Create(6, 4);
        doc.AddLayer(0, "Top");
        doc.Layers[1].Opacity = 0.75;
        doc.AddFrame(0);
        doc.AddFrame(1);
        int[] durations = [100, 250, 40];
        for (int f = 0; f < 3; f++)
        {
            doc.Frames[f].DurationMs = durations[f];
            doc.GetCel(f, 0).Set(f, 0, 0xFFFF0000);
            doc.GetCel(f, 1).Set(5 - f, 3, 0x8000FF00);
        }
        return doc;
    }

    [Fact]
    public void ProjectFile_RoundTripIsPixelIdentical()
    {
        var doc = CreateSample();
        doc.Layers[0].Visible = false;
        string path = PathFor("sample.pxs");

        ProjectFile.Save(doc, path);
        var loaded = ProjectFile.Load(path);

        Assert.Equal((doc.Width, doc.Height), (loaded.Width, loaded.Height));
        Assert.Equal(doc.Layers.Select(l => (l.Name, l.Visible, l.Opacity)), loaded.Layers.Select(l => (l.Name, l.Visible, l.Opacity)));
        Assert.Equal(doc.Frames.Select(f => f.DurationMs), loaded.Frames.Select(f => f.DurationMs));
        Assert.Equal(doc.Palette.Colors, loaded.Palette.Colors);
        for (int f = 0; f < doc.Frames.Count; f++)
        for (int l = 0; l < doc.Layers.Count; l++)
            Assert.True(doc.GetCel(f, l).ContentEquals(loaded.GetCel(f, l)));
        Assert.False(File.Exists(path + ".tmp"));
    }

    private static int ManifestVersion(string path)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        using var stream = zip.GetEntry("manifest.json")!.Open();
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.GetProperty("version").GetInt32();
    }

    [Fact]
    public void ProjectFile_PlainSpritesStayVersion1()
    {
        string path = PathFor("plain.pxs");
        ProjectFile.Save(CreateSample(), path);

        Assert.Equal(1, ManifestVersion(path));
        Assert.Empty(ProjectFile.Load(path).Cycles);
    }

    [Fact]
    public void ProjectFile_Version2RoundTripsCycles()
    {
        var doc = CreateSample();
        doc.Cycles.Add(new ColorCycle { Name = "Water", First = 2, Last = 6, StepMs = 120, Reverse = true });
        doc.Cycles.Add(new ColorCycle { Name = "Lava", First = 8, Last = 9, Enabled = false });
        string path = PathFor("cycles.pxs");

        ProjectFile.Save(doc, path);
        var loaded = ProjectFile.Load(path);

        Assert.Equal(2, ManifestVersion(path));
        Assert.Equal(
            doc.Cycles.Select(c => (c.Name, c.First, c.Last, c.StepMs, c.Reverse, c.Enabled)),
            loaded.Cycles.Select(c => (c.Name, c.First, c.Last, c.StepMs, c.Reverse, c.Enabled)));
    }

    [Fact]
    public void ProjectFile_Version3RoundTripsNewFeatures()
    {
        var doc = CreateSample();
        doc.LinkCels(0, 0, 2);
        doc.Layers[0].Locked = true;
        doc.Layers[0].IsReference = true;
        doc.Layers[1].Blend = BlendMode.Screen;
        doc.Layers[1].Group = "FX";
        doc.Normalize();
        doc.Groups[0].Visible = false;
        doc.Groups[0].Opacity = 0.5;
        doc.Tags.Add(new FrameTag("idle", 0, 1));
        doc.Tags.Add(new FrameTag("blink", 2, 2));
        doc.Cycles.Add(new ColorCycle { Name = "Glow", First = 2, Last = 5, PingPong = true, Offset = 3 });
        string path = PathFor("v3.pxs");

        ProjectFile.Save(doc, path);
        var loaded = ProjectFile.Load(path);

        Assert.Equal(3, ManifestVersion(path));
        Assert.Equal(doc.Layers.Select(l => (l.Name, l.Locked, l.IsReference, l.Blend, l.Group)),
            loaded.Layers.Select(l => (l.Name, l.Locked, l.IsReference, l.Blend, l.Group)));
        var group = Assert.Single(loaded.Groups);
        Assert.Equal(("FX", false, 0.5), (group.Name, group.Visible, group.Opacity));
        Assert.Equal(doc.Tags.Select(t => (t.Name, t.First, t.Last)), loaded.Tags.Select(t => (t.Name, t.First, t.Last)));
        var cycle = Assert.Single(loaded.Cycles);
        Assert.Equal((true, 3), (cycle.PingPong, cycle.Offset));
        Assert.Same(loaded.GetCel(0, 0), loaded.GetCel(2, 0));
        for (int f = 0; f < doc.Frames.Count; f++)
        for (int l = 0; l < doc.Layers.Count; l++)
            Assert.True(doc.GetCel(f, l).ContentEquals(loaded.GetCel(f, l)));
    }

    [Theory]
    [InlineData("""[{"frame":1,"layer":0,"source":2}]""")]   // source after the frame
    [InlineData("""[{"frame":2,"layer":0,"source":1},{"frame":1,"layer":0,"source":0}]""")]   // link to a link
    [InlineData("""[{"frame":1,"layer":5,"source":0}]""")]   // no such layer
    public void ProjectFile_RejectsBadLinks(string links)
    {
        string path = WriteProject("badlinks.pxs", 3, $$"""
            "layers":[{"name":"A"}],"frames":[{},{},{}],"links":{{links}}
            """, cels: [(0, 0), (1, 0), (2, 0)]);
        Assert.Throws<InvalidDataException>(() => ProjectFile.Load(path));
    }

    [Fact]
    public void ProjectFile_UnknownBlendLoadsAsNormal_MissingUnlinkedCelFails()
    {
        string path = WriteProject("blend.pxs", 3, """
            "layers":[{"name":"A","blend":"overlay"}],"frames":[{}]
            """, cels: [(0, 0)]);
        Assert.Equal(BlendMode.Normal, ProjectFile.Load(path).Layers[0].Blend);

        string missing = WriteProject("missing.pxs", 3, """
            "layers":[{"name":"A"}],"frames":[{},{}],"links":[]
            """, cels: [(0, 0)]);
        Assert.Contains("f1_l0.png", Assert.Throws<InvalidDataException>(() => ProjectFile.Load(missing)).Message);
    }

    /// <summary>Writes a 2x2 project with a hand-made manifest (version, size and palette added) and blank cel images.</summary>
    private string WriteProject(string name, int version, string manifestBody, (int Frame, int Layer)[] cels)
    {
        string path = PathFor(name);
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            writer.Write($$"""{"version":{{version}},"width":2,"height":2,"palette":[],{{manifestBody}}}""");
        foreach (var (f, l) in cels)
        {
            using var stream = zip.CreateEntry($"f{f}_l{l}.png").Open();
            ImageExporter.WritePng(new PixelBuffer(2, 2), stream);
        }
        return path;
    }

    [Fact]
    public void ProjectFile_LargeCanvasIsVersion2()
    {
        string path = PathFor("big.pxs");
        ProjectFile.Save(SpriteDocument.Create(1500, 8), path);

        Assert.Equal(2, ManifestVersion(path));
        Assert.Equal(1500, ProjectFile.Load(path).Width);
    }

    [Fact]
    public void Gif_BakedCyclesAddAFramePerStep()
    {
        const uint red = 0xFFFF0000, green = 0xFF00FF00, blue = 0xFF0000FF;
        var doc = SpriteDocument.Create(4, 4);
        doc.Palette = new Palette { Colors = { red, green, blue } };
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 2, StepMs = 100 });
        doc.GetCel(0, 0).Set(0, 0, red);
        string path = PathFor("baked.gif");

        ImageExporter.Export(doc, path, new ExportOptions { Format = ExportFormat.Gif, BakeCycles = true }, out bool truncated);

        Assert.False(truncated);
        using var image = Image.Load<Bgra32>(path);
        Assert.Equal(3, image.Frames.Count);
        Assert.Equal(new[] { 10, 10, 10 }, image.Frames.Select(f => f.Metadata.GetGifMetadata().FrameDelay));
        Assert.Equal(255, image.Frames[0][0, 0].R);   // red, then the colour from slot 2 (blue), then green
        Assert.Equal(255, image.Frames[1][0, 0].B);
        Assert.Equal(255, image.Frames[2][0, 0].G);
    }

    [Fact]
    public void Gif_BakedSubStepsKeepTheLoopLength()
    {
        var doc = SpriteDocument.Create(4, 4);
        doc.Palette = new Palette { Colors = { 0xFFFF0000, 0xFF00FF00, 0xFF0000FF } };
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 2, StepMs = 100, Interpolation = CycleInterpolation.Blend, SubSteps = 3 });
        doc.GetCel(0, 0).Set(0, 0, 0xFFFF0000);
        string path = PathFor("substeps.gif");

        ImageExporter.Export(doc, path, new ExportOptions { Format = ExportFormat.Gif, BakeCycles = true });

        using var image = Image.Load<Bgra32>(path);
        Assert.Equal(9, image.Frames.Count);
        Assert.Equal(30, image.Frames.Cast<ImageFrame<Bgra32>>().Sum(f => f.Metadata.GetGifMetadata().FrameDelay));   // 300 ms, not 9 x 30 ms
    }

    [Fact]
    public void Export_WithoutBake_IgnoresCycles()
    {
        var doc = CreateSample();
        doc.Cycles.Add(new ColorCycle { First = 0, Last = 3 });
        string path = PathFor("plain.gif");

        ImageExporter.Export(doc, path, new ExportOptions { Format = ExportFormat.Gif });

        using var image = Image.Load<Bgra32>(path);
        Assert.Equal(3, image.Frames.Count);
    }

    /// <summary>Writes a .pxs holding only <paramref name="manifest"/> (no cel images).</summary>
    private string WriteManifestOnly(string name, object manifest)
    {
        string path = PathFor(name);
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        using var stream = zip.CreateEntry("manifest.json").Open();
        JsonSerializer.Serialize(stream, manifest);
        return path;
    }

    [Fact]
    public void FileFormat_Load_RejectsOverBudget()
    {
        // 33 layers of 4096x4096 is over the 512M pixel budget; it must fail before looking for any image.
        var layers = Enumerable.Range(0, 33).Select(i => new { name = $"L{i}" }).ToArray();
        string path = WriteManifestOnly("huge.pxs", new { version = 2, width = 4096, height = 4096, layers, frames = new[] { new { durationMs = 100 } } });

        var ex = Assert.Throws<InvalidDataException>(() => ProjectFile.Load(path));
        Assert.Contains("too large", ex.Message);
    }

    [Fact]
    public void SafeFile_FailedWrite_KeepsOriginal()
    {
        string path = PathFor("keep.txt");
        File.WriteAllText(path, "original");

        Assert.Throws<IOException>(() => SafeFile.Write(path, stream =>
        {
            stream.Write("partial"u8);
            throw new IOException("disk full");
        }));

        Assert.Equal("original", File.ReadAllText(path));
    }

    [Fact]
    public void SafeFile_FailedWrite_LeavesNoTemp()
    {
        string path = PathFor("new.txt");
        Assert.Throws<InvalidOperationException>(() => SafeFile.Write(path, _ => throw new InvalidOperationException()));
        SafeFile.WriteAllText(PathFor("ok.txt"), "fine");

        Assert.False(File.Exists(path));
        Assert.Equal(["ok.txt"], Directory.GetFiles(_dir).Select(Path.GetFileName));
        Assert.Equal("fine", File.ReadAllText(PathFor("ok.txt")));
    }

    [Fact]
    public void SafeFile_ReadOnlyTarget_FailsAndKeepsIt()
    {
        string path = PathFor("locked.pxs");
        ProjectFile.Save(CreateSample(), path);
        byte[] original = File.ReadAllBytes(path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => ProjectFile.Save(SpriteDocument.Create(2, 2), path));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(_dir));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Ico_HasEveryEntryAndOwnFrameSizes()
    {
        var doc = SpriteDocument.Create(32, 32);
        doc.GetCel(0, 0).Clear(0xFFFF0000);
        doc.AddFrame(0);
        doc.GetCel(1, 0).Set(0, 0, 0xFF00FF00);   // the hand-drawn 16 px icon
        string path = PathFor("app.ico");

        ImageExporter.Export(doc, path, new ExportOptions
        {
            Format = ExportFormat.Ico,
            IcoSizes = [16, 24, 32, 256],
            IcoOwnFrames = new() { [16] = 1 },
        });

        // ImageSharp 3.2 has no ICO decoder, so read the directory here and decode each PNG entry with ImageSharp.
        byte[] bytes = File.ReadAllBytes(path);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        Assert.Equal((0, 1, 4), (reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16()));
        var entries = new Dictionary<int, PixelBuffer>();
        for (int i = 0; i < 4; i++)
        {
            int w = reader.ReadByte(), h = reader.ReadByte();
            reader.ReadBytes(2);
            Assert.Equal((1, 32), (reader.ReadUInt16(), reader.ReadUInt16()));
            int length = reader.ReadInt32(), offset = reader.ReadInt32();
            var image = ImageImporter.LoadPixels(new MemoryStream(bytes, offset, length));
            Assert.Equal((w == 0 ? 256 : w, h == 0 ? 256 : h), (image.Width, image.Height));
            entries[image.Width] = image;
        }
        Assert.Equal([16, 24, 32, 256], entries.Keys);
        Assert.Equal(0xFF00FF00u, entries[16].Get(0, 0));   // from frame 1, as drawn
        Assert.Equal(0u, entries[16].Get(5, 5));
        Assert.Equal(0xFFFF0000u, entries[24].Get(12, 12));  // scaled from the current frame
        Assert.Equal(0xFFFF0000u, entries[256].Get(200, 200));
    }

    /// <summary>The sample with two tags: idle (frames 0-1) and blink (frame 2).</summary>
    private static SpriteDocument CreateTagged()
    {
        var doc = CreateSample();
        doc.Tags.Add(new FrameTag("idle", 0, 1));
        doc.Tags.Add(new FrameTag("blink", 2, 2));
        return doc;
    }

    [Fact]
    public void Export_SplitByTags_WritesOneFilePerTag()
    {
        var files = ImageExporter.Export(CreateTagged(), PathFor("hero.gif"), new ExportOptions { Format = ExportFormat.Gif, SplitByTags = true });

        Assert.Equal(["hero_idle.gif", "hero_blink.gif"], files.Select(Path.GetFileName));
        using (var idle = Image.Load<Bgra32>(files[0])) Assert.Equal(2, idle.Frames.Count);

        var seq = ImageExporter.Export(CreateTagged(), PathFor("seq.png"), new ExportOptions { Format = ExportFormat.PngSequence, SplitByTags = true });
        Assert.Equal(["seq_idle_0001.png", "seq_idle_0002.png", "seq_blink_0001.png"], seq.Select(Path.GetFileName));
    }

    [Fact]
    public void Export_Tag_LimitsTheRange()
    {
        string path = PathFor("blink.gif");
        ImageExporter.Export(CreateTagged(), path, new ExportOptions { Format = ExportFormat.Gif, Tag = "BLINK" });
        using (var image = Image.Load<Bgra32>(path)) Assert.Single(image.Frames);

        Assert.Throws<InvalidOperationException>(() =>
            ImageExporter.Export(CreateTagged(), path, new ExportOptions { Format = ExportFormat.Gif, Tag = "run" }));
    }

    [Fact]
    public void SpriteSheet_SplitByTags_PutsEachTagOnARow()
    {
        string path = PathFor("tags.png");
        var files = ImageExporter.Export(CreateTagged(), path,
            new ExportOptions { Format = ExportFormat.SpriteSheet, SplitByTags = true, WriteJson = true });

        using (var image = Image.Load<Bgra32>(path)) Assert.Equal((12, 8), (image.Width, image.Height));
        using var json = JsonDocument.Parse(File.ReadAllText(files[1]));
        var tags = json.RootElement.GetProperty("tags");
        Assert.Equal(2, tags.GetArrayLength());
        Assert.Equal(("blink", 2, 2), (tags[1].GetProperty("name").GetString(), tags[1].GetProperty("from").GetInt32(), tags[1].GetProperty("to").GetInt32()));
        var blink = json.RootElement.GetProperty("frames")[2];
        Assert.Equal((0, 4), (blink.GetProperty("x").GetInt32(), blink.GetProperty("y").GetInt32()));
    }

    [Fact]
    public void ProjectFile_CorruptFile_ThrowsInvalidData()
    {
        string path = PathFor("bad.pxs");
        File.WriteAllText(path, "not a zip");
        Assert.Throws<InvalidDataException>(() => ProjectFile.Load(path));
    }

    [Fact]
    public void Gif_ExportHasFramesDelaysAndLoop()
    {
        string path = PathFor("anim.gif");
        ImageExporter.Export(CreateSample(), path, new ExportOptions { Format = ExportFormat.Gif, Scale = 2 });

        using var image = Image.Load<Bgra32>(path);
        Assert.Equal(3, image.Frames.Count);
        Assert.Equal((12, 8), (image.Width, image.Height));
        Assert.Equal(new[] { 10, 25, 4 }, image.Frames.Select(f => f.Metadata.GetGifMetadata().FrameDelay));
        Assert.Equal(0, image.Metadata.GetGifMetadata().RepeatCount);
        Assert.Equal(0, image.Frames.RootFrame[5, 5].A);       // transparent area stays transparent
        Assert.Equal(255, image.Frames.RootFrame[0, 0].R);
    }

    [Fact]
    public void Apng_ExportHasFramesAndDelays()
    {
        string path = PathFor("anim.png");
        ImageExporter.Export(CreateSample(), path, new ExportOptions { Format = ExportFormat.Apng });

        using var image = Image.Load<Bgra32>(path);
        Assert.Equal(3, image.Frames.Count);
        Assert.Equal((6, 4), (image.Width, image.Height));
        var delays = image.Frames.Select(f => (int)Math.Round(f.Metadata.GetPngMetadata().FrameDelay.ToDouble() * 1000));
        Assert.Equal(new[] { 100, 250, 40 }, delays);
    }

    [Fact]
    public void WebP_ExportHasFramesDelaysAndSemiTransparency()
    {
        string path = PathFor("anim.webp");
        ImageExporter.Export(CreateSample(), path, new ExportOptions { Format = ExportFormat.WebP, Loop = false });

        using var image = Image.Load<Bgra32>(path);
        Assert.Equal(3, image.Frames.Count);
        Assert.Equal(new uint[] { 100, 250, 40 }, image.Frames.Select(f => f.Metadata.GetWebpMetadata().FrameDelay));
        Assert.Equal(1, image.Metadata.GetWebpMetadata().RepeatCount);
        Assert.InRange(image.Frames.RootFrame[5, 3].A, 90, 100);   // 0x80 * 0.75 layer opacity
    }

    [Fact]
    public void Importer_ReadsAnimatedGifAsFramesWithDurations()
    {
        string path = PathFor("anim.gif");
        ImageExporter.Export(CreateSample(), path, new ExportOptions { Format = ExportFormat.Gif });

        var doc = ImageImporter.LoadDocument(path);

        Assert.Equal(3, doc.Frames.Count);
        Assert.Equal(new[] { 100, 250, 40 }, doc.Frames.Select(f => f.DurationMs));
        Assert.Equal(0xFFFF0000u, doc.GetCel(1, 0).Get(1, 0));
    }

    [Fact]
    public void ScaledPngExport_HasScaledSize()
    {
        string path = PathFor("frame.png");
        ImageExporter.Export(CreateSample(), path, new ExportOptions { Format = ExportFormat.Png, Scale = 8, CurrentFrame = 1 });

        using var image = Image.Load<Bgra32>(path);
        Assert.Equal((48, 32), (image.Width, image.Height));
        Assert.Equal(255, image[8, 0].R);    // frame 1 has red at x=1
    }

    [Fact]
    public void PngSequence_WritesNumberedFiles()
    {
        var files = ImageExporter.Export(CreateSample(), PathFor("seq.png"),
            new ExportOptions { Format = ExportFormat.PngSequence, FirstFrame = 1 });

        Assert.Equal(new[] { "seq_0001.png", "seq_0002.png" }, files.Select(Path.GetFileName));
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Theory]
    [InlineData(0, 18, 4)]
    [InlineData(2, 12, 8)]
    public void SpriteSheet_DimensionsAndJson(int columns, int expectedWidth, int expectedHeight)
    {
        string path = PathFor("sheet.png");
        var files = ImageExporter.Export(CreateSample(), path,
            new ExportOptions { Format = ExportFormat.SpriteSheet, SheetColumns = columns, WriteJson = true });

        using (var image = Image.Load<Bgra32>(path))
            Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));

        Assert.Equal(2, files.Count);
        using var json = JsonDocument.Parse(File.ReadAllText(files[1]));
        var frames = json.RootElement.GetProperty("frames");
        Assert.Equal(3, frames.GetArrayLength());
        Assert.Equal(250, frames[1].GetProperty("durationMs").GetInt32());
    }

    [Fact]
    public void SpriteSheet_SliceRoundTrip()
    {
        var doc = CreateSample();
        doc.Layers[1].Opacity = 1;
        var frames = Enumerable.Range(0, 3).Select(f => Core.Drawing.Compositor.Flatten(doc, f)).ToList();
        var sheet = SpriteSheet.Build(frames, 2, out _);

        var sliced = SpriteSheet.Slice(sheet, 6, 4, skipEmpty: true);

        Assert.Equal(3, sliced.Frames.Count);   // the 4th grid cell is empty and skipped
        for (int f = 0; f < 3; f++)
            Assert.True(frames[f].ContentEquals(sliced.GetCel(f, 0)));
    }
}
