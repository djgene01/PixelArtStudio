using PixelArtStudio.Core.Drawing;

namespace PixelArtStudio.Core.Model;

/// <summary>Copies cels from one document into another, at an offset (used by copy_from_document).</summary>
public static class CelCopy
{
    /// <summary>
    /// Copies frames <paramref name="firstFrame"/> to <paramref name="lastFrame"/> of <paramref name="source"/> into
    /// <paramref name="target"/> starting at <paramref name="toFrame"/>. Layers are matched by index (all layers when
    /// <paramref name="layers"/> is null). Each source canvas is placed with its top-left at (<paramref name="x"/>,
    /// <paramref name="y"/>) and the rest is clipped. Frames and layers the target lacks are added. The source is not changed.
    /// <para>
    /// With <paramref name="skipTransparent"/> true, a transparent source pixel leaves the target pixel as it is, and a
    /// semi-transparent one is blended over it (normal blend). With false, every source pixel replaces the target pixel,
    /// transparent ones included.
    /// </para>
    /// </summary>
    public static void Copy(SpriteDocument source, SpriteDocument target, int firstFrame, int lastFrame, int toFrame,
        IReadOnlyList<int>? layers, int x, int y, bool skipTransparent)
    {
        int count = lastFrame - firstFrame + 1;
        var chosen = layers ?? Enumerable.Range(0, source.Layers.Count).ToList();
        int topLayer = chosen.Max();

        while (target.Frames.Count < toFrame + count) target.AddFrame(target.Frames.Count - 1);
        while (target.Layers.Count <= topLayer) target.AddLayer(target.Layers.Count - 1);

        for (int k = 0; k < count; k++)
        {
            foreach (int layer in chosen)
            {
                PixelBuffer from = source.GetCel(firstFrame + k, layer);
                PixelBuffer into = target.GetCel(toFrame + k, layer);
                if (skipTransparent) BlendOnto(into, from, x, y);
                else Selection.Paste(into, from, x, y, skipTransparent: false);
            }
        }
    }

    /// <summary>Blends every non-transparent source pixel over the target at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static void BlendOnto(PixelBuffer target, PixelBuffer source, int x, int y)
    {
        for (int sy = 0; sy < source.Height; sy++)
        {
            for (int sx = 0; sx < source.Width; sx++)
            {
                uint src = source.Get(sx, sy);
                if (src >> 24 == 0) continue;
                int tx = x + sx, ty = y + sy;
                if (tx < 0 || ty < 0 || tx >= target.Width || ty >= target.Height) continue;
                target.Set(tx, ty, Compositor.BlendOver(target.Get(tx, ty), src));
            }
        }
    }
}
