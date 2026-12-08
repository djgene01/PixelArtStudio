using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;

namespace PixelArtStudio.Tests;

/// <summary>Stack rigs: pose maths, validation, persistence, layer remapping and undo.</summary>
public class StackRigTests
{
    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");

    private static void AssertSameRotation(Quaternion expected, Quaternion actual) =>
        Assert.True(MathF.Abs(Quaternion.Dot(expected, actual)) > 1 - 1e-5f, $"expected {expected}, got {actual}");

    /// <summary>A 16x16 sprite with three layers (0 body, 1 arm, 2 head) and a rig: body is the root, arm and head hang off it.</summary>
    private static SpriteDocument Figure()
    {
        var doc = SpriteDocument.Create(16, 16);
        doc.AddLayer(0, "Arm");
        doc.AddLayer(1, "Head");
        doc.StackRig = new StackRig
        {
            Bones =
            [
                new StackBone { Name = "body", X = 8, Y = 0, Z = 8, Layers = [0] },
                new StackBone { Name = "arm", Parent = "body", X = 12, Y = 2, Z = 8, Layers = [1] },
                new StackBone { Name = "head", Parent = "body", X = 8, Y = 4, Z = 8, Layers = [2] },
            ],
            Animations =
            [
                new StackAnimation
                {
                    Name = "wave",
                    Keys =
                    [
                        new StackKey(0, "arm", Rz: 0),
                        new StackKey(1000, "arm", Rz: 90, Dx: 1, Dy: -0.5, Dz: 0.25),
                    ],
                },
            ],
        };
        return doc;
    }

    private static StackRig Rig(params StackBone[] bones) => new() { Bones = [.. bones] };

    private static StackBone Bone(string name, string? parent = null, params int[] layers) => new() { Name = name, Parent = parent, Layers = [.. layers] };

