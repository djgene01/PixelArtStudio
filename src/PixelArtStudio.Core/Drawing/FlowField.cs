using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>A drawn flow line: the water runs from the first point to the last, <paramref name="Speed"/> times as fast as normal.</summary>
public sealed record FlowGuide(IReadOnlyList<(double X, double Y)> Points, double Speed = 1);

/// <summary>
/// A direction field from drawn guides, and the "time of arrival" of the flow at each pixel. Painting a colour cycle's
/// slots by arrival time makes the cycle's forward rotation run downstream along the guides, round corners included.
/// </summary>
/// <remarks>
/// Pixels whose nearest guide point lies on the guide (not past an end or round the outside of a corner) take the arc
/// length of that point, so the bands lie straight across the flow. The rest (past the ends, outer corners, pockets)
/// are reached by an anisotropic Dijkstra in which moving against or across the flow costs more than moving with it.
/// </remarks>
public sealed class FlowField
{
    public const int MaxGuides = 64;
    public const int MaxSegments = 1024;
    public const int MaxPixels = 4 * 1024 * 1024;
    public const double MinSpeed = 0.05, MaxSpeed = 20;

    /// <summary>Most masked pixel x guide segment tests one fill may take (keeps a fill from stalling the editor).</summary>
    public const long MaxWork = 200_000_000;

    private readonly Guide[] _guides;
    private readonly int _segments;

    public FlowField(IReadOnlyList<FlowGuide> guides, double bandLength = 12, double jitter = 0, int seed = 0, double anisotropy = 4)
    {
        if (guides.Count == 0) throw new ArgumentException("A flow fill needs at least one guide.", nameof(guides));
        if (guides.Count > MaxGuides) throw new ArgumentException($"A flow fill takes at most {MaxGuides} guides.", nameof(guides));
        if (!(bandLength >= 1)) throw new ArgumentException("The band length must be at least 1 pixel.", nameof(bandLength));
        if (!(anisotropy >= 0)) throw new ArgumentException("The anisotropy cannot be negative.", nameof(anisotropy));
        if (!double.IsFinite(jitter) || jitter < 0) throw new ArgumentException("The jitter cannot be negative.", nameof(jitter));

        _guides = new Guide[guides.Count];
        int segments = 0;
        for (int g = 0; g < guides.Count; g++)
        {
            var guide = guides[g];
            if (!double.IsFinite(guide.Speed) || guide.Speed < MinSpeed || guide.Speed > MaxSpeed)
                throw new ArgumentException($"Guide {g}: the speed must be {MinSpeed} to {MaxSpeed}.", nameof(guides));
            var points = Simplify(guide.Points);
            if (points.Count < 2) throw new ArgumentException($"Guide {g} needs two different points.", nameof(guides));
            segments += points.Count - 1;
            _guides[g] = new Guide(points, guide.Speed);
        }
        if (segments > MaxSegments) throw new ArgumentException($"The guides have more than {MaxSegments} segments.", nameof(guides));
        _segments = segments;

        BandLength = bandLength;
        Jitter = jitter;
        Seed = seed;
        Anisotropy = anisotropy;
    }

    /// <summary>Pixels of flow for one trip through all the colours.</summary>
    public double BandLength { get; }

    /// <summary>Noise added to the band position, in colours (0 = clean bands).</summary>
    public double Jitter { get; }

    public int Seed { get; }

    /// <summary>The extra cost of moving across the flow (k in the edge cost).</summary>
    public double Anisotropy { get; }

    public int GuideCount => _guides.Length;

    /// <summary>The simplified points of a guide.</summary>
    public IReadOnlyList<(double X, double Y)> GuidePoints(int guide) => _guides[guide].Points;

    /// <summary>The unit flow direction at (x, y) and the local speed: the tangents of the two nearest guides, weighted by 1/(d²+1).</summary>
    public (double X, double Y, double Speed) Direction(double x, double y) => Direction(x, y, out _);

