using System.Numerics;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

/// <summary>A rig posed at one time: the posed model, the bones' world transforms, and the canvas size they were posed in.</summary>
public sealed record PosedRig(PosedModel Posed, IReadOnlyDictionary<string, Matrix4x4> World, int Width, int Depth, int Thickness);

/// <summary>
/// Poses a stack rig and draws it for previews (the 3D model window and view_stack_pose). Joints are the bones' pivots:
/// where a pivot lands after the pose, in the image <see cref="StackRenderer.Render"/> makes.
/// </summary>
public static class RigPreview
{
    /// <summary>Poses the rig at <paramref name="timeMs"/>; a null animation is the rest pose.</summary>
    /// <param name="parts">The parts from <see cref="RiggedModel.Build"/>, one per bone.</param>
    public static PosedRig Pose(IReadOnlyList<RigPart> parts, StackRig rig, StackAnimation? animation, double timeMs)
    {
        if (parts.Count == 0) throw new ArgumentException("A rig needs at least one part.", nameof(parts));
        var first = parts[0].Model;
        var world = StackPose.World(rig, StackPose.Sample(rig, animation, timeMs), first.Thickness);
        var posed = RiggedModel.Pose(parts, first.Width, first.Depth, first.Height, world);
        return new PosedRig(posed, world, first.Width, first.Depth, first.Thickness);
    }

    /// <summary>Where each bone's pivot lands, in continuous image coordinates of <see cref="StackRenderer.Render"/> for the same yaw and pitch.</summary>
    public static List<(string Bone, double X, double Y)> Joints(PosedRig posed, StackRig rig, double yawDegrees, double pitchDegrees)
    {
        var centre = new Vector3(posed.Width / 2f, 0, posed.Depth / 2f);
        var joints = new List<(string Bone, double X, double Y)>();
        foreach (var bone in rig.Bones)
        {
            if (!posed.World.TryGetValue(bone.Name, out var world)) continue;
            // The pivot in canvas units, moved by the pose, then into the posed grid's cell coordinates (RiggedModel.Pose).
            var pivot = new Vector3((float)bone.X, (float)(bone.Y * posed.Thickness), (float)bone.Z);
            var cell = Vector3.Transform(pivot, world) - centre - posed.Posed.Origin;
            var (x, y) = StackRenderer.Project(posed.Posed.Model, cell, yawDegrees, pitchDegrees);
            joints.Add((bone.Name, x, y));
        }
        return joints;
    }

    /// <summary>The posed rig rendered by <see cref="StackRenderer.Render"/>, with a marker on each joint when asked.</summary>
    public static PixelBuffer Render(PosedRig posed, StackRig rig, double yawDegrees, double pitchDegrees, bool showJoints)
    {
        var image = StackRenderer.Render(posed.Posed.Model, yawDegrees, pitchDegrees);
        if (showJoints)
            foreach (var (_, x, y) in Joints(posed, rig, yawDegrees, pitchDegrees))
                DrawJoint(image, (int)Math.Floor(x), (int)Math.Floor(y));
        return image;
    }

    /// <summary>A joint marker: a 3x3 white square with a one-pixel black outline, centred on (x, y). Pixels outside the image are skipped.</summary>
    public static void DrawJoint(PixelBuffer image, int x, int y)
    {
        for (int j = -2; j <= 2; j++)
        for (int i = -2; i <= 2; i++)
            Put(image, x + i, y + j, 0xFF000000);
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
            Put(image, x + i, y + j, 0xFFFFFFFF);
    }

    private static void Put(PixelBuffer image, int x, int y, uint colour)
    {
        if ((uint)x < (uint)image.Width && (uint)y < (uint)image.Height) image.Set(x, y, colour);
    }
}
