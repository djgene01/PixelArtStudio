using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

public enum GradientShape
{
    /// <summary>Along the drag: the start is the first colour, the end the last.</summary>
    Linear,

    /// <summary>Distance from the start point; the drag length is the radius.</summary>
    Radial,

    /// <summary>Distance inward from the edge of the region; the drag length is the depth (a click uses the deepest point).</summary>
    Distance,

    /// <summary>Along the guides of <see cref="GradientOptions.Field"/>, by flow arrival time; always repeats. The drag is not used.</summary>
    Flow,
}

public enum GradientRegion
{
    /// <summary>Every pixel (inside the clip).</summary>
    All,

    /// <summary>The same-colour area under the start point, like the fill tool.</summary>
    Contiguous,

    /// <summary>Pixels that are not fully transparent.</summary>
    Opaque,
}

/// <param name="Repeat">Wrap past the end instead of stopping at the last colour; radial + repeat over a ramp gives rings.</param>
/// <param name="Clip">Only paint inside this rectangle (e.g. the selection).</param>
/// <param name="Field">The guides for <see cref="GradientShape.Flow"/>; without one a flow fill paints nothing.</param>
public readonly record struct GradientOptions(
    GradientShape Shape = GradientShape.Linear,
    DitherKind Dither = DitherKind.Bayer,
    bool Repeat = false,
    GradientRegion Region = GradientRegion.All,
    RectI? Clip = null,
    FlowField? Field = null);

/// <summary>
/// Gradient fills that only ever paint the given colours, never mixes of them, so the result stays inside a palette
/// and works with colour cycling: a gradient over a cycle's slots paints the slots in order.
/// </summary>
public static class Gradient
{
    /// <summary>
    /// Paints a gradient through <paramref name="colors"/> from (x0, y0) towards (x1, y1). Returns the bounds of the
    /// painted pixels, or null when nothing was painted.
    /// </summary>
    public static RectI? Fill(PixelBuffer target, IReadOnlyList<uint> colors, int x0, int y0, int x1, int y1,
        GradientOptions options, StrokeRecorder? recorder = null) =>
        Fill(target, colors, x0, y0, x1, y1, options, recorder, out _);

