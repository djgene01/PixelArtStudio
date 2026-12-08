namespace PixelArtStudio.Core.Model;

/// <summary>
/// A skeleton of rigid parts for a sprite-stacked model. Frames are the slices (frame 0 at the bottom); each layer is
/// drawn by one bone, which moves it as a whole. The rig is only a description: <see cref="Stacking.StackPose"/> turns
/// it into poses.
/// </summary>
public sealed class StackRig
{
    public const int MaxBones = 64, MaxAnimations = 32, MaxKeys = 4096;

    public List<StackBone> Bones { get; set; } = [];

    public List<StackAnimation> Animations { get; set; } = [];

    /// <summary>A deep copy.</summary>
    public StackRig Clone() => new()
    {
        Bones = Bones.Select(b => b.Clone()).ToList(),
        Animations = Animations.Select(a => a.Clone()).ToList(),
    };

    /// <summary>The bone with this name (ordinal, case-sensitive), or null.</summary>
    public StackBone? Find(string name) => Bones.Find(b => string.Equals(b.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// The bone that draws a layer: the bone whose <see cref="StackBone.Layers"/> contains it, otherwise the first root
    /// bone (no parent), otherwise null.
    /// </summary>
    public StackBone? BoneForLayer(int layer) =>
        Bones.FirstOrDefault(b => b.Layers.Contains(layer)) ?? Bones.FirstOrDefault(b => b.Parent == null);

    /// <summary>Repairs the rig after edits or a load, without throwing: see <see cref="Validate"/> for what must hold.</summary>
    /// <remarks>
    /// Drops bones with an empty or repeated name and layers that do not exist (<paramref name="layerCount"/>) or that another
    /// bone already draws; cuts parents that are missing or form a cycle; removes keys for unknown bones, negative times
    /// and non-finite values; drops unnamed or repeated animations; clamps every list to its Max limit.
    /// </remarks>
    public void Normalize(int layerCount)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Bones.RemoveAll(b => string.IsNullOrWhiteSpace(b.Name) || !names.Add(b.Name));
        while (Bones.Count > MaxBones) Bones.RemoveAt(Bones.Count - 1);

        var assigned = new HashSet<int>();
        foreach (var bone in Bones)
        {
            bone.Layers = bone.Layers.Where(l => l >= 0 && l < layerCount && assigned.Add(l)).ToList();
            if (!double.IsFinite(bone.X)) bone.X = 0;
            if (!double.IsFinite(bone.Y)) bone.Y = 0;
            if (!double.IsFinite(bone.Z)) bone.Z = 0;
        }

        foreach (var bone in Bones)
            if (bone.Parent != null && (bone.Parent == bone.Name || Find(bone.Parent) == null)) bone.Parent = null;
        foreach (var bone in Bones)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { bone.Name };
            for (var parent = bone.Parent; parent != null; parent = Find(parent)?.Parent)
            {
                if (seen.Add(parent)) continue;
                bone.Parent = null;
                break;
            }
        }

        var animationNames = new HashSet<string>(StringComparer.Ordinal);
        Animations.RemoveAll(a => string.IsNullOrWhiteSpace(a.Name) || !animationNames.Add(a.Name));
        while (Animations.Count > MaxAnimations) Animations.RemoveAt(Animations.Count - 1);
        foreach (var animation in Animations)
            animation.Keys = animation.Keys
                .Where(k => k.TimeMs >= 0 && Find(k.Bone) != null && IsFinite(k))
                .Take(MaxKeys).ToList();
    }

