using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>Turns a picture into pixel art: shrinks it, optionally cuts out the background, and limits it to a palette.</summary>
public static class Pixelate
{
    public const int MaxColors = 256;

    /// <summary>
    /// Shrinks <paramref name="source"/> to <paramref name="width"/> x <paramref name="height"/> by averaging the pixels each
    /// output pixel covers (transparent pixels count for nothing), so thin lines and small details survive.
    /// </summary>
    public static PixelBuffer Shrink(PixelBuffer source, int width, int height)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width), "The size must be at least 1x1.");
        var result = new PixelBuffer(width, height);
        for (int y = 0; y < height; y++)
        {
            int y0 = (int)((long)y * source.Height / height);
            int y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * source.Height / height));
            for (int x = 0; x < width; x++)
            {
                int x0 = (int)((long)x * source.Width / width);
                int x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * source.Width / width));
                long a = 0, r = 0, g = 0, b = 0;
                int count = 0;
                for (int sy = y0; sy < y1; sy++)
                for (int sx = x0; sx < x1; sx++)
                {
                    uint p = source.Get(sx, sy);
                    uint pa = p >> 24;
                    a += pa;
                    r += ((p >> 16) & 0xFF) * pa;
                    g += ((p >> 8) & 0xFF) * pa;
                    b += (p & 0xFF) * pa;
                    count++;
                }
                if (a == 0) continue;
                uint alpha = (uint)((a + count / 2) / count);
                if (alpha < 128) continue;   // mostly empty: stays transparent
                result.Set(x, y, 0xFF000000 | (uint)(r / a) << 16 | (uint)(g / a) << 8 | (uint)(b / a));
            }
        }
        return result;
    }

    /// <summary>
    /// Makes the background transparent: every pixel that is connected to the edge of the picture and within
    /// <paramref name="tolerance"/> (0-255, per colour channel) of the most common edge colour. Returns how many pixels it removed.
    /// </summary>
    public static int RemoveBackground(PixelBuffer image, int tolerance)
    {
        int w = image.Width, h = image.Height;
        var edge = new Dictionary<uint, int>();
        void Count(int x, int y)
        {
            uint p = image.Get(x, y);
            if (p >> 24 != 0) edge[p] = edge.GetValueOrDefault(p) + 1;
        }
        for (int x = 0; x < w; x++) { Count(x, 0); Count(x, h - 1); }
        for (int y = 1; y < h - 1; y++) { Count(0, y); Count(w - 1, y); }
        if (edge.Count == 0) return 0;
        uint background = edge.MaxBy(kv => kv.Value).Key;

        bool Near(uint p) => p >> 24 != 0
            && Math.Abs((int)((p >> 16) & 0xFF) - (int)((background >> 16) & 0xFF)) <= tolerance
            && Math.Abs((int)((p >> 8) & 0xFF) - (int)((background >> 8) & 0xFF)) <= tolerance
            && Math.Abs((int)(p & 0xFF) - (int)(background & 0xFF)) <= tolerance;

        var seen = new bool[w * h];
        var queue = new Queue<int>();
        void Push(int x, int y)
        {
            int i = y * w + x;
            if (seen[i] || !Near(image.Pixels[i])) return;
            seen[i] = true;
            queue.Enqueue(i);
        }
        for (int x = 0; x < w; x++) { Push(x, 0); Push(x, h - 1); }
        for (int y = 0; y < h; y++) { Push(0, y); Push(w - 1, y); }

        int removed = 0;
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % w, y = i / w;
            image.Pixels[i] = 0;
            removed++;
            if (x > 0) Push(x - 1, y);
            if (x < w - 1) Push(x + 1, y);
            if (y > 0) Push(x, y - 1);
            if (y < h - 1) Push(x, y + 1);
        }
        return removed;
    }

    /// <summary>
    /// Picks up to <paramref name="maxColors"/> colours that represent the opaque pixels (median cut), darkest first.
    /// Colours are opaque.
    /// </summary>
    public static List<uint> BuildPalette(PixelBuffer image, int maxColors)
    {
        if (maxColors < 1 || maxColors > MaxColors) throw new ArgumentOutOfRangeException(nameof(maxColors), $"maxColors must be 1 to {MaxColors}.");
        var counts = new Dictionary<uint, int>();
        foreach (uint p in image.Pixels)
            if (p >> 24 != 0) counts[p | 0xFF000000] = counts.GetValueOrDefault(p | 0xFF000000) + 1;
        if (counts.Count == 0) return [];

        var boxes = new List<List<(uint Color, int Count)>> { counts.Select(kv => (kv.Key, kv.Value)).ToList() };
        while (boxes.Count < maxColors)
        {
            int best = -1;
            long bestRange = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                if (boxes[i].Count < 2) continue;
                long range = Range(boxes[i], out _);
                if (range > bestRange) (best, bestRange) = (i, range);
            }
            if (best < 0) break;

            var box = boxes[best];
            Range(box, out int channel);
            box.Sort((a, c) => Channel(a.Color, channel).CompareTo(Channel(c.Color, channel)));
            long total = box.Sum(e => (long)e.Count), run = 0;
            int split = 1;
            for (int i = 0; i < box.Count - 1; i++)
            {
                run += box[i].Count;
                split = i + 1;
                if (run * 2 >= total) break;
            }
            boxes[best] = box.GetRange(0, split);
            boxes.Add(box.GetRange(split, box.Count - split));
        }

        return boxes
            .Select(Average)
            .Distinct()
            .OrderBy(c => 299 * ((c >> 16) & 0xFF) + 587 * ((c >> 8) & 0xFF) + 114 * (c & 0xFF))
            .ToList();
    }

    /// <summary>
    /// Repaints the opaque pixels of <paramref name="image"/> with the nearest colour of <paramref name="palette"/>.
    /// <paramref name="dither"/> is 0 (none) or 25, 50 or 75: the Bayer pattern nudges each pixel before matching, which
    /// breaks up flat bands at the cost of a speckled look. Returns the palette colours that ended up used.
    /// </summary>
    public static List<uint> Remap(PixelBuffer image, IReadOnlyList<uint> palette, int dither = 0)
    {
        if (palette.Count == 0) throw new ArgumentException("The palette is empty.", nameof(palette));
        if (dither is not (0 or 25 or 50 or 75)) throw new ArgumentOutOfRangeException(nameof(dither), "dither must be 0, 25, 50 or 75.");
        double spread = dither * 1.2;   // 30, 60 or 90 levels of 255
        var cache = new Dictionary<uint, uint>();
        var used = new HashSet<uint>();
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            uint p = image.Pixels[y * image.Width + x];
            if (p >> 24 == 0) continue;
            double offset = dither == 0 ? 0 : (Dither.Threshold(x, y) - 0.5) * spread;
            int r = Clamp(((p >> 16) & 0xFF) + offset), g = Clamp(((p >> 8) & 0xFF) + offset), b = Clamp((p & 0xFF) + offset);
            uint key = (uint)r << 16 | (uint)g << 8 | (uint)b;
            if (!cache.TryGetValue(key, out uint mapped)) cache[key] = mapped = Nearest(palette, r, g, b);
            image.Pixels[y * image.Width + x] = mapped;
            used.Add(mapped);
        }
        return palette.Where(used.Contains).ToList();
    }

    private static int Clamp(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);

    private static uint Nearest(IReadOnlyList<uint> palette, int r, int g, int b)
    {
        uint best = palette[0];
        long bestDistance = long.MaxValue;
        foreach (uint c in palette)
        {
            long dr = (long)((c >> 16) & 0xFF) - r, dg = (long)((c >> 8) & 0xFF) - g, db = (long)(c & 0xFF) - b;
            // Weighted towards green and away from blue, as the eye is.
            long d = 2 * dr * dr + 4 * dg * dg + 3 * db * db;
            if (d < bestDistance) (best, bestDistance) = (c, d);
        }
        return best | 0xFF000000;
    }

    private static int Channel(uint color, int channel) => (int)((color >> (16 - 8 * channel)) & 0xFF);

    /// <summary>The widest colour range in the box, and which channel (0 red, 1 green, 2 blue) it is in.</summary>
    private static long Range(List<(uint Color, int Count)> box, out int channel)
    {
        channel = 0;
        long best = -1;
        for (int c = 0; c < 3; c++)
        {
            int min = 255, max = 0;
            foreach (var (color, _) in box)
            {
                int v = Channel(color, c);
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }
            if (max - min > best) (best, channel) = (max - min, c);
        }
        return best;
    }

    private static uint Average(List<(uint Color, int Count)> box)
    {
        long n = 0, r = 0, g = 0, b = 0;
        foreach (var (color, count) in box)
        {
            n += count;
            r += (long)Channel(color, 0) * count;
            g += (long)Channel(color, 1) * count;
            b += (long)Channel(color, 2) * count;
        }
        return 0xFF000000 | (uint)(r / n) << 16 | (uint)(g / n) << 8 | (uint)(b / n);
    }
}
