using PixelArtStudio.Core.Drawing;

namespace PixelArtStudio.Core.Model;

public enum Anchor
{
    TopLeft, Top, TopRight,
    Left, Center, Right,
    BottomLeft, Bottom, BottomRight,
}

/// <summary>A problem with a colour cycle's palette range, for the cycle at index <paramref name="Cycle"/>.</summary>
public sealed record CycleWarning(int Cycle, string Message)
{
    public override string ToString() => Message;
}

public enum Easing
{
    Linear,

    /// <summary>Slow at both ends (smoothstep).</summary>
    EaseInOut,
}

/// <summary>
/// A sprite: layers shared by all frames, and frames holding one cel per layer.
/// Layer index 0 is the bottom layer. There is always at least one layer and one frame.
/// </summary>
/// <remarks>
/// Linked cels: the same <see cref="PixelBuffer"/> instance may sit in several frames of one layer, so a layer that
/// does not change is stored once. Editing it changes every frame that shares it. Anything that walks all cels and
/// changes them must use <see cref="DistinctCels"/> or keep the sharing with a reference-keyed map.
/// </remarks>
public sealed class SpriteDocument
{
    public const int MaxSize = 4096;

    /// <summary>Most pixels a document may hold over all distinct cels (width x height x cels), about 2 GB.</summary>
    public const long MaxTotalPixels = 1L << 29;

    public const int MaxCycles = 16;