    private static int ManifestVersion(MemoryStream stream)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        using var s = zip.GetEntry("manifest.json")!.Open();
        return JsonDocument.Parse(s).RootElement.GetProperty("version").GetInt32();
    }

    // ---- Pose maths ----

    [Fact]
    public void FromEuler_RotatesAboutX()
    {
        AssertNear(Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, StackPose.FromEuler(90, 0, 0)));
    }

    [Fact]
    public void FromEuler_UsesThreeJsXyzOrder()
    {
        // Rx * Ry * Rz: Ry turns +X into -Z, then Rx turns -Z into +Y. The other order would give -Z.
        AssertNear(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, StackPose.FromEuler(90, 90, 0)));
    }

    [Fact]
    public void Sample_SlerpsBetweenKeys_AndLoopsOrHolds()
    {
        var doc = Figure();
        var rig = doc.StackRig!;
        var wave = rig.Animations[0];

        var halfway = StackPose.Sample(rig, wave, 500)["arm"];
        AssertSameRotation(StackPose.FromEuler(0, 0, 45), halfway.Rotation);
        AssertNear(new Vector3(0.5f, -0.25f, 0.125f), halfway.Offset);

        AssertSameRotation(StackPose.FromEuler(0, 0, 45), StackPose.Sample(rig, wave, 1500)["arm"].Rotation);

        wave.Loop = false;
        AssertSameRotation(StackPose.FromEuler(0, 0, 90), StackPose.Sample(rig, wave, 1500)["arm"].Rotation);
        AssertSameRotation(Quaternion.Identity, StackPose.Sample(rig, wave, -300)["arm"].Rotation);

        // A bone without keys stays at rest.
        AssertNear(Vector3.Zero, StackPose.Sample(rig, wave, 500)["head"].Offset);
        Assert.Equal(Quaternion.Identity, StackPose.Sample(rig, null, 500)["body"].Rotation);
    }

    [Fact]
    public void World_ChildInheritsParentRotation()
    {
        var rig = Rig(
            new StackBone { Name = "parent", X = 0, Y = 0, Z = 0 },
            new StackBone { Name = "child", Parent = "parent", X = 2, Y = 0, Z = 0 });
        var pose = new Dictionary<string, (Quaternion Rotation, Vector3 Offset)>
        {
            ["parent"] = (StackPose.FromEuler(0, 0, 90), Vector3.Zero),
        };

        var world = StackPose.World(rig, pose, thickness: 1);
        AssertNear(new Vector3(0, 3, 0), Vector3.Transform(new Vector3(3, 0, 0), world["child"]));
    }

    [Fact]
    public void World_RotatesAboutThePivotAndScalesPivotHeightByThickness()
    {
        var rig = Rig(new StackBone { Name = "arm", X = 2, Y = 1, Z = 0 });
        var pose = new Dictionary<string, (Quaternion Rotation, Vector3 Offset)>
        {
            ["arm"] = (StackPose.FromEuler(0, 0, 90), Vector3.Zero),
        };

        // The pivot is (2, 3, 0) with thickness 3; the point (3, 3, 0) is one unit right of it and turns to one unit up.
        var world = StackPose.World(rig, pose, thickness: 3);
        AssertNear(new Vector3(2, 4, 0), Vector3.Transform(new Vector3(3, 3, 0), world["arm"]));
    }

    // ---- Validation ----

    [Fact]
    public void Validate_AcceptsAValidRig()
    {
        Figure().StackRig!.Validate(3);
    }

    [Fact]
    public void Validate_RejectsBrokenRigs()
    {
        var duplicate = Rig(Bone("a"), Bone("a"));
        Assert.Throws<ArgumentException>(() => duplicate.Validate(1));

        var unknownParent = Rig(Bone("a", parent: "ghost"));
        Assert.Throws<ArgumentException>(() => unknownParent.Validate(1));

        var cycle = Rig(Bone("a", parent: "b"), Bone("b", parent: "a"));
        Assert.Throws<ArgumentException>(() => cycle.Validate(1));

        var layerTwice = Rig(Bone("a", layers: 0), Bone("b", layers: 0));
        Assert.Throws<ArgumentException>(() => layerTwice.Validate(2));

        var layerMissing = Rig(Bone("a", layers: 5));
        Assert.Throws<ArgumentException>(() => layerMissing.Validate(2));

        var unknownKeyBone = Figure().StackRig!;
        unknownKeyBone.Animations[0].Keys.Add(new StackKey(0, "tail"));
        Assert.Throws<ArgumentException>(() => unknownKeyBone.Validate(3));
    }

    // ---- Persistence ----

    [Fact]
    public void ProjectFile_RoundTripsARig_AndWritesVersion5()
    {
        var doc = Figure();
        var stream = new MemoryStream();
        ProjectFile.Write(doc, stream);
        Assert.Equal(5, ManifestVersion(stream));

        stream.Position = 0;
        var loaded = ProjectFile.Read(stream).StackRig!;
        var original = doc.StackRig!;
        Assert.Equal(original.Bones.Select(b => (b.Name, b.Parent, b.X, b.Y, b.Z, b.Layers.ToArray())),
                     loaded.Bones.Select(b => (b.Name, b.Parent, b.X, b.Y, b.Z, b.Layers.ToArray())));
        Assert.Equal(original.Animations[0].Name, loaded.Animations[0].Name);
        Assert.Equal(original.Animations[0].Loop, loaded.Animations[0].Loop);
        Assert.Equal(original.Animations[0].Keys, loaded.Animations[0].Keys);
    }

    [Fact]
    public void ProjectFile_RigFreeFilesKeepTheirVersion()
    {
        var doc = SpriteDocument.Create(16, 16);
        var stream = new MemoryStream();
        ProjectFile.Write(doc, stream);
        Assert.Equal(1, ManifestVersion(stream));

        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        using var s = new StreamReader(zip.GetEntry("manifest.json")!.Open());
        Assert.DoesNotContain("stackRig", s.ReadToEnd());
    }

    // ---- Document operations ----

    [Fact]
    public void Clone_DeepCopiesTheRig()
    {
        var doc = Figure();
        var copy = doc.Clone();
        copy.StackRig!.Bones[0].Layers.Add(9);
        copy.StackRig.Animations[0].Keys.Add(new StackKey(2000, "arm"));
        Assert.Equal(new[] { 0 }, doc.StackRig!.Bones[0].Layers);
        Assert.Equal(2, doc.StackRig.Animations[0].Keys.Count);
    }

    [Fact]
    public void LayerChanges_RemapBoneLayers()
    {
        var doc = Figure();
        doc.AddLayer(-1, "Below");
        Assert.Equal(new[] { 1 }, doc.StackRig!.Bones[0].Layers);
        Assert.Equal(new[] { 2 }, doc.StackRig.Bones[1].Layers);
        Assert.Equal(new[] { 3 }, doc.StackRig.Bones[2].Layers);

        doc.DeleteLayer(2);
        Assert.Empty(doc.StackRig.Bones[1].Layers);
        Assert.Equal(new[] { 2 }, doc.StackRig.Bones[2].Layers);
    }

    [Fact]
    public void Normalize_DropsUnknownLayersAndDuplicates()
    {
        var doc = Figure();
        doc.StackRig!.Bones[0].Layers = [0, 7, 0];
        doc.Normalize();
        Assert.Equal(new[] { 0 }, doc.StackRig.Bones[0].Layers);
        Assert.Equal(new[] { 1 }, doc.StackRig.Bones[1].Layers);
    }

    [Fact]
    public void Undo_RestoresTheRig()
    {
        var studio = new FakeStudio(32, 32);
        studio.EditMeta("Stack rig", d => d.StackRig = Rig(Bone("body", layers: 0)));
        Assert.NotNull(studio.Document.StackRig);
        studio.Undo();
        Assert.Null(studio.Document.StackRig);
        studio.Redo();
        Assert.Single(studio.Document.StackRig!.Bones);
    }
}