    private (double X, double Y, double Speed) Direction(double x, double y, out Near best)
    {
        Near second = default;
        best = default;
        best.Distance = second.Distance = double.MaxValue;
        for (int g = 0; g < _guides.Length; g++)
        {
            var near = _guides[g].Nearest(x, y);
            if (near.Distance < best.Distance) (second, best) = (best, near);
            else if (near.Distance < second.Distance) second = near;
        }
        double w1 = 1 / (best.Distance * best.Distance + 1);
        double vx = best.Tx * w1, vy = best.Ty * w1, speed = best.Speed * w1, weight = w1;
        if (second.Distance < double.MaxValue)
        {
            double w2 = 1 / (second.Distance * second.Distance + 1);
            vx += second.Tx * w2;
            vy += second.Ty * w2;
            speed += second.Speed * w2;
            weight += w2;
        }
        double length = Math.Sqrt(vx * vx + vy * vy);
        return length < 1e-9 ? (best.Tx, best.Ty, best.Speed) : (vx / length, vy / length, speed / weight);
    }

    /// <summary>
    /// The cost of a step (dx, dy) from a pixel whose flow is (vx, vy) at <paramref name="speed"/>:
    /// |d| * (1 + k * (1 - max(0, d̂·v))) / speed. A step with the flow costs |d| / speed; across or against it costs more.
    /// </summary>
    public static double EdgeCost(double dx, double dy, double vx, double vy, double speed, double anisotropy)
    {
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-12) return 0;
        double along = Math.Max(0, (dx * vx + dy * vy) / length);
        return length * (1 + anisotropy * (1 - along)) / speed;
    }

    /// <summary>
    /// The arrival time (in pixels of flow at speed 1) of each pixel of <paramref name="bounds"/> where
    /// <paramref name="mask"/> is set (row-major over the bounds); NaN elsewhere.
    /// </summary>
    public double[] ArrivalTimes(bool[] mask, RectI bounds)
    {
        int width = bounds.Width, height = bounds.Height, count = width * height;
        if (mask.Length != count) throw new ArgumentException("The mask does not match the bounds.", nameof(mask));
        if (count > MaxPixels) throw new ArgumentException($"A flow fill covers at most {MaxPixels} pixels; clip it to a smaller region.");
        long work = (long)mask.Count(m => m) * _segments;
        if (work > MaxWork)
            throw new ArgumentException(
                $"This flow fill needs {work:N0} pixel x segment tests (at most {MaxWork:N0}); fill a smaller region or draw simpler guides.");

        var time = new double[count];
        Array.Fill(time, double.NaN);
        var final = new bool[count];
        var vx = new float[count];
        var vy = new float[count];
        var speed = new float[count];
        var fallback = new double[count];
        var queue = new PriorityQueue<int, (double, int)>();

        for (int i = 0; i < count; i++)
        {
            if (!mask[i]) continue;
            int x = bounds.X + i % width, y = bounds.Y + i / width;
            var (dx, dy, s) = Direction(x, y, out var best);
            (vx[i], vy[i], speed[i]) = ((float)dx, (float)dy, (float)s);
            // Rounded so that rounding noise in the projection cannot tip a pixel exactly on a band edge into the previous band.
            fallback[i] = Math.Round(best.Arc / best.Speed, 9);
            if (best.Interior)
            {
                time[i] = fallback[i];
                final[i] = true;
                queue.Enqueue(i, (time[i], i));
                continue;
            }
            foreach (var guide in _guides)
            {
                var (sx, sy) = guide.Points[0];
                if ((x - sx) * (x - sx) + (y - sy) * (y - sy) <= 1.5 * 1.5)
                {
                    time[i] = 0;
                    final[i] = true;
                    queue.Enqueue(i, (0, i));
                    break;
                }
            }
        }

        ReadOnlySpan<int> stepX = [1, -1, 0, 0, 1, 1, -1, -1];
        ReadOnlySpan<int> stepY = [0, 0, 1, -1, 1, -1, 1, -1];
        var done = new bool[count];
        while (queue.TryDequeue(out int i, out var priority))
        {
            if (done[i] || priority.Item1 > time[i]) continue;
            done[i] = true;
            int x = i % width, y = i / width;
            for (int s = 0; s < 8; s++)
            {
                int nx = x + stepX[s], ny = y + stepY[s];
                if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                int j = ny * width + nx;
                if (!mask[j] || final[j] || done[j]) continue;
                double t = time[i] + EdgeCost(stepX[s], stepY[s], vx[i], vy[i], speed[i], Anisotropy);
                if (double.IsNaN(time[j]) || t < time[j])
                {
                    time[j] = t;
                    queue.Enqueue(j, (t, j));
                }
            }
        }

        for (int i = 0; i < count; i++)
            if (mask[i] && double.IsNaN(time[i])) time[i] = fallback[i];
        return time;
    }

    /// <summary>Where arrival time <paramref name="time"/> at (x, y) falls in a ramp of <paramref name="colors"/> colours (1 = one full trip).</summary>
    public double Position(double time, int x, int y, int colors)
    {
        // Wrap in pixels before dividing: 12 % 10 / 10 is exactly 0.2, where 12 / 10 - 1 is just under it.
        double wrapped = time % BandLength;
        if (wrapped < 0) wrapped += BandLength;
        return wrapped / BandLength + (Jitter == 0 ? 0 : Jitter * (ValueNoise(x / 4.0, y / 4.0, Seed) - 0.5) / colors);
    }

    /// <summary>Smooth value noise in [0, 1) on a unit lattice.</summary>
    public static double ValueNoise(double x, double y, int seed)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        double a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed), c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
        return (a + (b - a) * fx) + ((c + (d - c) * fx) - (a + (b - a) * fx)) * fy;
    }

    private static double Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)seed * 0xCB1AB31Fu;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            h ^= h >> 15;
            return (h >> 8) / (double)(1 << 24);
        }
    }

    /// <summary>Drops repeated points and points within half a pixel of the line through their neighbours (Douglas-Peucker).</summary>
    private static List<(double X, double Y)> Simplify(IReadOnlyList<(double X, double Y)> points)
    {
        var unique = new List<(double X, double Y)>();
        foreach (var p in points)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new ArgumentException("Guide points must be finite numbers.");
            if (unique.Count == 0 || unique[^1] != p) unique.Add(p);
        }
        if (unique.Count <= 2) return unique;
        var keep = new bool[unique.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, unique.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            double worst = 0;
            int index = -1;
            for (int i = a + 1; i < b; i++)
            {
                double d = SegmentDistance(unique[i], unique[a], unique[b]);
                if (d > worst) (worst, index) = (d, i);
            }
            if (index < 0 || worst <= 0.5) continue;
            keep[index] = true;
            stack.Push((a, index));
            stack.Push((index, b));
        }
        return unique.Where((_, i) => keep[i]).ToList();
    }

    private static double SegmentDistance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, ll = dx * dx + dy * dy;
        double u = ll < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / ll, 0, 1);
        double ex = a.X + u * dx - p.X, ey = a.Y + u * dy - p.Y;
        return Math.Sqrt(ex * ex + ey * ey);
    }

    private struct Near
    {
        public double Distance, Arc, Tx, Ty, Speed;

        /// <summary>The nearest point is the foot of a perpendicular on the guide, not an end clamped to or the outside of a corner.</summary>
        public bool Interior;
    }

    private sealed class Guide
    {
        public Guide(List<(double X, double Y)> points, double speed)
        {
            Points = points;
            Speed = speed;
            Arc = new double[points.Count];
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].X - points[i - 1].X, dy = points[i].Y - points[i - 1].Y;
                Arc[i] = Arc[i - 1] + Math.Sqrt(dx * dx + dy * dy);
            }
        }

        public List<(double X, double Y)> Points { get; }
        public double Speed { get; }
        public double[] Arc { get; }

        public Near Nearest(double x, double y)
        {
            var best = new Near { Distance = double.MaxValue, Speed = Speed };
            for (int i = 0; i + 1 < Points.Count; i++)
            {
                var (ax, ay) = Points[i];
                var (bx, by) = Points[i + 1];
                double dx = bx - ax, dy = by - ay, length = Arc[i + 1] - Arc[i];
                double raw = ((x - ax) * dx + (y - ay) * dy) / (length * length);
                double u = Math.Clamp(raw, 0, 1);
                double ex = ax + u * dx - x, ey = ay + u * dy - y;
                double d = Math.Sqrt(ex * ex + ey * ey);
                // Ties (e.g. on the bisector inside a corner) keep the earlier segment, so results are deterministic.
                if (d < best.Distance - 1e-9)
                {
                    best.Distance = d;
                    best.Arc = Arc[i] + u * length;
                    best.Tx = dx / length;
                    best.Ty = dy / length;
                    best.Interior = raw is >= 0 and <= 1;
                }
                else if (d <= best.Distance + 1e-9 && raw is >= 0 and <= 1)
                {
                    best.Interior = true;
                }
            }
            return best;
        }
    }
}