    private SpriteDocument(int width, int height)
    {
        ValidateSize(width, height);
        Width = width;
        Height = height;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public List<Layer> Layers { get; } = [];
    public List<Frame> Frames { get; } = [];
    public Palette Palette { get; set; } = Palette.CreateDefault();

    /// <summary>Colour cycles over palette slot ranges, applied when the sprite is shown or exported.</summary>
    public List<ColorCycle> Cycles { get; } = [];

    /// <summary>Layer groups, keyed by unique name. Layers refer to them through <see cref="Layer.Group"/>.</summary>
    public List<LayerGroup> Groups { get; } = [];

    /// <summary>Named frame ranges (animations), e.g. idle and run.</summary>
    public List<FrameTag> Tags { get; } = [];

    /// <summary>Wind rigs that bend a layer's fronds; <see cref="BakeWind"/> writes them into frames.</summary>
    public List<WindRig> WindRigs { get; } = [];

    public const int MaxWindRigs = 16;

    /// <summary>The skeleton of rigid parts for the sprite-stacked 3D model, or null when there is none.</summary>
    public StackRig? StackRig { get; set; }

    public static void ValidateSize(int width, int height)
    {
        if (width < 1 || height < 1 || width > MaxSize || height > MaxSize)
            throw new ArgumentOutOfRangeException(nameof(width), $"Canvas size must be between 1 and {MaxSize} per side (got {width}x{height}).");
    }

    /// <summary>Whether a document of this shape stays within <see cref="MaxTotalPixels"/>.</summary>
    public static bool FitsBudget(int width, int height, int layers, int frames) =>
        FitsBudgetCels(width, height, (long)layers * frames);

    /// <summary>Whether <paramref name="cels"/> distinct cels of this size stay within <see cref="MaxTotalPixels"/>.</summary>
    public static bool FitsBudgetCels(int width, int height, long cels) =>
        (long)width * height * cels <= MaxTotalPixels;

    /// <summary>Whether this document stays within <see cref="MaxTotalPixels"/>; linked cels count once.</summary>
    public bool FitsBudget() => FitsBudgetWith(0);

    /// <summary>Whether this document would stay within <see cref="MaxTotalPixels"/> with <paramref name="extraCels"/> more cels.</summary>
    public bool FitsBudgetWith(int extraCels) => FitsBudgetCels(Width, Height, DistinctCels().Count() + (long)extraCels);

    /// <summary>The message shown when a change would exceed <see cref="MaxTotalPixels"/>.</summary>
    public static string BudgetMessage(int width, int height, int layers, int frames) =>
        $"{width}x{height} with {layers} layer(s) and {frames} frame(s) is too large: a sprite can hold at most " +
        $"{MaxTotalPixels / (1024 * 1024)}M pixels over all frames and layers (about 2 GB).";

    /// <summary>Clamps cycles, tags and groups to the document (see the Normalize methods).</summary>
    public void Normalize()
    {
        NormalizeCycles();
        NormalizeTags();
        NormalizeGroups();
        NormalizeWindRigs();
        NormalizeStackRig();
    }

    /// <summary>Repairs the stack rig (see <see cref="StackRig.Normalize"/>) and drops it when no bone is left.</summary>
    public void NormalizeStackRig()
    {
        if (StackRig == null) return;
        StackRig.Normalize(Layers.Count);
        if (StackRig.Bones.Count == 0) StackRig = null;
    }

    /// <summary>Drops wind rigs whose layer does not exist or that have no usable bone, and clamps the rest.</summary>
    public void NormalizeWindRigs()
    {
        WindRigs.RemoveAll(r => (uint)r.Layer >= (uint)Layers.Count || !r.Normalize());
        foreach (var rig in WindRigs) rig.SourceFrame = Math.Min(rig.SourceFrame, Frames.Count - 1);
        while (WindRigs.Count > MaxWindRigs) WindRigs.RemoveAt(WindRigs.Count - 1);
    }

    /// <summary>
    /// Moves each rig and cycle scope to the new index of its layer after layers were inserted, removed or reordered;
    /// <paramref name="map"/> returns null for a removed layer, and its rigs are dropped.
    /// </summary>
    private void RemapLayerIndices(Func<int, int?> map)
    {
        RemapCycleScopes(map);
        for (int i = WindRigs.Count - 1; i >= 0; i--)
        {
            if (map(WindRigs[i].Layer) is { } layer) WindRigs[i].Layer = layer;
            else WindRigs.RemoveAt(i);
        }
        // A bone loses a removed layer and keeps the others at their new indices.
        if (StackRig is { } stack)
            foreach (var bone in stack.Bones) bone.Layers = bone.Layers.Select(map).OfType<int>().ToList();
    }

    /// <summary>Clamps every cycle to the palette and drops cycles with fewer than two slots.</summary>
    public void NormalizeCycles()
    {
        int count = Palette.Colors.Count;
        for (int i = Cycles.Count - 1; i >= 0; i--)
        {
            var cycle = Cycles[i];
            int first = Math.Min(cycle.First, cycle.Last), last = Math.Max(cycle.First, cycle.Last);
            (cycle.First, cycle.Last) = (Math.Max(first, 0), Math.Min(last, count - 1));
            if (cycle.Last - cycle.First < 1) Cycles.RemoveAt(i);
            else if (cycle.Layers != null)
                cycle.Layers = cycle.Layers.Where(l => (uint)l < (uint)Layers.Count).Distinct().Order().ToList();
        }
        while (Cycles.Count > MaxCycles) Cycles.RemoveAt(Cycles.Count - 1);
    }

    /// <summary>Clamps every tag to the frames, and drops tags that lie past the last frame or repeat a name.</summary>
    public void NormalizeTags()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Tags.Count; i++)
        {
            var tag = Tags[i];
            (tag.First, tag.Last) = (Math.Min(tag.First, tag.Last), Math.Max(tag.First, tag.Last));
            tag.First = Math.Max(tag.First, 0);
            tag.Last = Math.Min(tag.Last, Frames.Count - 1);
            if (tag.First > tag.Last || string.IsNullOrWhiteSpace(tag.Name) || !names.Add(tag.Name))
                Tags.RemoveAt(i--);
        }
    }

    /// <summary>Adds a group for every group name a layer uses, and drops groups no layer uses.</summary>
    public void NormalizeGroups()
    {
        foreach (var layer in Layers)
        {
            if (string.IsNullOrWhiteSpace(layer.Group)) layer.Group = null;
            else if (FindGroup(layer.Group) == null) Groups.Add(new LayerGroup(layer.Group));
        }
        Groups.RemoveAll(g => !Layers.Any(l => string.Equals(l.Group, g.Name, StringComparison.OrdinalIgnoreCase)));
    }

    public LayerGroup? FindGroup(string? name) =>
        name == null ? null : Groups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Removes a group; its layers leave it. Returns false when there is no such group.</summary>
    public bool DeleteGroup(string name)
    {
        var group = FindGroup(name);
        if (group == null) return false;
        Groups.Remove(group);
        foreach (var layer in Layers)
            if (string.Equals(layer.Group, group.Name, StringComparison.OrdinalIgnoreCase)) layer.Group = null;
        return true;
    }

    /// <summary>The layer's visibility combined with its group's.</summary>
    public bool EffectiveVisible(Layer layer) => layer.Visible && FindGroup(layer.Group) is not { Visible: false };

    /// <summary>The layer's opacity times its group's.</summary>
    public double EffectiveOpacity(Layer layer) => layer.Opacity * (FindGroup(layer.Group)?.Opacity ?? 1.0);

    /// <summary>
    /// Moves each layer-scoped cycle's layer indices to their new places, like <see cref="RemapLayerIndices"/>; a removed
    /// layer leaves the scope (a cycle whose every layer is gone keeps an empty scope and shows no motion).
    /// </summary>
    private void RemapCycleScopes(Func<int, int?> map)
    {
        foreach (var cycle in Cycles)
            if (cycle.Layers != null)
                cycle.Layers = cycle.Layers.Select(map).OfType<int>().Distinct().Order().ToList();
    }

    /// <summary>Whether two cycles can show on a common layer (null scopes cover every layer).</summary>
    private static bool ScopesOverlap(ColorCycle a, ColorCycle b) =>
        a.Layers == null ? b.Layers == null || b.Layers.Count > 0 : b.Layers == null ? a.Layers.Count > 0 : a.Layers.Intersect(b.Layers).Any();

    public FrameTag? FindTag(string? name) =>
        name == null ? null : Tags.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// One warning per cycle whose slot range holds the same colour more than once (only the first such slot can
    /// cycle), and one per colour that two cycles share on a common layer (the first cycle wins; the warning belongs
    /// to the later cycle). Cycles scoped to different layers may share colours. Empty when all is well.
    /// </summary>
    public List<CycleWarning> CycleWarnings()
    {
        var warnings = new List<CycleWarning>();
        var owners = new Dictionary<uint, List<int>>();
        var reported = new HashSet<uint>();
        for (int i = 0; i < Cycles.Count; i++)
        {
            var cycle = Cycles[i];
            if (cycle.First < 0 || cycle.Last >= Palette.Colors.Count || cycle.Length < 1) continue;
            var colors = Palette.Colors.GetRange(cycle.First, cycle.Length);
            var repeated = RepeatedColors(colors);
            if (repeated.Count > 0)
                warnings.Add(new CycleWarning(i, $"{cycle.Name} has {string.Join(", ", repeated.Select(ColorUtil.ToHex))} in more than one slot; " +
                                                 "pixels of that colour follow its first slot only."));
            foreach (uint color in colors.Distinct())
            {
                if (!owners.TryGetValue(color, out var earlier)) owners[color] = earlier = [];
                int other = earlier.FirstOrDefault(o => ScopesOverlap(Cycles[o], cycle), -1);
                earlier.Add(i);
                if (other >= 0 && reported.Add(color))
                    warnings.Add(new CycleWarning(i, $"{ColorUtil.ToHex(color)} is in both {Cycles[other].Name} and {cycle.Name}; it follows {Cycles[other].Name} only."));
            }
        }
        return warnings;
    }

    /// <summary>Colours that appear more than once in <paramref name="colors"/>, in order of first appearance.</summary>
    public static List<uint> RepeatedColors(IEnumerable<uint> colors) =>
        colors.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

    /// <summary>Replaces <paramref name="from"/> with <paramref name="to"/> in every cel. Returns the number of pixels changed.</summary>
    public int ReplaceColor(uint from, uint to)
    {
        if (from == to) return 0;
        int changed = 0;
        foreach (var cel in DistinctCels())
        {
            var px = cel.Pixels;
            for (int i = 0; i < px.Length; i++)
            {
                if (px[i] != from) continue;
                px[i] = to;
                changed++;
            }
        }
        return changed;
    }

    /// <summary>A blank document with one layer and one frame.</summary>
    public static SpriteDocument Create(int width, int height)
    {
        var doc = new SpriteDocument(width, height);
        doc.Layers.Add(new Layer("Layer 1"));
        doc.Frames.Add(new Frame { Cels = { doc.NewCel() } });
        return doc;
    }

    /// <summary>A single-layer document with one frame per image. All images must be the same size.</summary>
    public static SpriteDocument FromFrames(IReadOnlyList<(PixelBuffer Pixels, int DurationMs)> frames, string layerName = "Layer 1")
    {
        if (frames.Count == 0) throw new ArgumentException("At least one frame is required.", nameof(frames));
        var doc = new SpriteDocument(frames[0].Pixels.Width, frames[0].Pixels.Height);
        doc.Layers.Add(new Layer(layerName));
        foreach (var (pixels, duration) in frames)
        {
            if (pixels.Width != doc.Width || pixels.Height != doc.Height)
                throw new ArgumentException("All frames must be the same size.", nameof(frames));
            doc.Frames.Add(new Frame { DurationMs = duration, Cels = { pixels } });
        }
        return doc;
    }

    /// <summary>A document with the given layers and no frames, for loaders that add frames themselves.</summary>
    internal static SpriteDocument CreateForLoad(int width, int height, IEnumerable<Layer> layers)
    {
        var doc = new SpriteDocument(width, height);
        doc.Layers.AddRange(layers);
        return doc;
    }

    public PixelBuffer NewCel() => new(Width, Height);

    public PixelBuffer GetCel(int frameIndex, int layerIndex) => Frames[frameIndex].Cels[layerIndex];

    // ---- Linked cels ----

    /// <summary>Every cel once, even when it is linked into several frames.</summary>
    public IEnumerable<PixelBuffer> DistinctCels()
    {
        var seen = new HashSet<PixelBuffer>(ReferenceEqualityComparer.Instance);
        foreach (var frame in Frames)
        foreach (var cel in frame.Cels)
            if (seen.Add(cel)) yield return cel;
    }

    /// <summary>How many frames share the cel at (frame, layer); 1 when it is not linked.</summary>
    public int LinkCount(int frameIndex, int layerIndex)
    {
        var cel = GetCel(frameIndex, layerIndex);
        return Frames.Count(f => ReferenceEquals(f.Cels[layerIndex], cel));
    }

    public bool IsLinked(int frameIndex, int layerIndex) => LinkCount(frameIndex, layerIndex) > 1;

    /// <summary>Frames that share the cel at (frame, layer), including that frame.</summary>
    public IEnumerable<int> FramesSharing(int frameIndex, int layerIndex)
    {
        var cel = GetCel(frameIndex, layerIndex);
        for (int f = 0; f < Frames.Count; f++)
            if (ReferenceEquals(Frames[f].Cels[layerIndex], cel)) yield return f;
    }

    /// <summary>Makes frames <paramref name="firstFrame"/> to <paramref name="lastFrame"/> of a layer share the first frame's cel; their own pixels are dropped.</summary>
    public void LinkCels(int layerIndex, int firstFrame, int lastFrame)
    {
        if ((uint)layerIndex >= (uint)Layers.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        if (firstFrame < 0 || lastFrame >= Frames.Count || lastFrame < firstFrame) throw new ArgumentOutOfRangeException(nameof(lastFrame));
        var cel = GetCel(firstFrame, layerIndex);
        for (int f = firstFrame + 1; f <= lastFrame; f++) Frames[f].Cels[layerIndex] = cel;
    }

    /// <summary>Gives the cel at (frame, layer) its own copy of the pixels. Returns false when it was not linked.</summary>
    public bool UnlinkCel(int frameIndex, int layerIndex)
    {
        if (!IsLinked(frameIndex, layerIndex)) return false;
        Frames[frameIndex].Cels[layerIndex] = GetCel(frameIndex, layerIndex).Clone();
        return true;
    }

    /// <summary>Inserts a frame after <paramref name="index"/> that shares every cel with it, and returns its index.</summary>
    public int AddLinkedFrame(int index)
    {
        var source = Frames[index];
        var frame = new Frame { DurationMs = source.DurationMs };
        frame.Cels.AddRange(source.Cels);
        InsertFrame(index + 1, frame);
        return index + 1;
    }

    // ---- Frames ----

    /// <summary>Inserts a blank frame after <paramref name="afterIndex"/> and returns its index.</summary>
    public int AddFrame(int afterIndex)
    {
        int index = Math.Clamp(afterIndex + 1, 0, Frames.Count);
        var frame = new Frame();
        if (Frames.Count > 0) frame.DurationMs = Frames[Math.Clamp(afterIndex, 0, Frames.Count - 1)].DurationMs;
        foreach (var _ in Layers) frame.Cels.Add(NewCel());
        InsertFrame(index, frame);
        return index;
    }

    /// <summary>Inserts a deep copy of frame <paramref name="index"/> (no links) at <paramref name="insertAt"/>, by default just after it.</summary>
    public int DuplicateFrame(int index, int? insertAt = null)
    {
        int at = Math.Clamp(insertAt ?? index + 1, 0, Frames.Count);
        InsertFrame(at, Frames[index].Clone());
        return at;
    }

    /// <summary>The most frames a sprite may hold.</summary>
    public const int MaxFrames = 256;

    /// <summary>
    /// Copies frames <paramref name="first"/> to <paramref name="last"/> (inclusive) <paramref name="times"/> times, as deep
    /// copies (no links). With <paramref name="insert"/> the copies become new frames from <paramref name="to"/> on, shifting
    /// tags as <see cref="DuplicateFrame"/> does; otherwise they overwrite the frames from <paramref name="to"/> on, and frames
    /// are added at the end when they run out. <paramref name="layers"/> (null: all) limits the copied cels; the other cels of
    /// a copy are blank. Without <paramref name="durations"/> the copies take the duration of the frame before <paramref name="to"/>.
    /// Returns the first and last index the copies occupy.
    /// </summary>
    public (int First, int Last) CopyFrames(int first, int last, int to, int times, IReadOnlyList<int>? layers, bool durations, bool insert)
    {
        int fallbackMs = Frames[Math.Clamp(to - 1, 0, Frames.Count - 1)].DurationMs;
        var copies = new List<Frame>();
        for (int t = 0; t < times; t++)
        for (int i = first; i <= last; i++)
            copies.Add(CopyFrame(Frames[i], layers, durations, fallbackMs));

        for (int k = 0; k < copies.Count; k++)
        {
            int index = to + k;
            if (insert)
            {
                InsertFrame(index, copies[k]);
            }
            else if (index >= Frames.Count)
            {
                Frames.Add(copies[k]);
            }
            else
            {
                var target = Frames[index];
                for (int l = 0; l < Layers.Count; l++)
                    if (layers == null || layers.Contains(l)) target.Cels[l] = copies[k].Cels[l];
                if (durations) target.DurationMs = copies[k].DurationMs;
            }
        }
        return (to, to + copies.Count - 1);
    }

    private Frame CopyFrame(Frame source, IReadOnlyList<int>? layers, bool durations, int fallbackMs)
    {
        var copy = source.Clone();
        for (int l = 0; l < copy.Cels.Count; l++)
            if (layers != null && !layers.Contains(l)) copy.Cels[l] = NewCel();
        if (!durations) copy.DurationMs = fallbackMs;
        return copy;
    }

    /// <summary>Deletes a frame. Refused (returns false) for the last remaining frame.</summary>
    public bool DeleteFrame(int index)
    {
        if (Frames.Count <= 1 || (uint)index >= (uint)Frames.Count) return false;
        Frames.RemoveAt(index);
        foreach (var tag in Tags)
        {
            if (index < tag.First) tag.First--;
            if (index <= tag.Last) tag.Last--;
        }
        Tags.RemoveAll(t => t.Last < t.First);
        return true;
    }

    /// <summary>Moves a frame. Tags keep their positions, so they cover whatever frames are there now.</summary>
    public void MoveFrame(int from, int to)
    {
        to = Math.Clamp(to, 0, Frames.Count - 1);
        if (from == to) return;
        var frame = Frames[from];
        Frames.RemoveAt(from);
        Frames.Insert(to, frame);
    }

    /// <summary>
    /// Inserts a frame and shifts the tags: tags after it move up, and a tag holding the frame before it grows,
    /// so a frame added from a tagged frame joins that tag.
    /// </summary>
    private void InsertFrame(int index, Frame frame)
    {
        Frames.Insert(index, frame);
        foreach (var tag in Tags)
        {
            if (tag.First >= index)
            {
                tag.First++;
                tag.Last++;
            }
            else if (tag.Last >= index - 1)
            {
                tag.Last++;
            }
        }
    }

    // ---- Layers ----

    /// <summary>Inserts a blank layer above <paramref name="belowIndex"/> and returns its index.</summary>
    public int AddLayer(int belowIndex, string? name = null)
    {
        int index = Math.Clamp(belowIndex + 1, 0, Layers.Count);
        Layers.Insert(index, new Layer(name ?? NextLayerName()));
        foreach (var frame in Frames) frame.Cels.Insert(index, NewCel());
        RemapLayerIndices(l => l >= index ? l + 1 : l);
        return index;
    }

    /// <summary>
    /// Adds a reference layer on top: <paramref name="image"/> scaled to fit the canvas (nearest-neighbour, keeping
    /// its shape) and centred, in one cel linked across every frame, locked, at half opacity. Returns its index.
    /// </summary>
    public int AddReferenceLayer(PixelBuffer image, string name = "Reference")
    {
        double fit = Math.Min((double)Width / image.Width, (double)Height / image.Height);
        int w = Math.Clamp((int)Math.Round(image.Width * fit), 1, Width), h = Math.Clamp((int)Math.Round(image.Height * fit), 1, Height);
        var cel = NewCel();
        Selection.Paste(cel, Compositor.ResizeNearest(image, w, h), (Width - w) / 2, (Height - h) / 2, skipTransparent: false);

        int index = Layers.Count;
        Layers.Add(new Layer(name) { IsReference = true, Locked = true, Opacity = 0.5 });
        foreach (var frame in Frames) frame.Cels.Add(cel);
        return index;
    }

    /// <summary>Copies a layer directly above itself. Cels linked in the source stay linked in the copy.</summary>
    public int DuplicateLayer(int index)
    {
        var copy = Layers[index].Clone();
        copy.Name += " copy";
        Layers.Insert(index + 1, copy);
        var map = NewCelMap();
        foreach (var frame in Frames) frame.Cels.Insert(index + 1, Mapped(map, frame.Cels[index], c => c.Clone()));
        RemapLayerIndices(l => l > index ? l + 1 : l);
        foreach (var cycle in Cycles)
            if (cycle.Layers?.Contains(index) == true) cycle.Layers = [.. cycle.Layers.Append(index + 1).Order()];
        return index + 1;
    }

    /// <summary>Deletes a layer. Refused (returns false) for the last remaining layer.</summary>
    public bool DeleteLayer(int index)
    {
        if (Layers.Count <= 1 || (uint)index >= (uint)Layers.Count) return false;
        Layers.RemoveAt(index);
        foreach (var frame in Frames) frame.Cels.RemoveAt(index);
        RemapLayerIndices(l => l == index ? null : l > index ? l - 1 : l);
        return true;
    }

    public void MoveLayer(int from, int to)
    {
        to = Math.Clamp(to, 0, Layers.Count - 1);
        if (from == to) return;
        var layer = Layers[from];
        Layers.RemoveAt(from);
        Layers.Insert(to, layer);
        foreach (var frame in Frames)
        {
            var cel = frame.Cels[from];
            frame.Cels.RemoveAt(from);
            frame.Cels.Insert(to, cel);
        }
        RemapLayerIndices(l => l == from ? to : from < to && l > from && l <= to ? l - 1 : to < from && l >= to && l < from ? l + 1 : l);
    }

    /// <summary>
    /// Blends layer <paramref name="index"/> onto the layer below (with its blend mode and its group's visibility and
    /// opacity) and removes it. Each distinct pair of cels is merged once, so linked cels stay linked where both
    /// layers were linked. Refused when either layer is a reference layer.
    /// </summary>
    public bool MergeDown(int index)
    {
        if (index <= 0 || index >= Layers.Count) return false;
        var upper = Layers[index];
        if (upper.IsReference || Layers[index - 1].IsReference) return false;
        if (EffectiveVisible(upper))
        {
            double opacity = EffectiveOpacity(upper);
            var merged = new Dictionary<(PixelBuffer, PixelBuffer), PixelBuffer>(new PairComparer());
            foreach (var frame in Frames)
            {
                var key = (frame.Cels[index - 1], frame.Cels[index]);
                if (!merged.TryGetValue(key, out var result))
                {
                    result = key.Item1.Clone();
                    Compositor.BlendOnto(result, key.Item2, opacity, upper.Blend);
                    merged[key] = result;
                }
                frame.Cels[index - 1] = result;
            }
        }
        Layers.RemoveAt(index);
        foreach (var frame in Frames) frame.Cels.RemoveAt(index);
        RemapLayerIndices(l => l == index ? null : l > index ? l - 1 : l);
        NormalizeGroups();
        return true;
    }

    // ---- Animation ----

    /// <summary>
    /// Moves a layer from its position in <paramref name="fromFrame"/> by (dx, dy) over the frames up to
    /// <paramref name="toFrame"/>: frame from + i gets the from-frame cel shifted by round(d x ease(i / n)). Pixels moved
    /// off the canvas are lost. The cels of frames after the first are replaced (and unlinked).
    /// </summary>
    public void TweenLayer(int layerIndex, int fromFrame, int toFrame, int dx, int dy, Easing easing)
    {
        if ((uint)layerIndex >= (uint)Layers.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        if (fromFrame < 0 || toFrame >= Frames.Count || toFrame <= fromFrame)
            throw new ArgumentOutOfRangeException(nameof(toFrame), "toFrame must be after fromFrame.");

        var source = GetCel(fromFrame, layerIndex).Clone();
        int n = toFrame - fromFrame;
        for (int i = 1; i <= n; i++)
        {
            double t = Ease((double)i / n, easing);
            int ox = (int)Math.Round(dx * t, MidpointRounding.AwayFromZero), oy = (int)Math.Round(dy * t, MidpointRounding.AwayFromZero);
            var cel = NewCel();
            Selection.Paste(cel, source, ox, oy, skipTransparent: false);
            Frames[fromFrame + i].Cels[layerIndex] = cel;
        }
    }

    /// <summary>
    /// Bakes a wind rig into frames <paramref name="fromFrame"/> .. from + <paramref name="frames"/> - 1: each gets the rig
    /// layer's rest cel (from <see cref="WindRig.SourceFrame"/>) bent at t = i x period / frames, in its own new cel, and a
    /// duration so the frames add up to one period. Other layers are untouched (linked cels stay linked). With
    /// <paramref name="addFrames"/>, frames past the end are added, linked to the last frame.
    /// </summary>
    public void BakeWind(int rigIndex, int frames, bool addFrames, int fromFrame)
    {
        if ((uint)rigIndex >= (uint)WindRigs.Count) throw new ArgumentOutOfRangeException(nameof(rigIndex));
        var rig = WindRigs[rigIndex];
        if ((uint)rig.Layer >= (uint)Layers.Count) throw new InvalidOperationException("The rig's layer does not exist.");
        if (frames < 1) throw new ArgumentOutOfRangeException(nameof(frames));
        if (fromFrame < 0 || fromFrame >= Frames.Count) throw new ArgumentOutOfRangeException(nameof(fromFrame));
        int last = fromFrame + frames - 1;
        if (last >= Frames.Count && !addFrames)
            throw new ArgumentOutOfRangeException(nameof(frames), "The frames run past the last frame.");

        if (Drawing.Warp.Work(rig, Width, Height) > Drawing.Warp.MaxWork)
            throw new InvalidOperationException("The wind rig has too many bone segments for a canvas this size; use fewer or simpler bones.");
        var rest = GetCel(Math.Clamp(rig.SourceFrame, 0, Frames.Count - 1), rig.Layer).Clone();
        while (Frames.Count <= last) AddLinkedFrame(Frames.Count - 1);
        double period = rig.PeriodMs;
        for (int i = 0; i < frames; i++)
        {
            var frame = Frames[fromFrame + i];
            frame.Cels[rig.Layer] = Drawing.Warp.BendCel(rig, rest, i * period / frames);
            frame.DurationMs = (int)Math.Round((i + 1) * period / frames) - (int)Math.Round(i * period / frames);
        }
    }

    public static double Ease(double t, Easing easing) => easing switch
    {
        Easing.EaseInOut => t * t * (3 - 2 * t),
        _ => t,
    };

    // ---- Whole-image transforms ----

    /// <summary>Crops or pads every cel to the new size, keeping content at <paramref name="anchor"/>.</summary>
    public void Resize(int width, int height, Anchor anchor)
    {
        ValidateSize(width, height);
        int column = (int)anchor % 3, row = (int)anchor / 3;
        int dx = column switch { 0 => 0, 1 => (width - Width) / 2, _ => width - Width };
        int dy = row switch { 0 => 0, 1 => (height - Height) / 2, _ => height - Height };

        var map = NewCelMap();
        foreach (var frame in Frames)
        for (int i = 0; i < frame.Cels.Count; i++)
        {
            frame.Cels[i] = Mapped(map, frame.Cels[i], cel =>
            {
                var resized = new PixelBuffer(width, height);
                Selection.Paste(resized, cel, dx, dy, skipTransparent: false);
                return resized;
            });
        }
        Width = width;
        Height = height;
    }

    public void FlipHorizontal()
    {
        foreach (var cel in DistinctCels()) cel.FlipHorizontal();
    }

    public void FlipVertical()
    {
        foreach (var cel in DistinctCels()) cel.FlipVertical();
    }

    public void Rotate90(bool clockwise)
    {
        var map = NewCelMap();
        foreach (var frame in Frames)
        for (int i = 0; i < frame.Cels.Count; i++)
            frame.Cels[i] = Mapped(map, frame.Cels[i], c => c.Rotated90(clockwise));
        (Width, Height) = (Height, Width);
    }

    /// <summary>A deep copy. Linked cels stay linked in the copy.</summary>
    public SpriteDocument Clone()
    {
        var copy = ShallowCopy();
        var map = NewCelMap();
        foreach (var source in Frames)
        {
            var frame = new Frame { DurationMs = source.DurationMs };
            foreach (var cel in source.Cels) frame.Cels.Add(Mapped(map, cel, c => c.Clone()));
            copy.Frames.Add(frame);
        }
        return copy;
    }

    /// <summary>A copy of the size, palette, cycles, layers, groups and tags, with no frames.</summary>
    internal SpriteDocument ShallowCopy()
    {
        var copy = new SpriteDocument(Width, Height) { Palette = Palette.Clone() };
        copy.Layers.AddRange(Layers.Select(l => l.Clone()));
        copy.Cycles.AddRange(Cycles.Select(c => c.Clone()));
        copy.Groups.AddRange(Groups.Select(g => g.Clone()));
        copy.Tags.AddRange(Tags.Select(t => t.Clone()));
        copy.WindRigs.AddRange(WindRigs.Select(r => r.Clone()));
        copy.StackRig = StackRig?.Clone();
        return copy;
    }

    /// <summary>Replaces this document's contents with a deep copy of <paramref name="source"/>.</summary>
    public void CopyStateFrom(SpriteDocument source)
    {
        var copy = source.Clone();
        Width = copy.Width;
        Height = copy.Height;
        Palette = copy.Palette;
        Layers.Clear();
        Layers.AddRange(copy.Layers);
        Frames.Clear();
        Frames.AddRange(copy.Frames);
        Cycles.Clear();
        Cycles.AddRange(copy.Cycles);
        Groups.Clear();
        Groups.AddRange(copy.Groups);
        Tags.Clear();
        Tags.AddRange(copy.Tags);
        WindRigs.Clear();
        WindRigs.AddRange(copy.WindRigs);
        StackRig = copy.StackRig;
    }

    /// <summary>A map from original to transformed cels, so a cel linked into several frames is transformed once.</summary>
    internal static Dictionary<PixelBuffer, PixelBuffer> NewCelMap() => new(ReferenceEqualityComparer.Instance);

    internal static PixelBuffer Mapped(Dictionary<PixelBuffer, PixelBuffer> map, PixelBuffer cel, Func<PixelBuffer, PixelBuffer> transform)
    {
        if (!map.TryGetValue(cel, out var result)) map[cel] = result = transform(cel);
        return result;
    }

    private string NextLayerName()
    {
        int n = Layers.Count + 1;
        while (Layers.Any(l => l.Name == $"Layer {n}")) n++;
        return $"Layer {n}";
    }

    private sealed class PairComparer : IEqualityComparer<(PixelBuffer, PixelBuffer)>
    {
        public bool Equals((PixelBuffer, PixelBuffer) a, (PixelBuffer, PixelBuffer) b) =>
            ReferenceEquals(a.Item1, b.Item1) && ReferenceEquals(a.Item2, b.Item2);

        public int GetHashCode((PixelBuffer, PixelBuffer) p) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Item1),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Item2));
    }
}
