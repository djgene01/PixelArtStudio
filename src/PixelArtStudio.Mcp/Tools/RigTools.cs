using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

/// <summary>Stack rigs: rigid parts with pivots and named animations, previewed in poses and kept with the sprite.</summary>
[McpServerToolType]
public sealed class RigTools(IStudioSession session)
{
    /// <summary>Most poses view_stack_pose draws in one image.</summary>
    public const int MaxPoseTimes = 12;

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    private const string Example =
        @"{""bones"":[{""name"":""hips"",""pivot"":[12,10,8],""layers"":[0]},{""name"":""torso"",""parent"":""hips"",""pivot"":[12,14,8],""layers"":[1]}],""animations"":[{""name"":""wave"",""loop"":true,""keys"":[{""t"":0,""bone"":""arm_r"",""r"":[0,0,0]},{""t"":500,""bone"":""arm_r"",""r"":[0,0,-120],""d"":[0,1,0]}]}]}";

    private const string RigSchema =
        "A stack rig makes the sprite's parts move: one rigid bone per part, plus named animations. Frames are the slices " +
        "(frame 0 at the bottom), so each layer is drawn by one bone and that bone's pivot is its joint. Axes: the model faces +Z " +
        "(the canvas bottom is the front), +Y is up, +X is canvas right. " +
        "JSON schema: bones: [{name, parent (optional; omit for a root bone), pivot: [canvas x, height in slices, canvas y], " +
        "layers: [layer indices this bone draws]}]; animations (optional): [{name, loop (default true; false holds the last pose), " +
        "keys: [{t: time in ms, bone, r: rotation [x, y, z] in degrees about the pivot (three.js XYZ order, default 0), " +
        "d: offset [x, up, z] in voxels (default 0)}]}]. A pivot is in pixels: 12.5 is the centre of pixel 12. " +
        "Layers not listed go to the first root bone. Example: " + Example + ". " +
        "set_stack_rig replaces the whole rig (one undo step); if animations are omitted, the existing ones are kept with the keys " +
        "for bones that no longer exist removed.";

    // ---- The rig ----

    [McpServerTool(Name = "set_stack_rig")]
    [Description(RigSchema)]
    public Task<string> SetStackRig(
        [Description("The rig as JSON, in the schema of this tool's description.")] string rig) =>
        session.RunAsync(e =>
        {
            var json = ParseJson<RigJson>(rig, "rig");
            var doc = e.Document;
            var built = BuildRig(json, doc.StackRig);
            Check(built, doc);
            e.EditMeta("Set stack rig", d => d.StackRig = built);
            return Summary(e, built, "Stack rig set");
        });

    [McpServerTool(Name = "get_stack_rig", ReadOnly = true)]
    [Description("Returns the sprite's stack rig as JSON in the set_stack_rig schema, so it can be edited and set again unchanged.")]
    public Task<string> GetStackRig() =>
        session.RunAsync(e => e.Document.StackRig is { } rig
            ? RigText(rig)
            : "The sprite has no stack rig. Set one with set_stack_rig.");

    [McpServerTool(Name = "remove_stack_rig", Destructive = true)]
    [Description("Removes the sprite's stack rig and all its animations. Exports go back to plain models.")]
    public Task<string> RemoveStackRig() =>
        session.RunAsync(e =>
        {
            if (e.Document.StackRig == null) throw new McpException("The sprite has no stack rig.");
            e.EditMeta("Remove stack rig", d => d.StackRig = null);
            return "Removed the stack rig.";
        });

    // ---- Animations ----

    [McpServerTool(Name = "set_stack_animation")]
    [Description("Adds an animation to the stack rig, or replaces the one with this name. Keys are the same as in set_stack_rig: " +
                 "a JSON array such as [{\"t\":0,\"bone\":\"arm_r\",\"r\":[0,0,0]},{\"t\":500,\"bone\":\"arm_r\",\"r\":[0,0,-120],\"d\":[0,1,0]}]. " +
                 "Each bone is interpolated between its own keys (rotations slerped, offsets lerped); a looping animation wraps after its last key. " +
                 "The sprite must already have a rig (set_stack_rig). One undo step.")]
    public Task<string> SetStackAnimation(
        [Description("Animation name, such as wave.")] string name,
        [Description("The keys as a JSON array, each {t, bone, r, d} as in the rig schema.")] string keys,
        [Description("True: the animation loops after its last key. False: it holds. Default true.")] bool loop = true)
    {
        var keyList = ParseJson<List<KeyJson?>>(keys, "keys");
        var animation = ToAnimation(new AnimationJson { Name = name, Loop = loop, Keys = keyList });
        return session.RunAsync(e =>
        {
            var current = e.Document.StackRig ?? throw new McpException("The sprite has no stack rig. Set one with set_stack_rig first.");
            var rig = current.Clone();
            int index = rig.Animations.FindIndex(a => string.Equals(a.Name, animation.Name, StringComparison.Ordinal));
            if (index >= 0) rig.Animations[index] = animation;
            else rig.Animations.Add(animation);
            Check(rig, e.Document);
            e.EditMeta("Set stack animation", d => d.StackRig = rig);
            return $"Animation '{animation.Name}' {(index >= 0 ? "replaced" : "added")}: {animation.DurationMs} ms, " +
                   $"{(animation.Loop ? "loops" : "holds")}, {animation.Keys.Count} key(s). The rig has {rig.Animations.Count} animation(s).";
        });
    }

