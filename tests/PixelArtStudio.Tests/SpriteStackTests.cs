using System.Numerics;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

public class SpriteStackTests : IDisposable
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF, Green = 0xFF00FF00;

    private readonly string _dir = Directory.CreateTempSubdirectory("pas-stack-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static SpriteDocument Frames(int width, int height, int frames)
    {
        var doc = SpriteDocument.Create(width, height);
        for (int i = 1; i < frames; i++) doc.AddFrame(i - 1);
        return doc;
    }

    private static void Fill(PixelBuffer cel, int x, int y, int width, int height, uint color)
    {
        for (int j = y; j < y + height; j++)
        for (int i = x; i < x + width; i++)
            cel.Set(i, j, color);
    }

    // ---- Building ----

    [Fact]
    public void Build_StacksFramesBottomFirstAndTrimsEmptySpace()
    {
        var doc = Frames(8, 8, 4);
        Fill(doc.GetCel(1, 0), 2, 3, 3, 2, Red);   // frame 0 and 3 stay empty
        doc.GetCel(2, 0).Set(4, 4, Blue);

        var model = VoxelModel.Build(doc, new StackOptions { Thickness = 3 });

        Assert.Equal((3, 2, 2, 6), (model.Width, model.Depth, model.SliceCount, model.Height));
        Assert.Equal(Red, model.Get(0, 0, 0));
        Assert.Equal(Blue, model.Get(2, 1, 1));
        Assert.Equal(0u, model.Get(0, 1, 0));
        Assert.Equal(0u, model.Get(-1, 0, 0));
        Assert.Equal(7 * 3, model.SolidCount);
    }

    [Fact]
    public void Build_KeepsEmptySlicesInside()
    {
        var doc = Frames(4, 4, 3);
        doc.GetCel(0, 0).Set(1, 1, Red);
        doc.GetCel(2, 0).Set(1, 1, Blue);

        var model = VoxelModel.Build(doc, new StackOptions());

        Assert.Equal(3, model.SliceCount);
        Assert.Equal(0u, model.Get(0, 1, 0));
        Assert.Equal(Blue, model.Get(0, 2, 0));
    }

    [Fact]
    public void Build_UsesTheFrameRange()
    {
        var doc = Frames(4, 4, 3);
        for (int f = 0; f < 3; f++) doc.GetCel(f, 0).Set(f, 0, Red);

        var model = VoxelModel.Build(doc, new StackOptions { FirstFrame = 1, LastFrame = 2 });

        Assert.Equal((2, 1, 2), (model.Width, model.Depth, model.SliceCount));
    }

    [Fact]
    public void Build_FromLayers_SkipsReferenceAndEmptiesHiddenLayers()
    {
        var doc = SpriteDocument.Create(4, 4);
        doc.AddLayer(0);
        doc.AddLayer(1);
        for (int l = 0; l < 3; l++) doc.GetCel(0, l).Set(1, 1, l switch { 0 => Red, 1 => Green, _ => Blue });
        doc.Layers[1].Visible = false;
        var reference = new PixelBuffer(4, 4);
        reference.Clear(0xFFFFFFFF);
        doc.AddReferenceLayer(reference);

        var model = VoxelModel.Build(doc, new StackOptions { Source = SliceSource.Layers });

        Assert.Equal((1, 1, 3), (model.Width, model.Depth, model.SliceCount));
        Assert.Equal(Red, model.Get(0, 0, 0));
        Assert.Equal(0u, model.Get(0, 1, 0));
        Assert.Equal(Blue, model.Get(0, 2, 0));
    }

    [Fact]
    public void Build_TreatsPixelsUnderHalfOpacityAsEmpty()
    {
        var doc = SpriteDocument.Create(3, 1);
        doc.GetCel(0, 0).Set(0, 0, 0x7FFF0000);
        doc.GetCel(0, 0).Set(2, 0, 0x80FF0000);

        var model = VoxelModel.Build(doc, new StackOptions());

        Assert.Equal(1, model.Width);
        Assert.Equal(Red, model.Get(0, 0, 0));    // solid voxels are fully opaque
    }

    [Fact]
    public void Build_RefusesEmptyBadOrHugeInput()
    {
        var empty = SpriteDocument.Create(4, 4);
        Assert.Contains("empty", Assert.Throws<InvalidOperationException>(() => VoxelModel.Build(empty, new StackOptions())).Message);
        Assert.Throws<InvalidOperationException>(() => VoxelModel.Build(empty, new StackOptions { Thickness = 0 }));
        Assert.Throws<InvalidOperationException>(() => VoxelModel.Build(empty, new StackOptions { LastFrame = 1 }));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            VoxelModel.Build(Frames(1, 1, VoxelModel.MaxHeight / StackOptions.MaxThickness + 1), new StackOptions { Thickness = StackOptions.MaxThickness }));
        Assert.Contains("too large", ex.Message);
    }

    // ---- Meshing ----

    [Fact]
    public void Mesh_MergesOneColourBoxIntoSixOutwardFaces()
    {
        var doc = Frames(5, 4, 3);
        for (int f = 0; f < 3; f++) Fill(doc.GetCel(f, 0), 0, 0, 5, 4, Red);

        var quads = VoxelMesher.Mesh(VoxelModel.Build(doc, new StackOptions { Thickness = 2 }));

        Assert.Equal(6, quads.Count);
        var corners = quads.SelectMany(q => new[] { q.A, q.B, q.C, q.D }).ToList();
        Assert.Equal(new Vector3(-2.5f, 0, -2), corners.Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(2.5f, 6, 2), corners.Aggregate(Vector3.Max));
        var centre = new Vector3(0, 3, 0);
        foreach (var q in quads)
        {
            // Counter-clockwise winding: the geometric normal agrees with the stored one, and both point outwards.
            Assert.Equal(q.Normal, Vector3.Normalize(Vector3.Cross(q.B - q.A, q.C - q.A)));
            Assert.Equal(q.Normal, Vector3.Normalize(Vector3.Cross(q.C - q.A, q.D - q.A)));
            Assert.True(Vector3.Dot(q.Normal, (q.A + q.C) / 2 - centre) > 0);
        }
    }

    [Fact]
    public void Mesh_CoversExactlyTheExposedFaces()
    {
        var random = new Random(7);
        var doc = Frames(7, 6, 5);
        uint[] colors = [0, 0, Red, Blue];
        foreach (var cel in doc.DistinctCels())
            for (int i = 0; i < cel.Pixels.Length; i++)
                cel.Pixels[i] = colors[random.Next(colors.Length)];
        var model = VoxelModel.Build(doc, new StackOptions());

        var quads = VoxelMesher.Mesh(model);

        long exposed = 0;
        for (int s = 0; s < model.SliceCount; s++)
        for (int z = 0; z < model.Depth; z++)
        for (int x = 0; x < model.Width; x++)
        {
            if (model.Get(x, s, z) == 0) continue;
            foreach (var (dx, ds, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) })
                if (model.Get(x + dx, s + ds, z + dz) == 0) exposed++;
        }
        double area = quads.Sum(q => (double)Vector3.Cross(q.B - q.A, q.D - q.A).Length());
        Assert.Equal(exposed, area, 3);
    }

    [Fact]
    public void Mesh_MapsCanvasToXAndZWithoutMirroring()
    {
        var doc = SpriteDocument.Create(3, 3);
        doc.GetCel(0, 0).Set(0, 0, Green);
        doc.GetCel(0, 0).Set(2, 0, Red);    // top right of the canvas
        doc.GetCel(0, 0).Set(0, 2, Blue);   // bottom left

        var tops = VoxelMesher.Mesh(VoxelModel.Build(doc, new StackOptions())).Where(q => q.Normal == Vector3.UnitY).ToList();

        Vector3 Centre(uint color) { var q = tops.Single(t => t.Color == color); return (q.A + q.C) / 2; }
        Assert.Equal(new Vector3(1, 1, -1), Centre(Red));
        Assert.Equal(new Vector3(-1, 1, 1), Centre(Blue));
    }

    // ---- GLB ----

    private static (JsonDocument Json, byte[] Binary) ReadGlb(byte[] glb)
    {
        Assert.Equal("glTF", Encoding.ASCII.GetString(glb, 0, 4));
        Assert.Equal(2u, BitConverter.ToUInt32(glb, 4));
        Assert.Equal((uint)glb.Length, BitConverter.ToUInt32(glb, 8));
        int jsonLength = BitConverter.ToInt32(glb, 12);
        Assert.Equal("JSON", Encoding.ASCII.GetString(glb, 16, 4));
        Assert.Equal(0, jsonLength % 4);
        int binaryLength = BitConverter.ToInt32(glb, 20 + jsonLength);
        Assert.Equal(glb.Length, 28 + jsonLength + binaryLength);
        var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        var binary = glb[(28 + jsonLength)..];
        foreach (var view in json.RootElement.GetProperty("bufferViews").EnumerateArray())
        {
            Assert.Equal(0, view.GetProperty("byteOffset").GetInt32() % 4);
            Assert.True(view.GetProperty("byteOffset").GetInt32() + view.GetProperty("byteLength").GetInt32() <= binary.Length);
        }
        return (json, binary);
    }

    private static ReadOnlySpan<byte> View(JsonDocument json, byte[] binary, int index)
    {
        var view = json.RootElement.GetProperty("bufferViews")[index];
        return binary.AsSpan(view.GetProperty("byteOffset").GetInt32(), view.GetProperty("byteLength").GetInt32());
    }

    [Fact]
    public void Export_Voxels_WritesScaledMeshWithLinearColours()
    {
        var doc = SpriteDocument.Create(2, 1);
        doc.GetCel(0, 0).Set(0, 0, 0xFF808080);
        string path = Path.Combine(_dir, "block.glb");

        var result = ModelExporter.Export(doc, path, new ModelExportOptions { VoxelSize = 0.5 });

        Assert.Equal([path], result.Files);
        Assert.Equal(12, result.Triangles);
        var (json, binary) = ReadGlb(File.ReadAllBytes(path));
        var root = json.RootElement;
        var attributes = root.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        var position = root.GetProperty("accessors")[attributes.GetProperty("POSITION").GetInt32()];
        Assert.Equal(24, position.GetProperty("count").GetInt32());
        Assert.Equal([-0.25, 0, -0.25], position.GetProperty("min").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal([0.25, 0.5, 0.25], position.GetProperty("max").EnumerateArray().Select(v => v.GetDouble()));

        var color = root.GetProperty("accessors")[attributes.GetProperty("COLOR_0").GetInt32()];
        ushort red = BitConverter.ToUInt16(View(json, binary, color.GetProperty("bufferView").GetInt32()));
        Assert.Equal(0.2158, red / 65535.0, 3);   // sRGB 128 in linear light
        Assert.Equal("block", root.GetProperty("nodes")[0].GetProperty("name").GetString());
        Assert.False(root.TryGetProperty("extensionsUsed", out _));
    }

    [Fact]
    public void Export_Planes_EmbedsAPaddedSliceTexture()
    {
        var doc = Frames(3, 2, 3);
        for (int f = 0; f < 3; f++) Fill(doc.GetCel(f, 0), 0, 0, 3, 2, f switch { 0 => Red, 1 => Green, _ => Blue });
        string path = Path.Combine(_dir, "planes.glb");

        var result = ModelExporter.Export(doc, path,
            new ModelExportOptions { Style = ModelStyle.Planes, Unlit = true, Stack = new StackOptions { Thickness = 2 } });

        Assert.Equal(48, result.Triangles);   // 3 slices x 2 voxels x 4 planes x 2 triangles
        var (json, binary) = ReadGlb(File.ReadAllBytes(path));
        var root = json.RootElement;
        var material = root.GetProperty("materials")[0];
        Assert.Equal("MASK", material.GetProperty("alphaMode").GetString());
        Assert.True(material.GetProperty("doubleSided").GetBoolean());
        Assert.Equal("KHR_materials_unlit", root.GetProperty("extensionsUsed")[0].GetString());
        Assert.Equal(9728, root.GetProperty("samplers")[0].GetProperty("magFilter").GetInt32());

        var atlas = ImageImporter.LoadPixels(new MemoryStream(
            View(json, binary, root.GetProperty("images")[0].GetProperty("bufferView").GetInt32()).ToArray()));
        // Every plane's texture coordinates select its own slice, one pixel inside the border.
        var attributes = root.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        var uvs = View(json, binary, root.GetProperty("accessors")[attributes.GetProperty("TEXCOORD_0").GetInt32()]
            .GetProperty("bufferView").GetInt32());
        for (int plane = 0; plane < 24; plane++)
        {
            float u = 0, v = 0;
            for (int corner = 0; corner < 4; corner++)
            {
                u += BitConverter.ToSingle(uvs[((plane * 4 + corner) * 8)..]) / 4;
                v += BitConverter.ToSingle(uvs[((plane * 4 + corner) * 8 + 4)..]) / 4;
            }
            Assert.Equal((plane / 8) switch { 0 => Red, 1 => Green, _ => Blue }, atlas.Get((int)(u * atlas.Width), (int)(v * atlas.Height)));
        }
    }

    [Fact]
    public void Export_Viewer_HoldsTheModelAndEscapesItsName()
    {
        var doc = SpriteDocument.Create(2, 2);
        doc.GetCel(0, 0).Set(0, 0, Red);
        string path = Path.Combine(_dir, "a&b.glb");

        var result = ModelExporter.Export(doc, path, new ModelExportOptions { WriteViewer = true });

        string viewer = Path.Combine(_dir, "a&b.viewer.html");
        Assert.Equal([path, viewer], result.Files);
        string html = File.ReadAllText(viewer);
        Assert.Contains(Convert.ToBase64String(File.ReadAllBytes(path)), html);
        Assert.Contains("<title>a&amp;b - three.js</title>", html);
        Assert.Contains($"three@{ModelExporter.ThreeVersion}/", html);
        Assert.DoesNotContain("{{", html);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1000)]
    [InlineData(double.NaN)]
    public void Export_RejectsABadVoxelSize(double size)
    {
        var doc = SpriteDocument.Create(2, 2);
        doc.GetCel(0, 0).Set(0, 0, Red);
        Assert.Throws<InvalidOperationException>(() =>
            ModelExporter.Export(doc, Path.Combine(_dir, "x.glb"), new ModelExportOptions { VoxelSize = size }));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    // ---- Preview ----

    [Fact]
    public void Render_StraightDownShowsTheTopOfEveryColumn()
    {
        var doc = Frames(4, 3, 2);
        Fill(doc.GetCel(0, 0), 0, 0, 4, 3, Red);
        doc.GetCel(1, 0).Set(0, 0, Blue);
        var model = VoxelModel.Build(doc, new StackOptions());

        var image = StackRenderer.Render(model, yawDegrees: 0, pitchDegrees: 90, shade: 0);

        int left = (image.Width - 4) / 2, top = (image.Height - 3) / 2;
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            int mx = x - left, my = y - top;
            uint expected = (uint)mx >= 4 || (uint)my >= 3 ? 0u : mx == 0 && my == 0 ? Blue : Red;
            Assert.Equal(expected, image.Get(x, y));
        }
    }

    [Fact]
    public void Render_TurnsAndLiftsTheSlices()
    {
        var doc = Frames(5, 5, 6);
        for (int f = 0; f < 6; f++) doc.GetCel(f, 0).Set(2, 2, f == 5 ? Blue : Red);
        doc.GetCel(0, 0).Set(0, 2, Green);
        doc.GetCel(0, 0).Set(4, 2, Green);
        var model = VoxelModel.Build(doc, new StackOptions());

        var side = StackRenderer.Render(model, 0, StackRenderer.MinPitch, shade: 0);
        var points = Enumerable.Range(0, side.Pixels.Length).Where(i => side.Pixels[i] == Blue).Select(i => i / side.Width).ToList();
        var reds = Enumerable.Range(0, side.Pixels.Length).Where(i => side.Pixels[i] == Red).Select(i => i / side.Width).ToList();
        Assert.True(points.Max() < reds.Max());   // the top slice is drawn above the lower ones

        // A quarter turn swaps the bar from horizontal to vertical.
        var turned = StackRenderer.Render(model, 90, 90, shade: 0);
        var greens = Enumerable.Range(0, turned.Pixels.Length).Where(i => turned.Pixels[i] == Green).ToList();
        Assert.Equal(2, greens.Count);
        Assert.Equal(greens[0] % turned.Width, greens[1] % turned.Width);
    }

    [Fact]
    public void Render_FitsAtEveryAngle()
    {
        var doc = Frames(9, 5, 8);
        foreach (var cel in doc.DistinctCels()) cel.Clear(Red);
        var model = VoxelModel.Build(doc, new StackOptions());

        for (int yaw = 0; yaw < 360; yaw += 15)
        for (int pitch = 15; pitch <= 90; pitch += 15)
        {
            var image = StackRenderer.Render(model, yaw, pitch);
            for (int i = 0; i < image.Width; i++)
            {
                Assert.Equal(0u, image.Get(i, 0) | image.Get(i, image.Height - 1) | image.Get(0, i) | image.Get(image.Width - 1, i));
            }
        }
    }

    // ---- MCP tools ----

    private static FakeStudio Studio()
    {
        var studio = new FakeStudio(8, 8);
        studio.Document.AddFrame(0);
        for (int f = 0; f < 2; f++) Fill(studio.Document.GetCel(f, 0), 2, 2, 4, 4, Red);
        return studio;
    }

    [Fact]
    public async Task Tool_ExportModel_WritesTheFilesAndDescribesThem()
    {
        var studio = Studio();
        string path = Path.Combine(_dir, "tool.glb");

        string text = await new StackTools(studio).ExportModel(path, write_viewer: true);

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(ModelExporter.ViewerPath(path)));
        Assert.Contains("4 x 2 x 4 voxels", text);
        Assert.Contains("GLTFLoader", text);
        Assert.Contains("0.4 x 0.2 x 0.4 units", text);   // a decimal point in every locale
        Assert.Equal(0, studio.History.Count);   // exporting changes nothing
    }

    [Fact]
    public async Task Tool_ExportModel_UsesATagAndPlanes()
    {
        var studio = Studio();
        studio.Document.Tags.Add(new FrameTag("base", 0, 0));

        string text = await new StackTools(studio).ExportModel(Path.Combine(_dir, "tag.glb"), tag: "base", style: "planes");

        Assert.Contains("planes model 4 x 1 x 4 voxels", text);
    }

    [Fact]
    public async Task Tool_RejectsBadArguments()
    {
        var tools = new StackTools(Studio());
        string path = Path.Combine(_dir, "bad.glb");

        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel("relative.glb"));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(Path.Combine(_dir, "bad.obj")));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, source: "sheets"));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, style: "cubes"));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, tag: "missing"));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, first_frame: 1, last_frame: 0));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, source: "layers", first_frame: 0));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, slice_thickness: 0));
        await Assert.ThrowsAsync<McpException>(() => tools.ExportModel(path, voxel_size: 0));
        await Assert.ThrowsAsync<McpException>(() => tools.ViewStack(angles: 0));
        await Assert.ThrowsAsync<McpException>(() => tools.ViewStack(pitch: 5));
        await Assert.ThrowsAsync<McpException>(() => new StackTools(new FakeStudio()).ViewStack());   // nothing drawn
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Tool_ViewStack_ReturnsASheetOfAngles()
    {
        var blocks = (await new StackTools(Studio()).ViewStack(angles: 6)).ToList();

        Assert.Contains("yaw 0, 60, 120", Assert.IsType<TextContentBlock>(blocks[0]).Text);
        var image = Assert.IsType<ImageContentBlock>(blocks[1]);
        Assert.Equal("image/png", image.MimeType);
    }
}
