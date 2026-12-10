using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

/// <summary>Linked cels, frame tags, tweened movement and wind sway.</summary>
[McpServerToolType]
public sealed class AnimationTools(IStudioSession session)
{
    [McpServerTool(Name = "link_cels")]
    [Description("Makes a layer share one cel over a range of frames: every frame in the range shows (and edits) first_frame's cel, " +
                 "and their own pixels for that layer are dropped. Use it for layers that do not change, such as a background. " +
                 "Drawing on a linked cel changes every frame that shares it; unlink_cel gives a frame its own copy.")]
    public Task<string> LinkCels(
        [Description("Layer index. Default: the active layer.")] int? layer = null,
        [Description("First frame; its cel is the one shared. Default 0.")] int first_frame = 0,
        [Description("Last frame (inclusive). Default: the last frame.")] int? last_frame = null) =>
        session.RunAsync(e =>
        {
            int l = Layer(e, layer);
            int count = e.Document.Frames.Count;
            int first = CheckIndex(first_frame, count, "first_frame");
            int last = CheckIndex(last_frame ?? count - 1, count, "last_frame");
            if (last <= first) throw new McpException($"last_frame ({last}) must be after first_frame ({first}).");
            e.EditDocument("Link cels", doc => doc.LinkCels(l, first, last));
            return $"Frames {first}-{last} of {LayerLabel(e, l)} now share frame {first}'s cel. The sprite holds {e.Document.DistinctCels().Count()} distinct cel(s).";
        });

