using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>Layer blending and scaling.</summary>
public static class Compositor
{
    /// <summary>Source-over blend of straight-alpha colours.</summary>
    public static uint BlendOver(uint dst, uint src, double opacity = 1.0)
    {
        uint sa = src >> 24;
        if (opacity < 1.0) sa = (uint)Math.Round(sa * Math.Max(opacity, 0.0));
        if (sa == 0) return dst;
        if (sa == 255) return src | 0xFF000000;

        uint da = dst >> 24;
        if (da == 0) return sa << 24 | (src & 0x00FFFFFF);

        // Integer source-over with alphas in 0..255, intermediate values scaled by 255*255:
        // outA = sa + da*(1-sa); outC = (sc*sa + dc*da*(1-sa)) / outA.
        uint dWeight = da * (255 - sa);
        uint outAScaled = sa * 255 + dWeight;
        uint Channel(int shift)
        {
            uint sc = (src >> shift) & 0xFF, dc = (dst >> shift) & 0xFF;
            return (sc * sa * 255 + dc * dWeight + outAScaled / 2) / outAScaled;
        }
        uint outA = (outAScaled + 127) / 255;
        return outA << 24 | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    /// <summary>
    /// Blends <paramref name="src"/> onto <paramref name="dst"/> with a blend mode. The mode mixes the source colour
    /// with the backdrop in proportion to the backdrop's alpha, then the result is laid over with source-over, so on a
    /// transparent backdrop every mode looks like <see cref="BlendMode.Normal"/> (a glow layer still shows on its own).
    /// </summary>
    public static uint Blend(uint dst, uint src, double opacity, BlendMode mode)
    {
        uint da = dst >> 24;
        if (mode == BlendMode.Normal || da == 0) return BlendOver(dst, src, opacity);

        uint Channel(int shift)
        {
            uint s = (src >> shift) & 0xFF, d = (dst >> shift) & 0xFF;
            uint b = mode switch
            {
                BlendMode.Add => Math.Min(255u, d + s),
                BlendMode.Screen => 255 - ((255 - d) * (255 - s) + 127) / 255,
                _ => (d * s + 127) / 255,
            };
            // Lerp from the plain source colour to the blended one by the backdrop alpha.
            return (uint)((int)s + ((int)b - (int)s) * (int)da / 255);
        }
        uint mixed = (src & 0xFF000000) | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
        return BlendOver(dst, mixed, opacity);
    }

    /// <summary>Blends every pixel of <paramref name="src"/> onto <paramref name="dst"/> (same size).</summary>
    public static void BlendOnto(PixelBuffer dst, PixelBuffer src, double opacity = 1.0, BlendMode mode = BlendMode.Normal)
    {
        var d = dst.Pixels;
        var s = src.Pixels;
        for (int i = 0; i < d.Length; i++)
            if (s[i] >> 24 != 0) d[i] = Blend(d[i], s[i], opacity, mode);
    }

    /// <summary>Regions of at least this many pixels are composed on several threads.</summary>
    public const int ParallelThreshold = 262_144;

    /// <summary>Blends the visible layers of a frame, bottom to top, into a new buffer.</summary>
    /// <param name="overrideLayer">Layer whose cel is replaced by <paramref name="overrideCel"/> (for tool previews).</param>
    /// <param name="cycle">Colour cycling remap applied to each layer's pixels before blending.</param>
    /// <param name="includeReference">Include reference layers (true in the editor; false for exports and thumbnails).</param>
    public static PixelBuffer Flatten(SpriteDocument doc, int frameIndex, int overrideLayer = -1, PixelBuffer? overrideCel = null,
        ColorCycleMap? cycle = null, bool includeReference = true)
    {
        var result = doc.NewCel();
        FlattenInto(result, doc, frameIndex, result.Bounds, overrideLayer, overrideCel, cycle, includeReference);
        return result;
    }

    /// <summary>Recomposes only <paramref name="region"/> of <paramref name="target"/> (a canvas-sized buffer).</summary>
    public static void FlattenInto(PixelBuffer target, SpriteDocument doc, int frameIndex, RectI region,
        int overrideLayer = -1, PixelBuffer? overrideCel = null, ColorCycleMap? cycle = null, bool includeReference = true)
    {
        region = region.Intersect(target.Bounds);
        if (region.IsEmpty) return;
        Compose(target.Pixels, target.Width, 0, 0, doc, frameIndex, region, VisibleLayers(doc, frameIndex, includeReference, overrideLayer, overrideCel), cycle);
    }

    /// <summary>The flattened <paramref name="region"/> of a frame in a buffer of the region's size.</summary>
    /// <exception cref="ArgumentException">The region does not overlap the canvas.</exception>
    public static PixelBuffer FlattenRegion(SpriteDocument doc, int frameIndex, RectI region, ColorCycleMap? cycle = null,
        bool includeReference = true)
    {
        region = region.Intersect(new RectI(0, 0, doc.Width, doc.Height));
        if (region.IsEmpty) throw new ArgumentException("The region is outside the canvas.", nameof(region));
        var result = new PixelBuffer(region.Width, region.Height);
        Compose(result.Pixels, result.Width, region.X, region.Y, doc, frameIndex, region, VisibleLayers(doc, frameIndex, includeReference), cycle);
        return result;
    }

    /// <summary>The colour of one canvas pixel, composed like <see cref="Flatten"/>.</summary>
    public static uint Sample(SpriteDocument doc, int frameIndex, int x, int y, bool includeReference = true)
    {
        if ((uint)x >= (uint)doc.Width || (uint)y >= (uint)doc.Height) return 0;
        uint result = 0;
        foreach (var (cel, opacity, mode, _) in VisibleLayers(doc, frameIndex, includeReference))
        {
            uint src = cel[y * doc.Width + x];
            if (src >> 24 != 0) result = Blend(result, src, opacity, mode);
        }
        return result;
    }

    /// <summary>The cels to blend for a frame, bottom first, with their effective opacity and blend mode.</summary>
    private static List<(uint[] Pixels, double Opacity, BlendMode Mode, int Index)> VisibleLayers(SpriteDocument doc, int frameIndex,
        bool includeReference, int overrideLayer = -1, PixelBuffer? overrideCel = null)
    {
        var frame = doc.Frames[frameIndex];
        var layers = new List<(uint[], double, BlendMode, int)>();
        for (int l = 0; l < doc.Layers.Count; l++)
        {
            var layer = doc.Layers[l];
            double opacity = doc.EffectiveOpacity(layer);
            if (!doc.EffectiveVisible(layer) || opacity <= 0 || (layer.IsReference && !includeReference)) continue;
            var cel = l == overrideLayer && overrideCel != null ? overrideCel.Pixels : frame.Cels[l].Pixels;
            layers.Add((cel, opacity, layer.Blend, l));
        }
        return layers;
    }

    /// <summary>
    /// Composes <paramref name="region"/> (canvas coordinates, inside the canvas) into <paramref name="output"/>,
    /// a row-major buffer <paramref name="outputWidth"/> wide whose top-left is canvas point (originX, originY).
    /// </summary>
    private static void Compose(uint[] output, int outputWidth, int originX, int originY, SpriteDocument doc, int frameIndex,
        RectI region, List<(uint[] Pixels, double Opacity, BlendMode Mode, int Index)> layers, ColorCycleMap? cycle)
    {
        int canvasWidth = doc.Width;
        var maps = layers.Select(layer => cycle?.ForLayer(layer.Index)).ToArray();
        void ComposeRow(int y)
        {
            int source = y * canvasWidth + region.X;
            int target = (y - originY) * outputWidth + region.X - originX;
            Array.Clear(output, target, region.Width);
            for (int l = 0; l < layers.Count; l++)
            {
                var (cel, opacity, mode, _) = layers[l];
                var map = maps[l];
                bool positional = map?.NeedsPosition == true;
                for (int i = 0; i < region.Width; i++)
                {
                    uint src = cel[source + i];
                    if (src >> 24 == 0) continue;
                    if (map != null) src = positional ? map.MapAt(src, region.X + i, y) : map.Map(src);
                    output[target + i] = Blend(output[target + i], src, opacity, mode);
                }
            }
        }

        if ((long)region.Width * region.Height >= ParallelThreshold)
            Parallel.For(region.Y, region.Bottom, ComposeRow);
        else
            for (int y = region.Y; y < region.Bottom; y++) ComposeRow(y);
    }

    /// <summary>
    /// The flattened frame, shrunk by a whole factor (nearest-neighbour) so neither side exceeds
    /// <paramref name="maxSide"/>. Only the sampled pixels are composed, so it is cheap for big sprites.
    /// </summary>
    public static PixelBuffer FlattenScaled(SpriteDocument doc, int frameIndex, int maxSide, ColorCycleMap? cycle = null,
        bool includeReference = true)
    {
        int longSide = Math.Max(doc.Width, doc.Height);
        if (longSide <= maxSide) return Flatten(doc, frameIndex, cycle: cycle, includeReference: includeReference);

        int factor = (longSide + maxSide - 1) / maxSide;
        int w = (doc.Width + factor - 1) / factor, h = (doc.Height + factor - 1) / factor;
        var result = new PixelBuffer(w, h);
        foreach (var (cel, opacity, mode, index) in VisibleLayers(doc, frameIndex, includeReference))
        {
            var map = cycle?.ForLayer(index);
            bool positional = map?.NeedsPosition == true;
            for (int y = 0; y < h; y++)
            {
                int srcRow = y * factor * doc.Width, dstRow = y * w;
                for (int x = 0; x < w; x++)
                {
                    uint src = cel[srcRow + x * factor];
                    if (src >> 24 == 0) continue;
                    if (map != null) src = positional ? map.MapAt(src, x * factor, y * factor) : map.Map(src);
                    result.Pixels[dstRow + x] = Blend(result.Pixels[dstRow + x], src, opacity, mode);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// The fixed-indices view of <paramref name="region"/>: the frame flattened without cycling, with every pixel whose
    /// colour belongs to a cycle slot drawn as a mark colour and every other pixel dimmed to a dark grey. Same size as the region.
    /// </summary>
    /// <param name="cycleFilter">Mark only this cycle's pixels; -1 marks every cycle.</param>
    /// <param name="perSlotHue">A different hue for each slot; otherwise one purple mark.</param>
    public static PixelBuffer SlotOverlay(SpriteDocument doc, int frameIndex, RectI region, SlotLookup lookup,
        int cycleFilter = -1, bool perSlotHue = true, bool includeReference = false)
    {
        var result = FlattenRegion(doc, frameIndex, region, includeReference: includeReference);
        ApplySlotOverlay(result.Pixels, lookup, cycleFilter, perSlotHue);
        return result;
    }

    /// <summary>Applies the <see cref="SlotOverlay"/> recolouring in place to composed pixels.</summary>
    public static void ApplySlotOverlay(uint[] pixels, SlotLookup lookup, int cycleFilter = -1, bool perSlotHue = true)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            uint c = pixels[i];
            uint alpha = c & 0xFF000000;
            if (alpha == 0) continue;
            int v = lookup.SlotOf(c);
            if (v >= 0 && (cycleFilter < 0 || v >> 8 == cycleFilter))
            {
                pixels[i] = alpha | (perSlotHue ? SlotHue(v & 0xFF, lookup.LengthOf(v >> 8)) : SlotMark);
                continue;
            }
            uint r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
            uint grey = (r * 299 + g * 587 + b * 114 + 500) / 1000;
            uint dim = (grey * 35 + 50) / 100;
            pixels[i] = alpha | dim << 16 | dim << 8 | dim;
        }
    }

    /// <summary>The single mark colour of the slot overlay (RGB only).</summary>
    public const uint SlotMark = 0xB040FF;

    /// <summary>A bright hue for slot <paramref name="slot"/> of <paramref name="count"/>, spread around purple (RGB only).</summary>
    public static uint SlotHue(int slot, int count)
    {
        double hue = 280 + ((slot + 0.5) / Math.Max(1, count) - 0.5) * 240;
        hue = ((hue % 360) + 360) % 360;
        double h = hue / 60, x = 1 - Math.Abs(h % 2 - 1);
        (double r, double g, double b) = (int)h switch
        {
            0 => (1.0, x, 0.0),
            1 => (x, 1.0, 0.0),
            2 => (0.0, 1.0, x),
            3 => (0.0, x, 1.0),
            4 => (x, 0.0, 1.0),
            _ => (1.0, 0.0, x),
        };
        static uint Channel(double v) => (uint)Math.Round(64 + v * 191);
        return Channel(r) << 16 | Channel(g) << 8 | Channel(b);
    }

    /// <summary>Nearest-neighbour resize to any size.</summary>
    public static PixelBuffer ResizeNearest(PixelBuffer source, int width, int height)
    {
        if (width == source.Width && height == source.Height) return source.Clone();
        var result = new PixelBuffer(width, height);
        for (int y = 0; y < height; y++)
        {
            int srcRow = (int)((long)y * source.Height / height) * source.Width;
            for (int x = 0; x < width; x++)
                result.Pixels[y * width + x] = source.Pixels[srcRow + (int)((long)x * source.Width / width)];
        }
        return result;
    }

    /// <summary>Nearest-neighbour integer upscale.</summary>
    public static PixelBuffer Scale(PixelBuffer source, int factor)
    {
        if (factor < 1) throw new ArgumentOutOfRangeException(nameof(factor));
        if (factor == 1) return source.Clone();

        var result = new PixelBuffer(source.Width * factor, source.Height * factor);
        for (int y = 0; y < result.Height; y++)
        {
            int srcRow = y / factor * source.Width;
            int dstRow = y * result.Width;
            for (int x = 0; x < result.Width; x++)
                result.Pixels[dstRow + x] = source.Pixels[srcRow + x / factor];
        }
        return result;
    }
}