/// <summary>A picture of a flow field: the image dimmed, the guides in cyan and yellow direction arrows on a grid.</summary>
public static class FlowPreview
{
    public const int MaxCanvas = 1024;
    public const uint GuideColor = 0xFF00E5FF, ArrowColor = 0xFFFFD040;

    public static PixelBuffer Render(PixelBuffer image, FlowField field, int spacing = 6)
    {
        int scale = Math.Clamp(512 / Math.Max(1, Math.Max(image.Width, image.Height)), 1, 16);
        var dimmed = new PixelBuffer(image.Width, image.Height);
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            uint c = image.Pixels[i];
            double luma = ((c >> 16 & 0xFF) * 0.299 + (c >> 8 & 0xFF) * 0.587 + (c & 0xFF) * 0.114) * (c >> 24) / 255.0;
            uint g = (uint)(24 + luma * 0.35);
            dimmed.Pixels[i] = 0xFF000000 | g << 16 | g << 8 | g;
        }
        var result = Compositor.Scale(dimmed, scale);
        var plain = new PaintOptions();
        double half = scale / 2.0;

        for (int y = spacing / 2; y < image.Height; y += spacing)
        for (int x = spacing / 2; x < image.Width; x += spacing)
        {
            var (vx, vy, speed) = field.Direction(x, y);
            double length = spacing * scale * 0.4 * Math.Clamp(Math.Sqrt(speed), 0.5, 1.5);
            double cx = x * scale + half, cy = y * scale + half;
            int tx = (int)Math.Round(cx + vx * length), ty = (int)Math.Round(cy + vy * length);
            Raster.Line(result, (int)Math.Round(cx - vx * length), (int)Math.Round(cy - vy * length), tx, ty, ArrowColor, plain);
            double head = Math.Max(2, length * 0.45);
            foreach (double side in new[] { 1.0, -1.0 })
            {
                double hx = -vx * 0.8 - vy * 0.6 * side, hy = -vy * 0.8 + vx * 0.6 * side;
                Raster.Line(result, tx, ty, (int)Math.Round(tx + hx * head), (int)Math.Round(ty + hy * head), ArrowColor, plain);
            }
        }

        for (int g = 0; g < field.GuideCount; g++)
        {
            var points = field.GuidePoints(g);
            for (int i = 1; i < points.Count; i++)
                Raster.Line(result, (int)Math.Round(points[i - 1].X * scale + half), (int)Math.Round(points[i - 1].Y * scale + half),
                    (int)Math.Round(points[i].X * scale + half), (int)Math.Round(points[i].Y * scale + half), GuideColor, plain);
        }
        return result;
    }
}