    [McpServerTool(Name = "remove_stack_animation", Destructive = true)]
    [Description("Removes one animation from the stack rig. The bones and the other animations stay.")]
    public Task<string> RemoveStackAnimation(
        [Description("Animation name.")] string name) =>
        session.RunAsync(e =>
        {
            var current = e.Document.StackRig ?? throw new McpException("The sprite has no stack rig.");
            if (!current.Animations.Any(a => string.Equals(a.Name, name, StringComparison.Ordinal)))
                throw new McpException($"There is no animation named '{name}'. Animations: {Names(current)}.");
            var rig = current.Clone();
            rig.Animations.RemoveAll(a => string.Equals(a.Name, name, StringComparison.Ordinal));
            e.EditMeta("Remove stack animation", d => d.StackRig = rig);
            return $"Removed animation '{name}'; {rig.Animations.Count} animation(s) left.";
        });

    // ---- Preview ----

    [McpServerTool(Name = "view_stack_pose", ReadOnly = true)]
    [Description("Shows the stack rig posed, without changing anything: one PNG with a render of the posed model for each time, side by side. " +
                 "Each bone's pivot is marked with a white square with a black outline (where the joint lands). Use it to check an animation " +
                 "before export_model. Frames are the slices, as in view_stack. At most 12 times. The background is a checkerboard unless " +
                 "background is set. Previews over 1024 px or 700 KB are shrunk; save_to writes the full-size PNG.")]
    public async Task<IEnumerable<ContentBlock>> ViewStackPose(
        [Description("Animation to pose. Default: the rest pose.")] string? animation = null,
        [Description("Times in ms to draw, 1 to 12 of them. Default: 6 evenly spaced times across the animation, or [0] for the rest pose.")]
        int[]? times_ms = null,
        [Description("Turn of the view in degrees. Default 30.")] double yaw = 30,
        [Description("Camera height in degrees, 15 (side) to 90 (straight down). Default 35.")] double pitch = 35,
        [Description("frames: first (bottom) frame. Default 0.")] int? first_frame = null,
        [Description("frames: last (top) frame. Default: the last frame.")] int? last_frame = null,
        [Description("frames: use this tag's frames as the slices.")] string? tag = null,
        [Description("Voxels per slice, 1-32. Default 1.")] int slice_thickness = 1,
        [Description("Mark each bone's pivot with a white square and black outline. Default true.")] bool show_pivots = true,
        [Description("Backdrop behind the model: a #RRGGBB colour, or 'transparent' to keep transparency. Default: a grey checkerboard.")] string? background = null,
        [Description("Optional absolute .png path: also writes the full-size preview there (folders are created).")] string? save_to = null)
    {
        if (!double.IsFinite(yaw) || !double.IsFinite(pitch)) throw new McpException("yaw and pitch must be numbers.");
        if (pitch is < StackRenderer.MinPitch or > StackRenderer.MaxPitch)
            throw new McpException($"pitch must be {StackRenderer.MinPitch} to {StackRenderer.MaxPitch} degrees (got {pitch}).");
        if (times_ms != null && (times_ms.Length is < 1 or > MaxPoseTimes || times_ms.Any(t => t < 0)))
            throw new McpException($"times_ms must hold 1 to {MaxPoseTimes} times, none negative.");
        var backdrop = Backdrop(background);
        CheckSavePath(save_to);

        var (doc, options) = await new StackTools(session).Snapshot("frames", first_frame, last_frame, tag, null, slice_thickness);
        var rig = doc.StackRig ?? throw new McpException("The sprite has no stack rig. Set one with set_stack_rig first.");
        StackAnimation? clip = null;
        if (animation != null)
        {
            clip = rig.Animations.Find(a => string.Equals(a.Name, animation, StringComparison.Ordinal))
                   ?? throw new McpException($"There is no animation named '{animation}'. Animations: {Names(rig)}.");
        }
        int duration = clip?.DurationMs ?? 0;
        int[] times = times_ms ?? (duration <= 0
            ? new[] { 0 }
            : Enumerable.Range(0, 6).Select(i => (int)Math.Round(i * duration / 6.0)).ToArray());

        var (image, text) = await Task.Run(() => Guard(() =>
        {
            var parts = RiggedModel.Build(doc, rig, options);

            var poses = times.Select(t => RigPreview.Pose(parts, rig, clip, t)).ToList();

            int size = poses.Max(p => StackRenderer.ImageSize(p.Posed.Model));
            int count = times.Length;
            int columns = count <= 4 ? count : (int)Math.Ceiling(Math.Sqrt(count));
            int rows = (count + columns - 1) / columns;
            if ((long)size * columns > ViewTools.MaxImageSize || (long)size * rows > ViewTools.MaxImageSize)
                throw new McpException($"The poses would be over {ViewTools.MaxImageSize} px. Ask for fewer times.");

            var sheet = new PixelBuffer(size * columns, size * rows);
            for (int i = 0; i < count; i++)
            {
                var posed = poses[i];
                var view = StackRenderer.Render(posed.Posed.Model, yaw, pitch);
                int ox = i % columns * size + (size - view.Width) / 2;
                int oy = i / columns * size + (size - view.Height) / 2;
                Selection.Paste(sheet, view, ox, oy, skipTransparent: false);
                if (!show_pivots) continue;
                foreach (var (_, x, y) in RigPreview.Joints(posed, rig, yaw, pitch))
                    RigPreview.DrawJoint(sheet, ox + (int)Math.Floor(x), oy + (int)Math.Floor(y));
            }

            int scale = Math.Clamp(ViewTools.TargetSheetSize / Math.Max(sheet.Width, sheet.Height), 1, ViewTools.MaxScale);
            string which = clip == null ? "rest pose" : $"animation '{clip.Name}'";
            string shown = string.Join(", ", times.Select(t => t + " ms"));
            return (backdrop(Compositor.Scale(sheet, scale)),
                $"Stack rig pose, {which}, at {shown}, yaw {yaw.ToString("0.#", CultureInfo.InvariantCulture)}, " +
                $"pitch {pitch.ToString("0.#", CultureInfo.InvariantCulture)} degrees. " +
                (show_pivots ? "White squares mark the pivots. " : "") + $"Shown at {scale}x.");
        }));
        return PreviewBlocks(image, text, save_to);
    }

