using System.Numerics;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

/// <summary>One rigid part: the voxels of the layers one bone draws, untrimmed, in the rest pose.</summary>
public sealed record RigPart(StackBone Bone, VoxelModel Model);

/// <summary>
/// A posed model and where its grid starts, in the centred model space of <see cref="RiggedModel"/> (cell (0,0,0) covers
/// <see cref="Origin"/> to <see cref="Origin"/> + (1,1,1) in voxel units).
/// </summary>
public sealed record PosedModel(VoxelModel Model, Vector3 Origin);

/// <summary>
/// Rigid parts of a sprite-stacked model. Frames are the slices; every part keeps the whole canvas, so all parts share one
/// coordinate frame. Model space is centred like <see cref="VoxelMesher"/>: X and Z run from -Width/2 and -Depth/2, and Y
/// starts at 0 in voxels. A bone's pivot is <see cref="Pivot"/>.
/// </summary>
public static class RiggedModel
{
    /// <summary>Most cells a posed model may have.</summary>
    public const int MaxPoseCells = 8_000_000;

    /// <summary>
    /// Validates the rig and builds one part per bone from the layers that bone draws (<see cref="StackRig.BoneForLayer"/>).
    /// Parts are not trimmed, and a bone with no solid voxels still gets a part (its model is empty).
    /// </summary>
    /// <exception cref="ArgumentException">The rig is not valid for the sprite (see <see cref="StackRig.Validate"/>).</exception>
    public static IReadOnlyList<RigPart> Build(SpriteDocument doc, StackRig rig, StackOptions options)
    {
        rig.Validate(doc.Layers.Count);
        var parts = new List<RigPart>();
        foreach (var bone in rig.Bones)
        {
            var layers = Enumerable.Range(0, doc.Layers.Count).Where(l => ReferenceEquals(rig.BoneForLayer(l), bone)).ToList();
            parts.Add(new RigPart(bone, VoxelModel.BuildLayers(doc, options, layers, trim: false)));
        }
        return parts;
    }

    /// <summary>
    /// A bone's pivot in model space: X and Z are canvas x and y in pixels, centred on the canvas; Y is the height in slices
    /// (<see cref="StackBone.Y"/>) times the slice thickness, in voxels.
    /// </summary>
    public static Vector3 Pivot(StackBone bone, int width, int depth, int thickness) =>
        new((float)(bone.X - width / 2.0), (float)(bone.Y * thickness), (float)(bone.Z - depth / 2.0));

