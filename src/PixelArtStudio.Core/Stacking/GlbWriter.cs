using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

/// <summary>
/// Writes sprite stacks as binary glTF 2.0 (<c>.glb</c>), which three.js loads with <c>GLTFLoader</c>.
/// The origin is at the centre of the model's base and +Y is up.
/// </summary>
public static class GlbWriter
{
    /// <summary>Largest side of the slice texture of a stacked-planes model.</summary>
    public const int MaxTextureSize = 8192;

    /// <summary>Planes per voxel of height. More than one closes the gaps that show between slices at an angle.</summary>
    public const int PlanesPerVoxel = 4;

    private const int Float = 5126, UnsignedShort = 5123, UnsignedInt = 5125;
    private const int ArrayBuffer = 34962, ElementArrayBuffer = 34963, Nearest = 9728, ClampToEdge = 33071;

    /// <summary>A solid mesh with one vertex colour per face.</summary>
    /// <param name="voxelSize">Length of a voxel side in glTF units.</param>
    /// <param name="unlit">Show the exact pixel colours, ignoring scene lights (KHR_materials_unlit).</param>
    public static byte[] Voxels(IReadOnlyList<MeshQuad> quads, float voxelSize, bool unlit, string name)
    {
        var gltf = new Builder();
        var attributes = QuadAttributes(gltf, quads, Vector3.Zero, voxelSize, out int indices);
        return gltf.Finish(name, attributes, indices, Material(unlit));
    }

    /// <summary>The quads of one rigid part, with <paramref name="mesh"/>'s bone.</summary>
    /// <param name="Bone">The bone the quads are drawn by; its pivot is the mesh origin.</param>
    /// <param name="Quads">The part's surface in model space (see <see cref="RiggedModel.Pivot"/>).</param>
    public sealed record RigMesh(StackBone Bone, IReadOnlyList<MeshQuad> Quads);