    // ---- Helpers ----

    /// <summary>Reports a rig or pose that cannot be built as a tool error.</summary>
    private static T Guard<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    private static T ParseJson<T>(string? text, string what) where T : class
    {
        if (string.IsNullOrWhiteSpace(text)) throw new McpException($"{what} is required (JSON).");
        try
        {
            return JsonSerializer.Deserialize<T>(text, ReadOptions) ?? throw new McpException($"{what} is empty.");
        }
        catch (JsonException ex)
        {
            throw new McpException($"{what} is not valid JSON in the rig schema: {ex.Message}", ex);
        }
    }

    /// <summary>The rig from its JSON. Without an animations list, the existing animations are kept minus keys for missing bones.</summary>
    private static StackRig BuildRig(RigJson json, StackRig? existing)
    {
        if (json.Bones is not { Count: > 0 }) throw new McpException("The rig needs a \"bones\" list with at least one bone.");
        var rig = new StackRig();
        for (int i = 0; i < json.Bones.Count; i++)
        {
            var bone = json.Bones[i] ?? throw new McpException($"Bone {i} is null.");
            string name = bone.Name?.Trim() ?? "";
            if (name.Length == 0) throw new McpException($"Bone {i} needs a name.");
            if (bone.Pivot is not { Length: 3 } pivot) throw new McpException($"Bone '{name}' needs a pivot [x, height, y].");
            rig.Bones.Add(new StackBone
            {
                Name = name,
                Parent = string.IsNullOrWhiteSpace(bone.Parent) ? null : bone.Parent.Trim(),
                X = pivot[0],
                Y = pivot[1],
                Z = pivot[2],
                Layers = new List<int>(bone.Layers ?? new List<int>()),
            });
        }

        if (json.Animations != null)
        {
            rig.Animations = json.Animations.Select(ToAnimation).ToList();
        }
        else if (existing != null)
        {
            foreach (var animation in existing.Animations)
            {
                var kept = animation.Clone();
                kept.Keys = kept.Keys.Where(k => rig.Find(k.Bone) != null).ToList();
                rig.Animations.Add(kept);
            }
        }
        return rig;
    }