    /// <summary>
    /// The parts drawn at their posed transforms, as one voxel model for <see cref="StackRenderer"/>. Each part's transform
    /// is <paramref name="world"/>[bone] (from <see cref="StackPose.World"/>, in canvas units); it is applied about the
    /// canvas centre. The result's grid is the union of the posed parts' bounds, padded by one voxel, and is returned
    /// with its own origin at the grid's corner (returned in <see cref="PosedModel.Origin"/>). Where parts overlap, the later
    /// bone in rig order wins.
    /// </summary>
    /// <param name="width">Canvas width of the rest model, in voxels.</param>
    /// <param name="depth">Canvas depth of the rest model, in voxels.</param>
    /// <param name="height">Height of the rest model, in voxels (every part must be this tall).</param>
    /// <exception cref="ArgumentException">A part has a different size, or the posed grid would be over <see cref="MaxPoseCells"/> cells.</exception>
    public static PosedModel Pose(IReadOnlyList<RigPart> parts, int width, int depth, int height, IReadOnlyDictionary<string, Matrix4x4> world)
    {
        var centre = new Vector3(width / 2f, 0, depth / 2f);
        var posed = new List<(RigPart Part, Matrix4x4 Inverse, Vector3 Min, Vector3 Max)>();
        foreach (var part in parts)
        {
            if (part.Model.Width != width || part.Model.Depth != depth || part.Model.Height != height)
                throw new ArgumentException(
                    $"Part '{part.Bone.Name}' is {part.Model.Width}x{part.Model.Height}x{part.Model.Depth}, not {width}x{height}x{depth}.");
            if (part.Model.SolidCount == 0) continue;

            // Canvas units -> centred model units: p * T(centre) * M * T(-centre).
            var world1 = world.TryGetValue(part.Bone.Name, out var m) ? m : Matrix4x4.Identity;
            var forward = Matrix4x4.CreateTranslation(centre) * world1 * Matrix4x4.CreateTranslation(-centre);
            if (!Matrix4x4.Invert(forward, out var inverse)) continue;

            var (min, max) = SolidBounds(part.Model);
            var lo = new Vector3(float.MaxValue);
            var hi = new Vector3(float.MinValue);
            for (int corner = 0; corner < 8; corner++)
            {
                var p = new Vector3(
                    (corner & 1) == 0 ? min.X : max.X,
                    (corner & 2) == 0 ? min.Y : max.Y,
                    (corner & 4) == 0 ? min.Z : max.Z);
                var q = Vector3.Transform(p, forward);
                lo = Vector3.Min(lo, q);
                hi = Vector3.Max(hi, q);
            }
            posed.Add((part, inverse, lo, hi));
        }
        if (posed.Count == 0) return new PosedModel(VoxelModel.FromCells(0, 0, 0, []), Vector3.Zero);

        var gridLo = new Vector3(float.MaxValue);
        var gridHi = new Vector3(float.MinValue);
        foreach (var p in posed)
        {
            gridLo = Vector3.Min(gridLo, p.Min);
            gridHi = Vector3.Max(gridHi, p.Max);
        }
        // A tiny tolerance keeps rounding noise from a rotation (1e-7 past a whole number) from adding a voxel.
        const float Epsilon = 1e-3f;
        int ox = (int)MathF.Floor(gridLo.X + Epsilon) - 1, oy = (int)MathF.Floor(gridLo.Y + Epsilon) - 1, oz = (int)MathF.Floor(gridLo.Z + Epsilon) - 1;
        int gw = (int)MathF.Ceiling(gridHi.X - Epsilon) + 1 - ox, gh = (int)MathF.Ceiling(gridHi.Y - Epsilon) + 1 - oy, gd = (int)MathF.Ceiling(gridHi.Z - Epsilon) + 1 - oz;
        long total = (long)gw * gd * gh;
        if (total > MaxPoseCells)
            throw new ArgumentException($"The posed model would be {gw}x{gh}x{gd} voxels, over {MaxPoseCells:N0} cells. Pose it with smaller angles or a smaller sprite.");

        var cells = new uint[total];
        foreach (var (part, inverse, lo, hi) in posed)
        {
            int thickness = part.Model.Thickness;
            int i0 = Math.Max(0, (int)MathF.Floor(lo.X) - ox - 1), i1 = Math.Min(gw - 1, (int)MathF.Ceiling(hi.X) - ox + 1);
            int j0 = Math.Max(0, (int)MathF.Floor(lo.Y) - oy - 1), j1 = Math.Min(gh - 1, (int)MathF.Ceiling(hi.Y) - oy + 1);
            int k0 = Math.Max(0, (int)MathF.Floor(lo.Z) - oz - 1), k1 = Math.Min(gd - 1, (int)MathF.Ceiling(hi.Z) - oz + 1);
            for (int j = j0; j <= j1; j++)
            for (int k = k0; k <= k1; k++)
            for (int i = i0; i <= i1; i++)
            {
                // The cell centre, carried back to the part's rest pose.
                var rest = Vector3.Transform(new Vector3(ox + i + 0.5f, oy + j + 0.5f, oz + k + 0.5f), inverse);
                uint colour = part.Model.Get(
                    (int)MathF.Floor(rest.X + width / 2f),
                    (int)MathF.Floor(rest.Y / thickness),
                    (int)MathF.Floor(rest.Z + depth / 2f));
                if (colour != 0) cells[(long)j * gw * gd + k * gw + i] = colour;
            }
        }
        return new PosedModel(VoxelModel.FromCells(gw, gd, gh, cells), new Vector3(ox, oy, oz));
    }

    /// <summary>The bounds of a model's solid voxels in model space, as the corners of their cells.</summary>
    private static (Vector3 Min, Vector3 Max) SolidBounds(VoxelModel model)
    {
        int minX = int.MaxValue, maxX = int.MinValue, minS = int.MaxValue, maxS = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
        for (int s = 0; s < model.SliceCount; s++)
        for (int z = 0; z < model.Depth; z++)
        for (int x = 0; x < model.Width; x++)
        {
            if (model.Get(x, s, z) == 0) continue;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minS = Math.Min(minS, s); maxS = Math.Max(maxS, s);
            minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
        }
        float cx = model.Width / 2f, cz = model.Depth / 2f, t = model.Thickness;
        return (new Vector3(minX - cx, minS * t, minZ - cz), new Vector3(maxX + 1 - cx, (maxS + 1) * t, maxZ + 1 - cz));
    }
}