    /// <summary>
    /// A rigged model: a root node named <paramref name="name"/> (scene root, no transform) whose children are the root
    /// bones; one node per bone, placed at its pivot relative to its parent and holding its quads relative to its pivot;
    /// and one glTF animation per <see cref="StackAnimation"/> with a rotation channel per bone that has keys and a
    /// translation channel for bones whose keys move them. Animations with no keys for any bone are left out. The root
    /// node's extras say which animations loop: <c>extras.stackRig.loop</c>.
    /// </summary>
    /// <param name="parts">One entry per bone that has geometry; bones without an entry get no mesh.</param>
    /// <param name="width">Model width in voxels (X), as the parts were built.</param>
    /// <param name="depth">Model depth in voxels (Z).</param>
    /// <param name="thickness">Slice thickness in voxels, which scales the pivots' Y.</param>
    /// <param name="voxelSize">Length of a voxel side in glTF units.</param>
    public static byte[] Rigged(IReadOnlyList<RigMesh> parts, StackRig rig, int width, int depth, int thickness, float voxelSize, bool unlit, string name)
    {
        var gltf = new Builder();
        var meshes = new JsonArray();
        var nodes = new JsonArray();
        nodes.Add((JsonNode?)null); // the root, filled in below
        var pivots = rig.Bones.ToDictionary(b => b.Name, b => RiggedModel.Pivot(b, width, depth, thickness), StringComparer.Ordinal);
        var nodeOf = rig.Bones.Select((b, i) => (b.Name, Node: i + 1)).ToDictionary(p => p.Name, p => p.Node, StringComparer.Ordinal);
        var rest = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        var quadsOf = parts.ToDictionary(part => part.Bone.Name, part => part.Quads, StringComparer.Ordinal);

        foreach (var bone in rig.Bones)
        {
            var pivot = pivots[bone.Name];
            var parentPivot = bone.Parent != null && pivots.TryGetValue(bone.Parent, out var parentAt) ? parentAt : Vector3.Zero;
            rest[bone.Name] = (pivot - parentPivot) * voxelSize;
            var node = new JsonObject
            {
                ["name"] = bone.Name,
                ["translation"] = new JsonArray(rest[bone.Name].X, rest[bone.Name].Y, rest[bone.Name].Z),
            };
            var children = new JsonArray();
            foreach (var child in rig.Bones.Where(c => c.Parent == bone.Name)) children.Add(nodeOf[child.Name]);
            if (children.Count > 0) node["children"] = children;
            if (quadsOf.TryGetValue(bone.Name, out var quads) && quads.Count > 0)
            {
                var attributes = QuadAttributes(gltf, quads, pivot, voxelSize, out int indices);
                node["mesh"] = meshes.Count;
                meshes.Add(new JsonObject
                {
                    ["name"] = bone.Name,
                    ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = attributes, ["indices"] = indices, ["material"] = 0 }),
                });
            }
            nodes.Add(node);
        }

        var loops = new JsonObject();
        var animations = new JsonArray();
        foreach (var animation in rig.Animations)
        {
            var channels = new JsonArray();
            var samplers = new JsonArray();
            foreach (var bone in rig.Bones)
            {
                var keys = StackPose.KeysFor(animation, bone.Name);
                if (keys.Count == 0) continue;
                int times = gltf.Scalars(keys.Select(k => k.TimeMs / 1000f).ToArray());

                var rotations = new Quaternion[keys.Count];
                for (int i = 0; i < keys.Count; i++)
                {
                    rotations[i] = StackPose.FromEuler(keys[i].Rx, keys[i].Ry, keys[i].Rz);
                    // Take the shorter way between neighbours (q and -q are the same rotation).
                    if (i > 0 && Quaternion.Dot(rotations[i - 1], rotations[i]) < 0) rotations[i] = -rotations[i];
                }
                samplers.Add(new JsonObject { ["input"] = times, ["output"] = gltf.Quaternions(rotations), ["interpolation"] = "LINEAR" });
                channels.Add(Channel(samplers.Count - 1, nodeOf[bone.Name], "rotation"));

                if (keys.Any(k => k.Dx != 0 || k.Dy != 0 || k.Dz != 0))
                {
                    var moves = keys.Select(k => rest[bone.Name] + new Vector3((float)k.Dx, (float)k.Dy, (float)k.Dz) * voxelSize).ToArray();
                    samplers.Add(new JsonObject { ["input"] = times, ["output"] = gltf.Translations(moves), ["interpolation"] = "LINEAR" });
                    channels.Add(Channel(samplers.Count - 1, nodeOf[bone.Name], "translation"));
                }
            }
            if (channels.Count == 0) continue;
            animations.Add(new JsonObject { ["name"] = animation.Name, ["channels"] = channels, ["samplers"] = samplers });
            loops[animation.Name] = animation.Loop;
        }

        var rootChildren = new JsonArray();
        foreach (var bone in rig.Bones.Where(b => b.Parent == null)) rootChildren.Add(nodeOf[bone.Name]);
        nodes[0] = new JsonObject
        {
            ["name"] = name,
            ["children"] = rootChildren,
            ["extras"] = new JsonObject { ["stackRig"] = new JsonObject { ["loop"] = loops } },
        };

        if (unlit) gltf.Json["extensionsUsed"] = new JsonArray("KHR_materials_unlit");
        gltf.Json["scene"] = 0;
        gltf.Json["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) });
        gltf.Json["nodes"] = nodes;
        if (meshes.Count > 0) gltf.Json["meshes"] = meshes;
        gltf.Json["materials"] = new JsonArray(Material(unlit));
        if (animations.Count > 0) gltf.Json["animations"] = animations;
        return gltf.Pack();
    }

    private static JsonObject Channel(int sampler, int node, string path) =>
        new() { ["sampler"] = sampler, ["target"] = new JsonObject { ["node"] = node, ["path"] = path } };

    /// <summary>
    /// The classic sprite-stacking look: textured, alpha-tested horizontal planes (<see cref="PlanesPerVoxel"/> per voxel
    /// of height), with all slices in
    /// one embedded nearest-filtered texture. Best seen from above or at an angle; it is see-through from the side.
    /// </summary>
    /// <exception cref="InvalidOperationException">The slices do not fit a <see cref="MaxTextureSize"/> texture.</exception>
    public static byte[] Planes(VoxelModel model, float voxelSize, bool unlit, string name)
    {
        var (atlas, columns) = Atlas(model);
        int cellWidth = model.Width + 2, cellHeight = model.Depth + 2;
        int planes = model.Height * PlanesPerVoxel;
        var positions = new Vector3[planes * 4];
        var normals = new Vector3[planes * 4];
        var uvs = new Vector2[planes * 4];
        float x = model.Width / 2f, z = model.Depth / 2f;

        for (int plane = 0; plane < planes; plane++)
        {
            int slice = plane / (model.Thickness * PlanesPerVoxel);
            float y = (plane + 1) / (float)PlanesPerVoxel;
            // Counter-clockwise seen from above: front left, front right, back right, back left.
            Vector3[] corners = [new(-x, y, z), new(x, y, z), new(x, y, -z), new(-x, y, -z)];
            float u0 = (slice % columns * cellWidth + 1) / (float)atlas.Width;
            float v0 = (slice / columns * cellHeight + 1) / (float)atlas.Height;
            float u1 = u0 + model.Width / (float)atlas.Width, v1 = v0 + model.Depth / (float)atlas.Height;
            Vector2[] corner = [new(u0, v1), new(u1, v1), new(u1, v0), new(u0, v0)];
            for (int v = 0; v < 4; v++)
            {
                positions[plane * 4 + v] = corners[v] * voxelSize;
                normals[plane * 4 + v] = Vector3.UnitY;
                uvs[plane * 4 + v] = corner[v];
            }
        }

        var gltf = new Builder();
        var attributes = new JsonObject
        {
            ["POSITION"] = gltf.Positions(positions),
            ["NORMAL"] = gltf.Vectors(normals),
            ["TEXCOORD_0"] = gltf.Accessor(Bytes(w => { foreach (var uv in uvs) { w.Write(uv.X); w.Write(uv.Y); } }), ArrayBuffer, Float,
                uvs.Length, "VEC2"),
        };
        int indices = gltf.QuadIndices(planes);

        using var png = new MemoryStream();
        ImageExporter.WritePng(atlas, png);
        gltf.Json["images"] = new JsonArray(new JsonObject { ["bufferView"] = gltf.View(png.ToArray(), null), ["mimeType"] = "image/png" });
        gltf.Json["samplers"] = new JsonArray(new JsonObject
        {
            ["magFilter"] = Nearest, ["minFilter"] = Nearest, ["wrapS"] = ClampToEdge, ["wrapT"] = ClampToEdge,
        });
        gltf.Json["textures"] = new JsonArray(new JsonObject { ["source"] = 0, ["sampler"] = 0 });

        var material = Material(unlit);
        material["pbrMetallicRoughness"]!["baseColorTexture"] = new JsonObject { ["index"] = 0 };
        material["alphaMode"] = "MASK";
        material["alphaCutoff"] = 0.5;
        material["doubleSided"] = true;
        return gltf.Finish(name, attributes, indices, material);
    }

    /// <summary>Position, normal and colour attributes of a quad list, relative to <paramref name="origin"/>; sets the index accessor.</summary>
    private static JsonObject QuadAttributes(Builder gltf, IReadOnlyList<MeshQuad> quads, Vector3 origin, float voxelSize, out int indices)
    {
        var positions = new Vector3[quads.Count * 4];
        var normals = new Vector3[quads.Count * 4];
        var colors = new ushort[quads.Count * 16];
        for (int q = 0; q < quads.Count; q++)
        {
            var quad = quads[q];
            positions[q * 4] = (quad.A - origin) * voxelSize;
            positions[q * 4 + 1] = (quad.B - origin) * voxelSize;
            positions[q * 4 + 2] = (quad.C - origin) * voxelSize;
            positions[q * 4 + 3] = (quad.D - origin) * voxelSize;
            // glTF vertex colours are linear; 16 bits keep dark pixel colours exact.
            ushort r = Linear(ColorUtil.R(quad.Color)), g = Linear(ColorUtil.G(quad.Color)), b = Linear(ColorUtil.B(quad.Color));
            for (int v = 0; v < 4; v++)
            {
                normals[q * 4 + v] = quad.Normal;
                int at = (q * 4 + v) * 4;
                (colors[at], colors[at + 1], colors[at + 2], colors[at + 3]) = (r, g, b, ushort.MaxValue);
            }
        }

        var attributes = new JsonObject
        {
            ["POSITION"] = gltf.Positions(positions),
            ["NORMAL"] = gltf.Vectors(normals),
            ["COLOR_0"] = gltf.Accessor(Bytes(w => { foreach (ushort c in colors) w.Write(c); }), ArrayBuffer, UnsignedShort,
                positions.Length, "VEC4", normalized: true),
        };
        indices = gltf.QuadIndices(quads.Count);
        return attributes;
    }

    /// <summary>All slices in a grid, each with a one pixel border repeating its edge so sampling never bleeds.</summary>
    private static (PixelBuffer Atlas, int Columns) Atlas(VoxelModel model)
    {
        int cellWidth = model.Width + 2, cellHeight = model.Depth + 2;
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt((double)model.SliceCount * cellHeight / cellWidth)), 1, model.SliceCount);
        columns = Math.Max(1, Math.Min(columns, MaxTextureSize / cellWidth));
        int rows = (model.SliceCount + columns - 1) / columns;
        if ((long)columns * cellWidth > MaxTextureSize || (long)rows * cellHeight > MaxTextureSize)
            throw new InvalidOperationException(
                $"The slices do not fit a {MaxTextureSize} px texture. Export a solid voxel model instead, or use a smaller sprite.");

        var atlas = new PixelBuffer(columns * cellWidth, rows * cellHeight);
        for (int s = 0; s < model.SliceCount; s++)
        {
            var slice = model.Slice(s);
            int left = s % columns * cellWidth, top = s / columns * cellHeight;
            for (int y = 0; y < cellHeight; y++)
            for (int x = 0; x < cellWidth; x++)
                atlas.Set(left + x, top + y,
                    slice[Math.Clamp(y - 1, 0, model.Depth - 1) * model.Width + Math.Clamp(x - 1, 0, model.Width - 1)]);
        }
        return (atlas, columns);
    }

    private static JsonObject Material(bool unlit)
    {
        var material = new JsonObject
        {
            ["name"] = "pixels",
            ["pbrMetallicRoughness"] = new JsonObject { ["metallicFactor"] = 0, ["roughnessFactor"] = 1 },
        };
        if (unlit) material["extensions"] = new JsonObject { ["KHR_materials_unlit"] = new JsonObject() };
        return material;
    }

    private static ushort Linear(byte srgb)
    {
        double c = srgb / 255.0;
        double linear = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return (ushort)Math.Round(linear * ushort.MaxValue);
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)) write(writer);
        return stream.ToArray();
    }

    /// <summary>Collects the binary chunk and the JSON that describes it.</summary>
    private sealed class Builder
    {
        private readonly MemoryStream _binary = new();
        private readonly JsonArray _views = [];
        private readonly JsonArray _accessors = [];

        public JsonObject Json { get; } = new()
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Pixel Studio sprite stack" },
        };

        /// <summary>Adds a block of data, aligned to four bytes, and returns its buffer view index.</summary>
        public int View(byte[] data, int? target)
        {
            while (_binary.Length % 4 != 0) _binary.WriteByte(0);
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = _binary.Length, ["byteLength"] = data.Length };
            if (target != null) view["target"] = target;
            _binary.Write(data);
            _views.Add(view);
            return _views.Count - 1;
        }

        /// <summary>An accessor over a view. Animation data has no <paramref name="target"/>.</summary>
        public int Accessor(byte[] data, int? target, int componentType, int count, string type, bool normalized = false)
        {
            var accessor = new JsonObject
            {
                ["bufferView"] = View(data, target), ["componentType"] = componentType, ["count"] = count, ["type"] = type,
            };
            if (normalized) accessor["normalized"] = true;
            _accessors.Add(accessor);
            return _accessors.Count - 1;
        }

        public int Vectors(Vector3[] vectors) =>
            Accessor(Bytes(w => { foreach (var v in vectors) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); } }), ArrayBuffer, Float,
                vectors.Length, "VEC3");

        /// <summary>Float vectors for animation output (no buffer target).</summary>
        public int Translations(Vector3[] vectors) =>
            Accessor(Bytes(w => { foreach (var v in vectors) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); } }), null, Float,
                vectors.Length, "VEC3");

        /// <summary>Float quaternions [x, y, z, w] for animation output.</summary>
        public int Quaternions(Quaternion[] values) =>
            Accessor(Bytes(w => { foreach (var q in values) { w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W); } }), null, Float,
                values.Length, "VEC4");

        /// <summary>Float scalars (animation key times), with the min and max glTF requires for them.</summary>
        public int Scalars(float[] values)
        {
            int index = Accessor(Bytes(w => { foreach (float v in values) w.Write(v); }), null, Float, values.Length, "SCALAR");
            _accessors[index]!["min"] = new JsonArray(values.Min());
            _accessors[index]!["max"] = new JsonArray(values.Max());
            return index;
        }

        /// <summary>Vertex positions, with the bounds glTF requires for them.</summary>
        public int Positions(Vector3[] positions)
        {
            var min = positions.Aggregate(Vector3.Min);
            var max = positions.Aggregate(Vector3.Max);
            int index = Vectors(positions);
            _accessors[index]!["min"] = new JsonArray(min.X, min.Y, min.Z);
            _accessors[index]!["max"] = new JsonArray(max.X, max.Y, max.Z);
            return index;
        }

        /// <summary>Two triangles per run of four vertices.</summary>
        public int QuadIndices(int quads)
        {
            bool small = quads * 4 <= ushort.MaxValue;
            var data = Bytes(w =>
            {
                foreach (int q in Enumerable.Range(0, quads))
                foreach (int corner in (ReadOnlySpan<int>)[0, 1, 2, 0, 2, 3])
                {
                    if (small) w.Write((ushort)(q * 4 + corner));
                    else w.Write((uint)(q * 4 + corner));
                }
            });
            return Accessor(data, ElementArrayBuffer, small ? UnsignedShort : UnsignedInt, quads * 6, "SCALAR");
        }

        /// <summary>A single-mesh scene: one root node named <paramref name="name"/> holding one mesh.</summary>
        public byte[] Finish(string name, JsonObject attributes, int indices, JsonObject material)
        {
            if (material.ContainsKey("extensions")) Json["extensionsUsed"] = new JsonArray("KHR_materials_unlit");
            Json["scene"] = 0;
            Json["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) });
            Json["nodes"] = new JsonArray(new JsonObject { ["name"] = name, ["mesh"] = 0 });
            Json["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = name,
                ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = attributes, ["indices"] = indices, ["material"] = 0 }),
            });
            Json["materials"] = new JsonArray(material);
            return Pack();
        }

        /// <summary>Writes the binary chunk, the accessors and views, and the GLB container around the JSON.</summary>
        public byte[] Pack()
        {
            while (_binary.Length % 4 != 0) _binary.WriteByte(0);
            Json["accessors"] = _accessors;
            Json["bufferViews"] = _views;
            Json["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = _binary.Length });

            var text = Encoding.UTF8.GetBytes(Json.ToJsonString());
            int jsonLength = (text.Length + 3) / 4 * 4, binaryLength = (int)_binary.Length;
            return Bytes(w =>
            {
                w.Write(0x46546C67u);                                   // "glTF"
                w.Write(2u);
                w.Write((uint)(12 + 8 + jsonLength + 8 + binaryLength));
                w.Write((uint)jsonLength);
                w.Write(0x4E4F534Au);                                   // "JSON", padded with spaces
                w.Write(text);
                for (int i = text.Length; i < jsonLength; i++) w.Write((byte)' ');
                w.Write((uint)binaryLength);
                w.Write(0x004E4942u);                                   // "BIN"
                w.Write(_binary.GetBuffer(), 0, binaryLength);
            });
        }
    }
}