    [McpServerTool(Name = "unlink_cel")]
    [Description("Gives one frame of a layer its own copy of a linked (shared) cel, so it can be changed without changing the other frames.")]
    public Task<string> UnlinkCel(
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null) =>
        session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            if (!e.Document.IsLinked(f, l)) return $"Frame {f}, {LayerLabel(e, l)} is not linked; nothing to do.";
            CheckBudgetWith(e.Document, 1, e.Document.Layers.Count, e.Document.Frames.Count);
            e.EditDocument("Unlink cel", doc => doc.UnlinkCel(f, l));
            return $"Frame {f}, {LayerLabel(e, l)} has its own cel now.";
        });

    [McpServerTool(Name = "tween_layer")]
    [Description("Moves a layer smoothly: frame from_frame + i gets from_frame's cel of the layer shifted by (dx, dy) x ease(i / n), up to to_frame. " +
                 "The layer's cels in the later frames are replaced (and unlinked); pixels moved off the canvas are lost. One undo step.")]
    public Task<string> TweenLayer(
        [Description("Last frame of the move; it gets the full (dx, dy).")] int to_frame,
        [Description("Total pixels to move right (negative: left).")] int dx,
        [Description("Total pixels to move down (negative: up).")] int dy,
        [Description("Frame the move starts from. Default: the active frame.")] int? from_frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null,
        [Description("linear or ease_in_out. Default linear.")] string easing = "linear",
        [Description("Add frames (linked to the last frame) when to_frame is past the end.")] bool add_frames = false)
    {
        var ease = ParseEnum(easing, "easing", Easing.Linear);
        return session.RunAsync(e =>
        {
            int from = Frame(e, from_frame, "from_frame"), l = Layer(e, layer);
            RefuseLocked(e, l);
            int count = e.Document.Frames.Count;
            if (to_frame <= from) throw new McpException($"to_frame ({to_frame}) must be after from_frame ({from}).");
            if (to_frame >= count && !add_frames)
                throw new McpException($"to_frame {to_frame} is past the last frame ({count - 1}); pass add_frames=true to add frames.");
            if (to_frame - from > DocumentTools.MaxNewFrames) throw new McpException($"A tween can span at most {DocumentTools.MaxNewFrames} frames.");
            CheckBudgetWith(e.Document, to_frame - from, e.Document.Layers.Count, Math.Max(count, to_frame + 1));
            e.EditDocument("Tween layer", doc =>
            {
                while (doc.Frames.Count <= to_frame) doc.AddLinkedFrame(doc.Frames.Count - 1);
                doc.TweenLayer(l, from, to_frame, dx, dy, ease);
            });
            return $"Moved {LayerLabel(e, l)} by ({dx}, {dy}) over frames {from}-{to_frame} ({ease}).";
        });
    }

    [McpServerTool(Name = "set_tag")]
    [Description("Names a range of frames (an animation such as idle or run). Setting an existing name moves that tag. " +
                 "Export with tag to export one tag, or split_by_tags for one file (or sheet row) per tag.")]
    public Task<string> SetTag(
        [Description("Tag name.")] string name,
        [Description("First frame (inclusive).")] int first_frame,
        [Description("Last frame (inclusive).")] int last_frame)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new McpException("name cannot be empty.");
        string tagName = name.Trim();
        return session.RunAsync(e =>
        {
            int count = e.Document.Frames.Count;
            CheckIndex(first_frame, count, "first_frame");
            CheckIndex(last_frame, count, "last_frame");
            if (last_frame < first_frame) throw new McpException($"last_frame ({last_frame}) is before first_frame ({first_frame}).");
            e.EditMeta("Tag frames", doc =>
            {
                if (doc.FindTag(tagName) is { } tag) (tag.First, tag.Last) = (first_frame, last_frame);
                else doc.Tags.Add(new FrameTag(tagName, first_frame, last_frame));
            });
            return $"Tag '{tagName}': frames {first_frame}-{last_frame}. The sprite has {e.Document.Tags.Count} tag(s).";
        });
    }

    [McpServerTool(Name = "remove_tag", Destructive = true)]
    [Description("Removes a frame tag (the frames stay).")]
    public Task<string> RemoveTag(
        [Description("Tag name.")] string name) =>
        session.RunAsync(e =>
        {
            var tag = e.Document.FindTag(name) ?? throw new McpException($"There is no tag named '{name}'.");
            string tagName = tag.Name;
            e.EditMeta("Remove tag", doc => doc.Tags.RemoveAll(t => t.Name == tagName));
            return $"Removed tag '{tagName}'.";
        });

    // ---- Wind rigs ----

    /// <summary>Longest canvas side view_wind_pose renders.</summary>
    public const int MaxWindViewSize = 1024;

    [McpServerTool(Name = "set_wind_rig")]
    [Description("Rigs one layer's fronds (leaves, grass, hair) to sway in a looping gust. Each bone is a polyline from the frond's base " +
                 "to its tip; every opaque pixel of the layer follows its nearest bone, and pixels near the root or a bone's base stay put. " +
                 "The bend grows towards the tip (u^stiffness) and each bone lags the gust a little, so fronds do not move in lock step. " +
                 "Only stores the rig; check it with view_wind_pose, then bake_wind writes the frames. Returns the rig index.")]
    public Task<string> SetWindRig(
        [Description("Bones, each [x0, y0, x1, y1, ...] in canvas pixels, base first, 2 to 64 points.")] int[][] bones,
        [Description("Layer index. Default: the active layer.")] int? layer = null,
        [Description("Root [x, y]; pixels within 1.5 px never move. Default: the first bone's base.")] int[]? root = null,
        [Description("Gain of each bone, 0-4. Default 1 for all.")] double[]? gains = null,
        [Description("Tip bend at full gust in radians, 0-1.5. Default 0.25.")] double amplitude = 0.25,
        [Description("Length of one gust loop in ms, 200-60000. Default 1600; pick one that divides the colour cycle loop.")] int period_ms = 1600,
        [Description("How the bend grows towards the tip (u^stiffness), 0.1-8. Default 1.6.")] double stiffness = 1.6,
        [Description("Seed of each bone's lag. Default 0.")] int seed = 0,
        [Description("Move pixels by whole-pixel offsets without rotating them (keeps clusters crisp). Default false.")] bool integer_offsets = false,
        [Description("Frame whose cel is the rest pose. Default: the active frame.")] int? source_frame = null,
        [Description("Index of a rig to replace. Default: add a new rig.")] int? rig = null)
    {
        if (bones is not { Length: > 0 } || bones.Length > WindRig.MaxBones) throw new McpException($"bones must hold 1 to {WindRig.MaxBones} polylines.");
        if (gains != null && gains.Length != bones.Length) throw new McpException($"gains has {gains.Length} value(s); pass one per bone ({bones.Length}).");
        if (!double.IsFinite(amplitude) || amplitude < 0 || amplitude > WindRig.MaxAmplitudeRad) throw new McpException("amplitude must be 0 to 1.5.");
        if (period_ms < WindRig.MinPeriodMs || period_ms > WindRig.MaxPeriodMs) throw new McpException("period_ms must be 200 to 60000.");
        if (!double.IsFinite(stiffness) || stiffness < 0.1 || stiffness > 8) throw new McpException("stiffness must be 0.1 to 8.");
        if (root != null && root.Length != 2) throw new McpException("root must be [x, y].");
        var windBones = new List<WindBone>();
        for (int b = 0; b < bones.Length; b++)
        {
            var line = bones[b];
            if (line == null || line.Length < 4 || line.Length % 2 != 0 || line.Length > 2 * WindBone.MaxPoints)
                throw new McpException($"bone {b} must be [x0, y0, x1, y1, ...] with 2 to {WindBone.MaxPoints} points.");
            double gain = gains?[b] ?? 1;
            if (!double.IsFinite(gain) || gain < 0 || gain > 4) throw new McpException($"gain {b} must be 0 to 4.");
            var points = Enumerable.Range(0, line.Length / 2).Select(i => ((double)line[2 * i], (double)line[2 * i + 1])).ToList();
            if (points.Distinct().Count() < 2) throw new McpException($"bone {b} needs two different points.");
            windBones.Add(new WindBone { Points = points, Gain = gain });
        }

        return session.RunAsync(e =>
        {
            var doc = e.Document;
            int l = Layer(e, layer), sf = Frame(e, source_frame, "source_frame");
            if (doc.Layers[l].IsReference) throw new McpException($"{LayerLabel(e, l)} is a reference layer.");
            if (rig is { } r) CheckIndex(r, doc.WindRigs.Count, "rig");
            else if (doc.WindRigs.Count >= SpriteDocument.MaxWindRigs) throw new McpException($"A sprite holds at most {SpriteDocument.MaxWindRigs} wind rigs.");
            var windRig = new WindRig
            {
                Layer = l,
                Root = root != null ? (root[0], root[1]) : windBones[0].Points[0],
                Bones = windBones,
                AmplitudeRad = amplitude,
                PeriodMs = period_ms,
                Stiffness = stiffness,
                Seed = seed,
                SourceFrame = sf,
                IntegerOffsets = integer_offsets,
            };
            windRig.Normalize();
            int index = rig ?? doc.WindRigs.Count;
            e.EditMeta("Wind rig", d =>
            {
                if (rig != null) d.WindRigs[index] = windRig;
                else d.WindRigs.Add(windRig);
            });
            return $"Wind rig {index} on {LayerLabel(e, l)}: {windBones.Count} bone(s), amplitude {amplitude:0.###} rad, period {windRig.PeriodMs} ms, " +
                   $"rest pose from frame {sf}. Check it with view_wind_pose, then bake_wind.";
        });
    }

    [McpServerTool(Name = "bake_wind")]
    [Description("Writes a wind rig's sway into frames: frame from_frame + i gets the rig layer's rest cel bent at i x period / frames, " +
                 "and durations that add up to one period, so the frames loop seamlessly. Only the rig layer gets new cels; other layers " +
                 "stay as they are (linked cels stay linked). The rest pose is the rig's source frame. Time 0 is the rest pose, " +
                 "so a bake from the source frame leaves it unbent and the rig can be retuned and baked again. One undo step.")]
    public Task<string> BakeWind(
        [Description("Wind rig index.")] int rig,
        [Description("Frames in one loop, 2-256. Default 12.")] int frames = 12,
        [Description("Add frames (linked to the last frame) when the range runs past the end. Default true.")] bool add_frames = true,
        [Description("First frame written. Default: the rig's source frame.")] int? from_frame = null) =>
        session.RunAsync(e =>
        {
            var doc = e.Document;
            CheckIndex(rig, doc.WindRigs.Count, "rig");
            var windRig = doc.WindRigs[rig];
            if (frames < 2 || frames > DocumentTools.MaxNewFrames) throw new McpException($"frames must be 2 to {DocumentTools.MaxNewFrames}.");
            if (windRig.PeriodMs / frames < Core.Model.Frame.MinDurationMs)
                throw new McpException($"{frames} frames over {windRig.PeriodMs} ms is under {Core.Model.Frame.MinDurationMs} ms per frame; use fewer frames or a longer period.");
            int l = windRig.Layer;
            RefuseLocked(e, l);
            int from = Frame(e, from_frame ?? Math.Min(windRig.SourceFrame, doc.Frames.Count - 1), "from_frame");
            int count = doc.Frames.Count, last = from + frames - 1;
            if (last >= count && !add_frames)
                throw new McpException($"Frames {from}-{last} run past the last frame ({count - 1}); pass add_frames=true or a lower from_frame.");
            CheckBudgetWith(doc, frames, doc.Layers.Count, Math.Max(count, last + 1));
            RefuseWindWork(windRig, doc);
            e.EditDocument("Wind sway", d => d.BakeWind(rig, frames, add_frames, from));
            return $"Baked wind rig {rig} on {LayerLabel(e, l)} into frames {from}-{last} ({frames} frames, {windRig.PeriodMs} ms loop). " +
                   $"The sprite has {e.Document.Frames.Count} frame(s).";
        });

    [McpServerTool(Name = "view_wind_pose", ReadOnly = true)]
    [Description("Shows a wind rig's pose without changing anything: a PNG of the frame with the rig layer bent at time_ms, and the bones' " +
                 "deformed tips in the text.")]
    public async Task<IEnumerable<ContentBlock>> ViewWindPose(
        [Description("Wind rig index.")] int rig,
        [Description("Time within the gust loop in ms. Default 0.")] double time_ms = 0,
        [Description("Frame shown. Default: the rig's source frame.")] int? frame = null,
        [Description("Also write the full preview PNG to this absolute .png path (its folder is created).")] string? save_to = null)
    {
        if (!double.IsFinite(time_ms)) throw new McpException("time_ms must be a number.");
        CheckSavePath(save_to);
        var (pixels, text) = await session.RunAsync(e =>
        {
            var doc = e.Document;
            CheckIndex(rig, doc.WindRigs.Count, "rig");
            if (Math.Max(doc.Width, doc.Height) > MaxWindViewSize)
                throw new McpException($"view_wind_pose supports canvases up to {MaxWindViewSize} px on the long side.");
            var windRig = doc.WindRigs[rig];
            RefuseWindWork(windRig, doc);
            int f = Frame(e, frame ?? Math.Min(windRig.SourceFrame, doc.Frames.Count - 1));
            var rest = doc.GetCel(Math.Min(windRig.SourceFrame, doc.Frames.Count - 1), windRig.Layer);
            var bent = Warp.BendCel(windRig, rest, time_ms);
            // The bent cel is swapped in for the flatten only and put back straight after; nothing else runs in between.
            var cels = doc.Frames[f].Cels;
            var saved = cels[windRig.Layer];
            PixelBuffer flat;
            try
            {
                cels[windRig.Layer] = bent;
                flat = Compositor.FlattenRegion(doc, f, new RectI(0, 0, doc.Width, doc.Height), includeReference: false);
            }
            finally
            {
                cels[windRig.Layer] = saved;
            }
            var tips = Warp.PoseAt(windRig, time_ms).Select((j, b) => $"bone {b} tip ({j[^1].X:0.#}, {j[^1].Y:0.#})");
            return (flat, $"Wind rig {rig} at {time_ms:0.#} ms of {windRig.PeriodMs} ms (gust {Warp.Gust(time_ms, windRig.PeriodMs):0.00}) over frame {f}: " +
                          string.Join(", ", tips) + ".");
        });
        int factor = Math.Clamp(512 / Math.Max(pixels.Width, pixels.Height), 1, 16);
        var image = await Task.Run(() => Compositor.Scale(Checkerboard(pixels), factor));
        return PreviewBlocks(image, text + $" Shown at {factor}x.", save_to);
    }

    private static void RefuseWindWork(WindRig rig, SpriteDocument doc)
    {
        if (Warp.Work(rig, doc.Width, doc.Height) > Warp.MaxWork)
            throw new McpException("The wind rig has too many bone segments for a canvas this size; use fewer bones or fewer points per bone.");
    }

    [McpServerTool(Name = "remove_wind_rig", Destructive = true)]
    [Description("Removes a wind rig. Frames it already baked stay as they are.")]
    public Task<string> RemoveWindRig(
        [Description("Wind rig index.")] int rig) =>
        session.RunAsync(e =>
        {
            CheckIndex(rig, e.Document.WindRigs.Count, "rig");
            e.EditMeta("Remove wind rig", d => d.WindRigs.RemoveAt(rig));
            return $"Removed wind rig {rig}; {e.Document.WindRigs.Count} rig(s) left.";
        });
}