    /// <summary>
    /// Checks the rig and throws <see cref="ArgumentException"/> naming the first problem: no bones or too many; an empty or
    /// repeated bone name; a parent that does not exist or a parent cycle; a layer that does not exist (outside
    /// 0..<paramref name="layerCount"/>-1) or drawn by two bones; an empty or repeated animation name; too many keys; a key
    /// with a negative time, an unknown bone or a non-finite value.
    /// </summary>
    public void Validate(int layerCount)
    {
        if (Bones.Count == 0) throw new ArgumentException("A stack rig needs at least one bone.");
        if (Bones.Count > MaxBones) throw new ArgumentException($"A stack rig holds at most {MaxBones} bones.");
        if (Animations.Count > MaxAnimations) throw new ArgumentException($"A stack rig holds at most {MaxAnimations} animations.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bone in Bones)
        {
            if (string.IsNullOrWhiteSpace(bone.Name)) throw new ArgumentException("Every bone needs a name.");
            if (!names.Add(bone.Name)) throw new ArgumentException($"Two bones are named '{bone.Name}'.");
            if (!double.IsFinite(bone.X) || !double.IsFinite(bone.Y) || !double.IsFinite(bone.Z))
                throw new ArgumentException($"Bone '{bone.Name}' has a pivot that is not a finite number.");
        }
        foreach (var bone in Bones)
            if (bone.Parent != null && Find(bone.Parent) == null)
                throw new ArgumentException($"Bone '{bone.Name}' has parent '{bone.Parent}', which is not a bone.");
        foreach (var bone in Bones)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { bone.Name };
            for (var parent = bone.Parent; parent != null; parent = Find(parent)!.Parent)
                if (!seen.Add(parent)) throw new ArgumentException($"Bone '{bone.Name}' is in a parent cycle.");
        }

        var layers = new HashSet<int>();
        foreach (var bone in Bones)
            foreach (int layer in bone.Layers)
            {
                if (layer < 0 || layer >= layerCount)
                    throw new ArgumentException($"Bone '{bone.Name}' draws layer {layer}, which does not exist (the sprite has {layerCount}).");
                if (!layers.Add(layer)) throw new ArgumentException($"Layer {layer} is drawn by more than one bone.");
            }

        var animationNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var animation in Animations)
        {
            if (string.IsNullOrWhiteSpace(animation.Name)) throw new ArgumentException("Every animation needs a name.");
            if (!animationNames.Add(animation.Name)) throw new ArgumentException($"Two animations are named '{animation.Name}'.");
            if (animation.Keys.Count > MaxKeys) throw new ArgumentException($"Animation '{animation.Name}' holds at most {MaxKeys} keys.");
            foreach (var key in animation.Keys)
            {
                if (key.TimeMs < 0) throw new ArgumentException($"Animation '{animation.Name}' has a key at negative time {key.TimeMs} ms.");
                if (Find(key.Bone) == null) throw new ArgumentException($"Animation '{animation.Name}' animates '{key.Bone}', which is not a bone.");
                if (!IsFinite(key)) throw new ArgumentException($"Animation '{animation.Name}' has a key for '{key.Bone}' with a value that is not a finite number.");
            }
        }
    }

    private static bool IsFinite(StackKey key) =>
        double.IsFinite(key.Rx) && double.IsFinite(key.Ry) && double.IsFinite(key.Rz) &&
        double.IsFinite(key.Dx) && double.IsFinite(key.Dy) && double.IsFinite(key.Dz);
}

/// <summary>One rigid part. Its pivot is the joint it turns about; its layers are drawn with it.</summary>
public sealed class StackBone
{
    public string Name { get; set; } = "";

    /// <summary>The parent bone's name, or null for a root bone.</summary>
    public string? Parent { get; set; }

    /// <summary>Pivot X in model voxel units: canvas x in pixels (10.5 is the centre of pixel 10).</summary>
    public double X { get; set; }

    /// <summary>Pivot height in slices from the bottom of frame 0; multiplied by the slice thickness when built.</summary>
    public double Y { get; set; }

    /// <summary>Pivot Z in model voxel units: canvas y in pixels (the canvas bottom is +Z).</summary>
    public double Z { get; set; }

    /// <summary>Indices of the layers this bone draws. A layer belongs to at most one bone.</summary>
    public List<int> Layers { get; set; } = [];

    public StackBone Clone() => new() { Name = Name, Parent = Parent, X = X, Y = Y, Z = Z, Layers = [.. Layers] };
}

/// <summary>A named pose sequence. Keys may come in any order; each bone is interpolated between its own keys.</summary>
public sealed class StackAnimation
{
    public string Name { get; set; } = "";

    /// <summary>True: time wraps after <see cref="DurationMs"/>. False: the pose holds at the first and last key.</summary>
    public bool Loop { get; set; } = true;

    public List<StackKey> Keys { get; set; } = [];

    /// <summary>The time of the last key, or 0 when there are no keys.</summary>
    public int DurationMs => Keys.Count == 0 ? 0 : Keys.Max(k => k.TimeMs);

    public StackAnimation Clone() => new() { Name = Name, Loop = Loop, Keys = [.. Keys] };
}

/// <summary>
/// One bone's pose at one time. Rotation is in degrees, applied in three.js Euler order 'XYZ' (matrix Rx * Ry * Rz)
/// about the bone's pivot. Offset moves the bone in voxel units (X, Y up, Z), on the same axes as the pivot.
/// </summary>
public sealed record StackKey(int TimeMs, string Bone, double Rx = 0, double Ry = 0, double Rz = 0, double Dx = 0, double Dy = 0, double Dz = 0);
