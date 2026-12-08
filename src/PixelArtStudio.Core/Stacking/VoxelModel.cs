using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

/// <summary>Where the horizontal slices of a sprite stack come from.</summary>
public enum SliceSource
{
    /// <summary>One slice per frame, the first frame at the bottom. Each slice is the flattened frame.</summary>
    Frames,

    /// <summary>One slice per layer of a single frame, the bottom layer at the bottom.</summary>
    Layers,
}

public sealed class StackOptions
{
    public const int MaxThickness = 32;

    public SliceSource Source { get; set; } = SliceSource.Frames;

    /// <summary><see cref="SliceSource.Frames"/>: first frame (the bottom slice).</summary>
    public int FirstFrame { get; set; }

    /// <summary><see cref="SliceSource.Frames"/>: last frame, inclusive (the top slice); -1 means the last frame.</summary>
    public int LastFrame { get; set; } = -1;

    /// <summary><see cref="SliceSource.Layers"/>: the frame whose layers are stacked.</summary>
    public int Frame { get; set; }

    /// <summary>How many voxels tall each slice is, 1 to <see cref="MaxThickness"/>.</summary>
    public int Thickness { get; set; } = 1;
}

/// <summary>
/// A solid made by stacking pixel art slices. The canvas is seen from above: canvas x is the model's X axis, canvas y
/// (down) is +Z (towards the front), and slices go up +Y. Pixels at least half opaque are solid voxels; the rest are
/// empty. Empty margins are trimmed away, so the model is as small as its pixels.
/// </summary>
public sealed class VoxelModel
{
    /// <summary>Most canvas pixels times slices a model is built from.</summary>
    public const long MaxCells = 1L << 26;

    /// <summary>Most voxels from bottom to top (slices x thickness).</summary>
    public const int MaxHeight = 2048;

    /// <summary>Pixels with at least this alpha are solid.</summary>
    public const int SolidAlpha = 128;

    private readonly uint[][] _slices;

    private VoxelModel(int width, int depth, int thickness, uint[][] slices)
    {
        (Width, Depth, Thickness, _slices) = (width, depth, thickness, slices);
        SolidCount = slices.Sum(s => (long)s.Count(p => p != 0)) * thickness;
    }

    /// <summary>Size along X in voxels.</summary>
    public int Width { get; }

    /// <summary>Size along Z in voxels (the canvas height).</summary>
    public int Depth { get; }

    /// <summary>Size along Y in voxels: <see cref="SliceCount"/> x <see cref="Thickness"/>.</summary>
    public int Height => SliceCount * Thickness;

    public int SliceCount => _slices.Length;
    public int Thickness { get; }

    /// <summary>Number of solid voxels.</summary>
    public long SolidCount { get; }

    /// <summary>A slice, bottom first: Width x Depth pixels, row-major, 0 for empty and opaque colours otherwise.</summary>
    public ReadOnlySpan<uint> Slice(int slice) => _slices[slice];

    /// <summary>The colour at (x, slice, z), or 0 when empty or outside the model. Y counts slices, not voxels.</summary>
    public uint Get(int x, int slice, int z) =>
        (uint)x < (uint)Width && (uint)z < (uint)Depth && (uint)slice < (uint)SliceCount ? _slices[slice][z * Width + x] : 0;

    /// <summary>Builds a model from a sprite. Reference layers are left out and colour cycles are not applied.</summary>
    /// <exception cref="InvalidOperationException">There are no solid pixels, or the model would be too large.</exception>
    public static VoxelModel Build(SpriteDocument doc, StackOptions options)
    {
        if (options.Thickness is < 1 or > StackOptions.MaxThickness)
            throw new InvalidOperationException($"Slice thickness must be 1 to {StackOptions.MaxThickness}.");

        var layers = Enumerable.Range(0, doc.Layers.Count).Where(l => !doc.Layers[l].IsReference).ToList();
        int first = 0, count;
        if (options.Source == SliceSource.Frames)
        {
            int last = options.LastFrame < 0 ? doc.Frames.Count - 1 : options.LastFrame;
            first = options.FirstFrame;
            if (first < 0 || last >= doc.Frames.Count || last < first)
                throw new InvalidOperationException($"The frame range must lie within frames 1 to {doc.Frames.Count}.");
            count = last - first + 1;
        }
        else
        {
            if ((uint)options.Frame >= (uint)doc.Frames.Count) throw new InvalidOperationException("The frame does not exist.");
            count = layers.Count;
        }

        long cells = (long)doc.Width * doc.Height * count;
        if (cells > MaxCells || (long)count * options.Thickness > MaxHeight)
            throw new InvalidOperationException(
                $"A {doc.Width}x{doc.Height} sprite with {count} slice(s), each {options.Thickness} voxel(s) thick, is too large for a 3D model " +
                $"(at most {MaxCells / (1024 * 1024)}M pixels over all slices and {MaxHeight} voxels tall). Use a smaller canvas or fewer slices.");

        var full = new uint[count][];
        for (int s = 0; s < count; s++)
        {
            full[s] = options.Source == SliceSource.Frames
                ? Solid(Compositor.Flatten(doc, first + s, includeReference: false).Pixels, 1.0)
                : LayerSlice(doc, options.Frame, layers[s]);
        }
        return Trim(doc.Width, doc.Height, options.Thickness, full);
    }

