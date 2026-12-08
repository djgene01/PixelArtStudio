using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;

namespace PixelArtStudio.Tests;

/// <summary>The shared rig preview: posing, the joint markers and the rest pose render.</summary>
public class RigPreviewTests
{
    private const uint Body = 0xFF3050C0, Arm = 0xFFC04040, White = 0xFFFFFFFF;

    /// <summary>Three slices; a 4x4 body (layer 0) is the root and an arm pixel (layer 1) hangs off it and turns in "wave".</summary>
    private static (IReadOnlyList<RigPart> Parts, StackRig Rig) Figure()
    {
        var doc = SpriteDocument.Create(8, 8);
        doc.AddFrame(0);
        doc.AddFrame(1);
        doc.AddLayer(0, "Arm");
        for (int f = 0; f < 3; f++)
        {
            for (int j = 2; j < 6; j++)
            for (int i = 2; i < 6; i++)
                doc.GetCel(f, 0).Set(i, j, Body);
        }
        doc.GetCel(1, 1).Set(6, 3, Arm);
        doc.GetCel(2, 1).Set(6, 3, Arm);

        var rig = new StackRig
        {
            Bones =
            [
                new StackBone { Name = "body", X = 4, Y = 0, Z = 4, Layers = [0] },
                new StackBone { Name = "arm", Parent = "body", X = 5, Y = 1, Z = 3, Layers = [1] },
            ],
            Animations =
            [
                new StackAnimation { Name = "wave", Keys = [new StackKey(0, "arm"), new StackKey(1000, "arm", Rz: 90)] },
            ],
        };
        doc.StackRig = rig;
        return (RiggedModel.Build(doc, rig, new StackOptions()), rig);
    }

    private static int Count(PixelBuffer image, uint colour) => image.Pixels.Count(p => p == colour);

    [Fact]
    public void RestPose_RendersTheBody()
    {
        var (parts, rig) = Figure();
        var posed = RigPreview.Pose(parts, rig, null, 0);

        var image = RigPreview.Render(posed, rig, 30, 35, showJoints: false);

        Assert.True(image.Pixels.Any(p => p != 0), "the rest pose draws nothing");
        Assert.Equal(0, Count(image, White));
    }

    [Fact]
    public void ShowJoints_AddsAMarkerPerBone()
    {
        var (parts, rig) = Figure();
        var posed = RigPreview.Pose(parts, rig, null, 0);

        var plain = RigPreview.Render(posed, rig, 30, 35, showJoints: false);
        var marked = RigPreview.Render(posed, rig, 30, 35, showJoints: true);

        Assert.Equal(2, RigPreview.Joints(posed, rig, 30, 35).Count);
        Assert.Equal(0, Count(plain, White));
        Assert.True(Count(marked, White) >= 2, "each joint should show a white marker centre");
    }

    [Fact]
    public void AnimatedPose_DiffersFromTheRestPose()
    {
        var (parts, rig) = Figure();
        var animation = rig.Animations[0];

        var rest = RigPreview.Render(RigPreview.Pose(parts, rig, null, 0), rig, 30, 35, showJoints: false);
        var turned = RigPreview.Render(RigPreview.Pose(parts, rig, animation, 1000), rig, 30, 35, showJoints: false);

        Assert.False(rest.Pixels.SequenceEqual(turned.Pixels));
    }

    [Fact]
    public void DrawJoint_AtTheEdge_DoesNotThrow()
    {
        var image = new PixelBuffer(2, 2);

        RigPreview.DrawJoint(image, -1, -1);
        RigPreview.DrawJoint(image, 1, 1);

        Assert.Equal(White, image.Pixels[3]);
    }
}