    private static StackAnimation ToAnimation(AnimationJson? a)
    {
        if (a == null) throw new McpException("An animation is null.");
        string name = a.Name?.Trim() ?? "";
        if (name.Length == 0) throw new McpException("Every animation needs a name.");
        var animation = new StackAnimation { Name = name, Loop = a.Loop ?? true };
        foreach (var k in a.Keys ?? new List<KeyJson?>())
        {
            if (k == null || string.IsNullOrWhiteSpace(k.Bone)) throw new McpException($"Animation '{name}': every key needs a bone.");
            var r = Triple(k.R, $"Animation '{name}' key rotation r");
            var d = Triple(k.D, $"Animation '{name}' key offset d");
            animation.Keys.Add(new StackKey(k.T ?? 0, k.Bone.Trim(), r[0], r[1], r[2], d[0], d[1], d[2]));
        }
        return animation;
    }

    private static double[] Triple(double[]? values, string what)
    {
        if (values == null) return new double[] { 0, 0, 0 };
        if (values.Length != 3) throw new McpException($"{what} must be [x, y, z].");
        return values;
    }

    private static void Check(StackRig rig, SpriteDocument doc)
    {
        try
        {
            rig.Validate(doc.Layers.Count);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    /// <summary>A heading, the bone tree with the layers each bone draws, and the animations.</summary>
    private static string Summary(IStudioEditor e, StackRig rig, string heading)
    {
        var doc = e.Document;
        var text = new StringBuilder($"{heading}: {rig.Bones.Count} bone(s), {rig.Animations.Count} animation(s).");
        void Walk(StackBone bone, int depth)
        {
            text.Append('\n').Append(' ', 2 * depth + 2).Append("- ").Append(bone.Name)
                .Append(" pivot [").Append(Num(bone.X)).Append(", ").Append(Num(bone.Y)).Append(", ").Append(Num(bone.Z)).Append(']');
            if (bone.Layers.Count > 0) text.Append(" draws ").Append(string.Join(", ", bone.Layers.Select(l => LayerLabel(e, l))));
            foreach (var child in rig.Bones.Where(b => b.Parent == bone.Name)) Walk(child, depth + 1);
        }
        foreach (var root in rig.Bones.Where(b => b.Parent == null)) Walk(root, 0);

        var unlisted = Enumerable.Range(0, doc.Layers.Count).Where(l => rig.Bones.All(b => !b.Layers.Contains(l))).ToList();
        if (unlisted.Count > 0)
            text.Append($"\nLayers {string.Join(", ", unlisted)} are not assigned to a bone; they move with root bone '{rig.BoneForLayer(unlisted[0])?.Name}'.");
        foreach (var a in rig.Animations)
            text.Append($"\n- animation '{a.Name}': {a.DurationMs} ms, {(a.Loop ? "loops" : "holds")}, {a.Keys.Count} key(s)");
        return text.ToString();
    }

    private static string RigText(StackRig rig)
    {
        var bones = new JsonArray();
        foreach (var bone in rig.Bones)
        {
            var node = new JsonObject { ["name"] = bone.Name };
            if (bone.Parent != null) node["parent"] = bone.Parent;
            node["pivot"] = Numbers(bone.X, bone.Y, bone.Z);
            node["layers"] = new JsonArray(bone.Layers.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
            bones.Add(node);
        }

        var animations = new JsonArray();
        foreach (var animation in rig.Animations)
        {
            var keys = new JsonArray();
            foreach (var k in animation.Keys)
                keys.Add(new JsonObject { ["t"] = k.TimeMs, ["bone"] = k.Bone, ["r"] = Numbers(k.Rx, k.Ry, k.Rz), ["d"] = Numbers(k.Dx, k.Dy, k.Dz) });
            animations.Add(new JsonObject { ["name"] = animation.Name, ["loop"] = animation.Loop, ["keys"] = keys });
        }

        var root = new JsonObject { ["bones"] = bones, ["animations"] = animations };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonArray Numbers(params double[] values) =>
        new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    private static string Names(StackRig rig) =>
        rig.Animations.Count == 0 ? "none" : string.Join(", ", rig.Animations.Select(a => a.Name));

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // ---- JSON shape of the rig ----

    /// <summary>The rig as JSON; the same shape is read by set_stack_rig.</summary>
    public sealed class RigJson
    {
        public List<BoneJson?>? Bones { get; set; }
        public List<AnimationJson?>? Animations { get; set; }
    }

    public sealed class BoneJson
    {
        public string? Name { get; set; }
        public string? Parent { get; set; }
        public double[]? Pivot { get; set; }
        public List<int>? Layers { get; set; }
    }

    public sealed class AnimationJson
    {
        public string? Name { get; set; }
        public bool? Loop { get; set; }
        public List<KeyJson?>? Keys { get; set; }
    }

    public sealed class KeyJson
    {
        public int? T { get; set; }
        public string? Bone { get; set; }
        public double[]? R { get; set; }
        public double[]? D { get; set; }
    }
}
