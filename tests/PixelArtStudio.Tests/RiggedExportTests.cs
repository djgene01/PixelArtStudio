using System.Numerics;
using System.Text.Json;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;

namespace PixelArtStudio.Tests;

/// <summary>Rigid parts: building them, posing them, and the rigged .glb and viewer.</summary>
public class RiggedExportTests : IDisposable
{
    private const uint Body = 0xFF3050C0, Arm = 0xFFC04040, Head = 0xFF40C040;

    private readonly string _dir = Directory.CreateTempSubdirectory("pas-rig-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void Fill(PixelBuffer cel, int x, int y, int width, int height, uint color)
    {
        for (int j = y; j < y + height; j++)
        for (int i = x; i < x + width; i++)
            cel.Set(i, j, color);
    }

    /// <summary>
    /// An 8x8 sprite of 4 frames (slices) and 3 layers. Body (layer 0) is a 4x4 block in every slice; the arm (layer 1) is
    /// one pixel in slices 1-2; the head (layer 2) is one pixel in slices 2-3. The rig: body is the root, arm and head
    /// hang off it. The arm rotates about Y in "wave"; the head also rises by 0.5 voxel.
    /// </summary>
    private static SpriteDocument Figure()
    {
        var doc = SpriteDocument.Create(8, 8);
        for (int f = 1; f < 4; f++) doc.AddFrame(f - 1);
        doc.AddLayer(0, "Arm");
        doc.AddLayer(1, "Head");
        for (int f = 0; f < 4; f++) Fill(doc.GetCel(f, 0), 2, 2, 4, 4, Body);
        doc.GetCel(1, 1).Set(6, 3, Arm);
        doc.GetCel(2, 1).Set(6, 3, Arm);
        doc.GetCel(2, 2).Set(3, 6, Head);
        doc.GetCel(3, 2).Set(3, 6, Head);
        doc.StackRig = new StackRig
        {
            Bones =
            [
                new StackBone { Name = "body", X = 4, Y = 0, Z = 4, Layers = [0] },
                new StackBone { Name = "arm", Parent = "body", X = 5, Y = 1, Z = 3, Layers = [1] },
                new StackBone { Name = "head", Parent = "body", X = 3, Y = 2, Z = 6, Layers = [2] },
            ],
            Animations =
            [
                new StackAnimation
                {
                    Name = "wave",
                    Keys =
                    [
                        new StackKey(0, "arm"),
                        new StackKey(1000, "arm", Rz: 90),
                        new StackKey(0, "head"),
                        new StackKey(1000, "head", Dy: 0.5),
                    ],
                },
            ],
        };
        return doc;
    }

    /// <summary>Parses a .glb: checks the header and chunk layout, and returns the JSON and the binary chunk.</summary>
    private static (JsonElement Root, byte[] Bin) ReadGlb(byte[] glb)
    {
        Assert.Equal(0x46546C67u, BitConverter.ToUInt32(glb, 0));
        Assert.Equal(2u, BitConverter.ToUInt32(glb, 4));
        Assert.Equal(glb.Length, (int)BitConverter.ToUInt32(glb, 8));
        int jsonLength = (int)BitConverter.ToUInt32(glb, 12);
        Assert.Equal(0x4E4F534Au, BitConverter.ToUInt32(glb, 16));
        Assert.Equal(0, jsonLength % 4);
        var document = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        int binOffset = 20 + jsonLength;
        int binLength = (int)BitConverter.ToUInt32(glb, binOffset);
        Assert.Equal(0x004E4942u, BitConverter.ToUInt32(glb, binOffset + 4));
        Assert.Equal(0, binLength % 4);
        Assert.Equal(glb.Length, binOffset + 8 + binLength);
        return (document.RootElement.Clone(), glb[(binOffset + 8)..(binOffset + 8 + binLength)]);
    }

    private static JsonElement Node(JsonElement root, int index) => root.GetProperty("nodes")[index];

    private static int NodeIndex(JsonElement root, string name)
    {
        var nodes = root.GetProperty("nodes").EnumerateArray().ToList();
        return nodes.FindIndex(n => n.TryGetProperty("name", out var nm) && nm.GetString() == name);
    }

    private static double[] Vec(JsonElement element) => element.EnumerateArray().Select(v => v.GetDouble()).ToArray();

    private static void AssertNear(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Assert.True(Math.Abs(expected[i] - actual[i]) < 1e-5, $"expected {string.Join(",", expected)}, got {string.Join(",", actual)}");
    }

    // ---- Parts and the posed model ----

    [Fact]
    public void BuildLayers_OnlyTheListedLayers_AndTheWholeCanvas()
    {
        var doc = Figure();
        var options = new StackOptions();

        var arm = VoxelModel.BuildLayers(doc, options, new[] { 1 }, trim: false);
        Assert.Equal((8, 8, 4), (arm.Width, arm.Depth, arm.SliceCount));
        Assert.Equal(2, arm.SolidCount);
        Assert.NotEqual(0u, arm.Get(6, 1, 3));
        Assert.Equal(0u, arm.Get(2, 0, 2));

        Assert.Equal(64, VoxelModel.BuildLayers(doc, options, new[] { 0 }, trim: false).SolidCount);
        Assert.Equal(0, VoxelModel.BuildLayers(doc, options, Array.Empty<int>(), trim: false).SolidCount);
    }

    [Fact]
    public void Pose_WithIdentityTransforms_ReproducesTheUnionOfParts()
    {
        var doc = Figure();
        var parts = RiggedModel.Build(doc, doc.StackRig!, new StackOptions());
        var identity = doc.StackRig!.Bones.ToDictionary(b => b.Name, _ => Matrix4x4.Identity);

        var posed = RiggedModel.Pose(parts, 8, 8, 4, identity).Model;
        Assert.Equal(parts.Sum(p => p.Model.SolidCount), posed.SolidCount);
        Assert.Equal(68, posed.SolidCount);
    }

    [Fact]
    public void Pose_RotatesAPartAboutItsPivot()
    {
        // One pixel at canvas (6, 4), pivot at (4, 0, 4). Turning +90 degrees about Y maps the pixel's centre
        // (relative to the pivot (2.5, 0.5, 0.5)) to (0.5, 0.5, -2.5), i.e. canvas (4.5, 0.5, 1.5).
        var doc = SpriteDocument.Create(8, 8);
        doc.GetCel(0, 0).Set(6, 4, Arm);
        doc.StackRig = new StackRig { Bones = [new StackBone { Name = "arm", X = 4, Y = 0, Z = 4, Layers = [0] }] };
        var parts = RiggedModel.Build(doc, doc.StackRig, new StackOptions());
        var pose = new Dictionary<string, (Quaternion Rotation, Vector3 Offset)> { ["arm"] = (StackPose.FromEuler(0, 90, 0), Vector3.Zero) };
        var world = StackPose.World(doc.StackRig, pose, thickness: 1);

        var posed = RiggedModel.Pose(parts, 8, 8, 1, world).Model;
        Assert.Equal((3, 3, 3), (posed.Width, posed.Height, posed.Depth));
        Assert.Equal(1, posed.SolidCount);
        Assert.Equal(Arm, posed.Get(1, 1, 1));
    }

    [Fact]
    public void Project_LandsOnTheVoxelInTheRenderedImage()
    {
        // A lone voxel: its top-centre must project onto (or next to) a drawn pixel, at several yaws and pitches.
        var model = VoxelModel.FromCells(5, 5, 5, Enumerable.Range(0, 125).Select(i => i == 2 + 5 * (2 + 5 * 3) ? Arm : 0u).ToArray());
        Assert.NotEqual(0u, model.Get(2, 3, 2));
        foreach (double yaw in new[] { 0.0, 30, 90 })
        foreach (double pitch in new[] { 35.0, 90 })
        {
            var image = StackRenderer.Render(model, yaw, pitch);
            var (x, y) = StackRenderer.Project(model, new Vector3(2.5f, 4f, 2.5f), yaw, pitch);
            int px = (int)Math.Floor(x), py = (int)Math.Floor(y);
            bool hit = false;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (px + dx >= 0 && py + dy >= 0 && px + dx < image.Width && py + dy < image.Height &&
                    image.Pixels[(py + dy) * image.Width + px + dx] != 0) hit = true;
            Assert.True(hit, $"yaw {yaw}, pitch {pitch}: projected to ({x:0.00}, {y:0.00}), no drawn pixel there");
        }
    }

    // ---- Rigged .glb ----

    [Fact]
    public void RiggedGlb_HasTheSkeletonAnimationsAndAlignedBuffers()
    {
        var doc = Figure();
        string path = Path.Combine(_dir, "rig.glb");
        var result = ModelExporter.Export(doc, path, new ModelExportOptions { Stack = new StackOptions() });
        Assert.Equal(new[] { path }, result.Files);
        var (root, bin) = ReadGlb(File.ReadAllBytes(path));

        // Nodes: the root named after the file, then the bones in rig order.
        var rootNode = Node(root, 0);
        Assert.Equal("rig", rootNode.GetProperty("name").GetString());
        Assert.Equal(new[] { 1 }, rootNode.GetProperty("children").EnumerateArray().Select(c => c.GetInt32()).ToArray());
        int body = NodeIndex(root, "body"), arm = NodeIndex(root, "arm"), head = NodeIndex(root, "head");
        Assert.Equal(new[] { arm, head }, Node(root, body).GetProperty("children").EnumerateArray().Select(c => c.GetInt32()).ToArray());

        // Rest translations: child pivot minus parent pivot, in voxels x 0.1. Body is the root at the origin.
        AssertNear(new double[] { 0, 0, 0 }, Vec(Node(root, body).GetProperty("translation")));
        AssertNear(new double[] { 0.1, 0.1, -0.1 }, Vec(Node(root, arm).GetProperty("translation")));
        AssertNear(new double[] { -0.1, 0.2, 0.2 }, Vec(Node(root, head).GetProperty("translation")));

        // Loop flags on the root, and one animation per StackAnimation.
        Assert.True(rootNode.GetProperty("extras").GetProperty("stackRig").GetProperty("loop").GetProperty("wave").GetBoolean());
        var animations = root.GetProperty("animations").EnumerateArray().ToList();
        Assert.Single(animations);
        Assert.Equal("wave", animations[0].GetProperty("name").GetString());

        // Arm: a rotation only. Head: a rotation and a translation (it has offsets). Body has no keys.
        var channels = animations[0].GetProperty("channels").EnumerateArray().ToList();
        var samplers = animations[0].GetProperty("samplers").EnumerateArray().ToList();
        var paths = channels.Select(c => (Node: c.GetProperty("target").GetProperty("node").GetInt32(), Path: c.GetProperty("target").GetProperty("path").GetString())).ToList();
        Assert.Equal(3, channels.Count);
        Assert.Contains((arm, "rotation"), paths);
        Assert.Contains((head, "rotation"), paths);
        Assert.Contains((head, "translation"), paths);
        Assert.DoesNotContain((arm, "translation"), paths);
        Assert.DoesNotContain((body, "rotation"), paths);

        // The sampler input holds the key times in seconds, with the min and max glTF requires.
        var accessors = root.GetProperty("accessors");
        var armRotation = channels.First(c => c.GetProperty("target").GetProperty("node").GetInt32() == arm);
        var input = accessors[samplers[armRotation.GetProperty("sampler").GetInt32()].GetProperty("input").GetInt32()];
        Assert.Equal(0, Vec(input.GetProperty("min"))[0]);
        Assert.Equal(1, Vec(input.GetProperty("max"))[0]);
        Assert.Equal("VEC4", accessors[samplers[armRotation.GetProperty("sampler").GetInt32()].GetProperty("output").GetInt32()].GetProperty("type").GetString());

        // Buffers: every view is 4-byte aligned, animation views have no target, and the binary chunk is padded.
        var views = root.GetProperty("bufferViews").EnumerateArray().ToList();
        foreach (var view in views) Assert.Equal(0, view.GetProperty("byteOffset").GetInt32() % 4);
        Assert.False(input.TryGetProperty("bufferView", out _) && views[input.GetProperty("bufferView").GetInt32()].TryGetProperty("target", out _));
        Assert.Equal(bin.Length, root.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32());
    }

    [Fact]
    public void RiggedGlb_IsWrittenForTheValidatorCheck()
    {
        // Kept at a fixed temp path so the official glTF validator can be run on it by hand.
        string path = Path.Combine(Path.GetTempPath(), "rig-test.glb");
        ModelExporter.Export(Figure(), path, new ModelExportOptions { Stack = new StackOptions(), WriteViewer = true });
        Assert.True(File.Exists(path));
        Assert.Contains("AnimationMixer", File.ReadAllText(ModelExporter.ViewerPath(path)));
    }

    [Fact]
    public void Export_PlanesWithARig_IsRefusedOnlyWhenRiggedIsExplicit()
    {
        var doc = Figure();
        string path = Path.Combine(_dir, "planes.glb");
        Assert.Throws<ArgumentException>(() => ModelExporter.Export(doc, path, new ModelExportOptions { Style = ModelStyle.Planes, Rigged = true }));

        // Automatic (null) with planes ignores the rig and writes unrigged planes.
        var auto = ModelExporter.Export(doc, path, new ModelExportOptions { Style = ModelStyle.Planes, Stack = new StackOptions() });
        Assert.True(File.Exists(auto.Files[0]));
        var (root, _) = ReadGlb(File.ReadAllBytes(path));
        Assert.False(root.TryGetProperty("animations", out _));
    }

    [Fact]
    public void Export_RiggedWithoutARig_IsAnError()
    {
        var doc = SpriteDocument.Create(8, 8);
        doc.GetCel(0, 0).Set(1, 1, Body);
        Assert.Throws<InvalidOperationException>(() => ModelExporter.Export(doc, Path.Combine(_dir, "x.glb"), new ModelExportOptions { Rigged = true }));
    }
}