    /// <inheritdoc cref="Fill(PixelBuffer, IReadOnlyList{uint}, int, int, int, int, GradientOptions, StrokeRecorder?)"/>
    /// <param name="count">How many pixels were painted.</param>
    public static RectI? Fill(PixelBuffer target, IReadOnlyList<uint> colors, int x0, int y0, int x1, int y1,
        GradientOptions options, StrokeRecorder? recorder, out int count)
    {
        count = 0;
        if (colors.Count == 0) throw new ArgumentException("A gradient needs at least one colour.", nameof(colors));
        if (recorder != null && !ReferenceEquals(recorder.Cel, target)) recorder = null;

        var bounds = options.Clip?.Intersect(target.Bounds) ?? target.Bounds;
        if (bounds.IsEmpty) return null;
        if (options.Shape == GradientShape.Flow && options.Field == null) return null;
        var mask = RegionMask(target, x0, y0, bounds, options.Region);

        double dx = x1 - x0, dy = y1 - y0;
        double length = Math.Sqrt(dx * dx + dy * dy);
        int[]? distance = null;
        double depth = length;
        if (options.Shape == GradientShape.Distance)
        {
            distance = ChamferDistance(mask, bounds.Width, bounds.Height);
            if (length < 1) depth = Math.Max(1, distance.DefaultIfEmpty(0).Max() / 3.0 - 1);
        }
        var arrival = options.Shape == GradientShape.Flow ? options.Field!.ArrivalTimes(mask, bounds) : null;
        bool repeat = options.Repeat || arrival != null;

        int n = colors.Count;
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = bounds.Y; y < bounds.Bottom; y++)
        for (int x = bounds.X; x < bounds.Right; x++)
        {
            int m = (y - bounds.Y) * bounds.Width + x - bounds.X;
            if (!mask[m]) continue;

            double t = options.Shape switch
            {
                GradientShape.Radial => length < 1e-9 ? 0 : Math.Sqrt((x - x0) * (double)(x - x0) + (y - y0) * (double)(y - y0)) / length,
                GradientShape.Distance => (distance![m] / 3.0 - 1) / depth,
                GradientShape.Flow => options.Field!.Position(arrival![m], x, y, colors.Count),
                _ => length < 1e-9 ? 0 : ((x - x0) * dx + (y - y0) * dy) / (length * length),
            };
            uint color = colors[ColorIndex(t, n, options.Dither, repeat, x, y)];

            recorder?.BeforeWrite(x, y);
            target.Pixels[y * target.Width + x] = color;
            count++;
            (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        }
        return right < 0 ? null : new RectI(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>
    /// Which of <paramref name="n"/> colours to paint at position <paramref name="t"/> (0 = first colour, 1 = last).
    /// Without repeat, t is clamped and colour bands meet at even steps; with repeat, t wraps and the last colour
    /// leads back to the first, so the pattern tiles seamlessly.
    /// </summary>
    public static int ColorIndex(double t, int n, DitherKind dither, bool repeat, int x, int y)
    {
        if (n == 1) return 0;
        if (double.IsNaN(t)) t = 0;
        t = repeat ? t - Math.Floor(t) : Math.Clamp(t, 0, 1);

        if (dither == DitherKind.None)
        {
            int band = (int)Math.Floor(t * n);
            return repeat ? band % n : Math.Min(n - 1, band);
        }

        double p = repeat ? t * n : t * (n - 1);
        int i = (int)Math.Floor(p);
        double f = p - i;
        int a = repeat ? i % n : Math.Min(i, n - 1);
        int b = repeat ? (i + 1) % n : Math.Min(i + 1, n - 1);
        bool second = dither == DitherKind.Bayer
            ? f > Dither.Threshold(x, y)
            : f > 2.0 / 3 || (f >= 1.0 / 3 && ((x + y) & 1) == 1);
        return second ? b : a;
    }

    /// <summary>Which pixels of <paramref name="bounds"/> the gradient may paint (row-major over the bounds).</summary>
    public static bool[] RegionMask(PixelBuffer target, int x0, int y0, RectI bounds, GradientRegion region)
    {
        switch (region)
        {
            case GradientRegion.Contiguous:
                return Raster.SameColorRegion(target, x0, y0, bounds, contiguous: true);
            case GradientRegion.Opaque:
            {
                var mask = new bool[bounds.Width * bounds.Height];
                for (int y = 0; y < bounds.Height; y++)
                for (int x = 0; x < bounds.Width; x++)
                    mask[y * bounds.Width + x] = target.Pixels[(bounds.Y + y) * target.Width + bounds.X + x] >> 24 != 0;
                return mask;
            }
            default:
            {
                var mask = new bool[bounds.Width * bounds.Height];
                Array.Fill(mask, true);
                return mask;
            }
        }
    }

    /// <summary>
    /// Two-pass 3-4 chamfer distance from outside the mask (and outside the grid), in thirds of a pixel: mask
    /// pixels at the edge are 3, the next ring about 6, and so on. Pixels outside the mask are 0.
    /// </summary>
    internal static int[] ChamferDistance(bool[] mask, int width, int height)
    {
        const int Far = int.MaxValue / 2;
        var d = new int[mask.Length];
        for (int i = 0; i < d.Length; i++) d[i] = mask[i] ? Far : 0;
        int At(int x, int y) => x < 0 || y < 0 || x >= width || y >= height ? 0 : d[y * width + x];

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = y * width + x;
            if (d[i] == 0) continue;
            d[i] = Math.Min(d[i], Math.Min(Math.Min(At(x - 1, y) + 3, At(x, y - 1) + 3), Math.Min(At(x - 1, y - 1) + 4, At(x + 1, y - 1) + 4)));
        }
        for (int y = height - 1; y >= 0; y--)
        for (int x = width - 1; x >= 0; x--)
        {
            int i = y * width + x;
            if (d[i] == 0) continue;
            d[i] = Math.Min(d[i], Math.Min(Math.Min(At(x + 1, y) + 3, At(x, y + 1) + 3), Math.Min(At(x + 1, y + 1) + 4, At(x - 1, y + 1) + 4)));
        }
        return d;
    }
}