    /// <summary>
    /// Builds frame slices (frame <paramref name="options"/>.FirstFrame up to LastFrame, bottom first) from only the given
    /// layers, for rigid parts. Each slice composites those layers in document order with their effective opacity; hidden
    /// and reference layers are skipped. With <paramref name="trim"/> false the model keeps the whole canvas and every
    /// slice, and may be empty; with true it is trimmed like <see cref="Build"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The frame range or thickness is invalid, or the model would be too large.</exception>
    public static VoxelModel BuildLayers(SpriteDocument doc, StackOptions options, IReadOnlyCollection<int> layers, bool trim)
    {
        if (options.Thickness is < 1 or > StackOptions.MaxThickness)
            throw new InvalidOperationException($"Slice thickness must be 1 to {StackOptions.MaxThickness}.");
        int last = options.LastFrame < 0 ? doc.Frames.Count - 1 : options.LastFrame;
        int first = options.FirstFrame;
        if (first < 0 || last >= doc.Frames.Count || last < first)
            throw new InvalidOperationException($"The frame range must lie within frames 1 to {doc.Frames.Count}.");
        int count = last - first + 1;

        long cells = (long)doc.Width * doc.Height * count;
        if (cells > MaxCells || (long)count * options.Thickness > MaxHeight)
            throw new InvalidOperationException(
                $"A {doc.Width}x{doc.Height} sprite with {count} slice(s), each {options.Thickness} voxel(s) thick, is too large for a 3D model.");

        var drawn = Enumerable.Range(0, doc.Layers.Count)
            .Where(l => layers.Contains(l) && !doc.Layers[l].IsReference && doc.EffectiveVisible(doc.Layers[l]))
            .ToList();
        var full = new uint[count][];
        for (int s = 0; s < count; s++)
        {
            var canvas = new PixelBuffer(doc.Width, doc.Height);
            foreach (int l in drawn)
                Compositor.BlendOnto(canvas, doc.GetCel(first + s, l), doc.EffectiveOpacity(doc.Layers[l]), doc.Layers[l].Blend);
            full[s] = Solid(canvas.Pixels, 1.0);
        }
        return trim ? Trim(doc.Width, doc.Height, options.Thickness, full) : new VoxelModel(doc.Width, doc.Height, options.Thickness, full);
    }

    /// <summary>A thickness-1 model from cells in the order <see cref="Get"/> reads them: slice by slice, then z, then x.</summary>
    /// <exception cref="ArgumentException">The cell count is not width x depth x height.</exception>
    public static VoxelModel FromCells(int width, int depth, int height, uint[] cells)
    {
        if (width < 0 || depth < 0 || height < 0) throw new ArgumentException("Sizes cannot be negative.");
        int area = width * depth;
        if ((long)area * height != cells.Length) throw new ArgumentException($"Expected {(long)area * height} cells, got {cells.Length}.", nameof(cells));
        var slices = new uint[height][];
        for (int s = 0; s < height; s++) slices[s] = cells.AsSpan(s * area, area).ToArray();
        return new VoxelModel(width, depth, 1, slices);
    }

    private static uint[] LayerSlice(SpriteDocument doc, int frame, int index)
    {
        var layer = doc.Layers[index];
        // A hidden layer stays in the stack as an empty slice, so the others keep their height.
        double opacity = doc.EffectiveVisible(layer) ? doc.EffectiveOpacity(layer) : 0;
        return Solid(doc.GetCel(frame, index).Pixels, opacity);
    }

    private static uint[] Solid(uint[] pixels, double opacity)
    {
        var result = new uint[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
            if ((pixels[i] >> 24) * opacity >= SolidAlpha) result[i] = pixels[i] | 0xFF000000;
        return result;
    }

    private static VoxelModel Trim(int width, int depth, int thickness, uint[][] full)
    {
        int minX = width, maxX = -1, minZ = depth, maxZ = -1, minS = full.Length, maxS = -1;
        for (int s = 0; s < full.Length; s++)
        for (int z = 0; z < depth; z++)
        for (int x = 0; x < width; x++)
        {
            if (full[s][z * width + x] == 0) continue;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
            minS = Math.Min(minS, s);
            maxS = s;
        }
        if (maxS < 0) throw new InvalidOperationException("There is nothing to build: every slice is empty. Draw on the frames or layers first.");

        int w = maxX - minX + 1, d = maxZ - minZ + 1;
        var slices = new uint[maxS - minS + 1][];
        for (int s = 0; s < slices.Length; s++)
        {
            slices[s] = new uint[w * d];
            for (int z = 0; z < d; z++)
                Array.Copy(full[minS + s], (minZ + z) * width + minX, slices[s], z * w, w);
        }
        return new VoxelModel(w, d, thickness, slices);
    }
}
