using System.Numerics;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

/// <summary>Pose maths for stack rigs: Euler rotations, sampled animation poses and bone world transforms.</summary>
public static class StackPose
{
    /// <summary>Rotation for Euler angles in degrees, in three.js order 'XYZ' (the matrix Rx * Ry * Rz on column vectors).</summary>
    public static Quaternion FromEuler(double rx, double ry, double rz)
    {
        const double ToRadians = Math.PI / 180;
        return Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)(rx * ToRadians)) *
               Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(ry * ToRadians)) *
               Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(rz * ToRadians));
    }

    /// <summary>
    /// The local pose of every bone at <paramref name="timeMs"/>. A looping animation wraps time after its duration, a
    /// non-looping one holds its end poses. Bones without keys (and a null animation) get the identity and zero offset.
    /// Between two keys of a bone the rotation is slerped (shortest path) and the offset is lerped.
    /// </summary>
    public static IReadOnlyDictionary<string, (Quaternion Rotation, Vector3 Offset)> Sample(StackRig rig, StackAnimation? animation, double timeMs)
    {
        var result = new Dictionary<string, (Quaternion Rotation, Vector3 Offset)>(StringComparer.Ordinal);
        double duration = animation?.DurationMs ?? 0;
        bool loop = animation is { Loop: true } && duration > 0;
        double t = animation == null ? 0 : loop ? ((timeMs % duration) + duration) % duration : Math.Clamp(timeMs, 0, duration);
        foreach (var bone in rig.Bones)
        {
            var keys = animation == null ? new List<StackKey>() : KeysFor(animation, bone.Name);
            result[bone.Name] = keys.Count == 0 ? (Quaternion.Identity, Vector3.Zero) : SampleBone(keys, t, loop, duration);
        }
        return result;
    }

    /// <summary>
    /// The model-space transform of every bone. The local transform of a bone is translate(-pivot) * rotate * translate(pivot +
    /// offset), and a bone's world transform is its local one followed by its parent's world transform (row vectors, so
    /// <c>Vector3.Transform(v, M)</c> applies it). A pivot's Y is multiplied by <paramref name="thickness"/>; offsets are already in voxels.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bones form a parent cycle.</exception>
    public static IReadOnlyDictionary<string, Matrix4x4> World(StackRig rig, IReadOnlyDictionary<string, (Quaternion Rotation, Vector3 Offset)> pose, int thickness)
    {
        var byName = rig.Bones.ToDictionary(b => b.Name, StringComparer.Ordinal);
        var result = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);

        Matrix4x4 Resolve(StackBone bone, int depth)
        {
            if (result.TryGetValue(bone.Name, out var done)) return done;
            if (depth > rig.Bones.Count) throw new InvalidOperationException($"Bone '{bone.Name}' is in a parent cycle.");
            var (rotation, offset) = pose.TryGetValue(bone.Name, out var posed) ? posed : (Quaternion.Identity, Vector3.Zero);
            var pivot = new Vector3((float)bone.X, (float)(bone.Y * thickness), (float)bone.Z);
            var local = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(pivot + offset);
            var world = bone.Parent != null && byName.TryGetValue(bone.Parent, out var parent)
                ? local * Resolve(parent, depth + 1)
                : local;
            result[bone.Name] = world;
            return world;
        }

        foreach (var bone in rig.Bones) Resolve(bone, 0);
        return result;
    }

    /// <summary>The keys of one bone, sorted by time; of keys that share a time the last one is kept.</summary>
    internal static List<StackKey> KeysFor(StackAnimation animation, string bone)
    {
        var keys = new List<StackKey>();
        foreach (var key in animation.Keys.Where(k => k.Bone == bone).OrderBy(k => k.TimeMs))
        {
            if (keys.Count > 0 && keys[^1].TimeMs == key.TimeMs) keys[^1] = key;
            else keys.Add(key);
        }
        return keys;
    }

    /// <summary>Samples one bone's sorted, non-empty keys at <paramref name="t"/> (already wrapped or clamped to the duration).</summary>
    private static (Quaternion Rotation, Vector3 Offset) SampleBone(IReadOnlyList<StackKey> keys, double t, bool loop, double duration)
    {
        int n = keys.Count;
        bool wrap = loop && n >= 2;
        if (t <= keys[0].TimeMs)
            return wrap
                ? Blend(keys[n - 1], keys[0], keys[n - 1].TimeMs - duration, keys[0].TimeMs, t)
                : Pose(keys[0]);
        if (t >= keys[n - 1].TimeMs)
            return wrap
                ? Blend(keys[n - 1], keys[0], keys[n - 1].TimeMs, keys[0].TimeMs + duration, t)
                : Pose(keys[n - 1]);
        for (int i = 0; i + 1 < n; i++)
            if (t <= keys[i + 1].TimeMs) return Blend(keys[i], keys[i + 1], keys[i].TimeMs, keys[i + 1].TimeMs, t);
        return Pose(keys[n - 1]);
    }

    private static (Quaternion Rotation, Vector3 Offset) Blend(StackKey a, StackKey b, double timeA, double timeB, double t)
    {
        double span = timeB - timeA;
        float f = span <= 0 ? 0 : (float)Math.Clamp((t - timeA) / span, 0, 1);
        var from = FromEuler(a.Rx, a.Ry, a.Rz);
        var to = FromEuler(b.Rx, b.Ry, b.Rz);
        if (Quaternion.Dot(from, to) < 0) to = -to;
        return (Quaternion.Slerp(from, to, f), Vector3.Lerp(Offset(a), Offset(b), f));
    }

    private static (Quaternion Rotation, Vector3 Offset) Pose(StackKey key) =>
        (FromEuler(key.Rx, key.Ry, key.Rz), Offset(key));

    private static Vector3 Offset(StackKey key) => new((float)key.Dx, (float)key.Dy, (float)key.Dz);
}
