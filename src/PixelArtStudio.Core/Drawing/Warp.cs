using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>
/// Bends a layer's fronds along a <see cref="WindRig"/>: a looping gust turns each bone segment by an angle that grows
/// towards the tip, and every pixel follows the segment it is skinned to. Only source colours are written.
/// </summary>
public static class Warp
{
    /// <summary>Radius around the rig root that never moves.</summary>
    public const double RootRadius = 1.5;

    /// <summary>
    /// The gust at <paramref name="timeMs"/>, roughly -1..1: three sines at 1, 2 and 5 times the base frequency, so it is
    /// exactly periodic in <paramref name="periodMs"/>.
    /// </summary>
    private const double GustPhase = -0.344594976113356;

    public static double Gust(double timeMs, double periodMs)
    {
        double t = timeMs % periodMs;
        if (t < 0) t += periodMs;
        // Shifted to a rising zero of the sum, so the gust starts calm (Gust(0) = 0) and the fronds do not lean on average.
        double w = 2 * Math.PI * t / periodMs + GustPhase;
        return 0.6 * Math.Sin(w) + 0.3 * Math.Sin(2 * w + 1.1) + 0.1 * Math.Sin(5 * w + 2.7);
    }

    /// <summary>The lag of bone <paramref name="bone"/>: its own value, or a fixed 0..0.5 from the index and seed.</summary>
    public static double LagOf(WindRig rig, int bone)
    {
        if (rig.Bones[bone].Lag is { } lag) return lag;
        uint h = (uint)bone * 0x9E3779B1u ^ (uint)rig.Seed * 0x85EBCA77u;
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        return (h & 0xFFFF) / 65535.0 * 0.5;
    }

    /// <summary>
    /// The absolute bend of bone <paramref name="bone"/> at <paramref name="u"/> (0 base, 1 tip) and time <paramref name="timeMs"/>.
    /// The gust is measured from its value at time 0, so the pose at time 0 is the rest pose: a bake writes the source
    /// frame back unbent, and baking again from it does not bend the fronds twice.
    /// </summary>
    public static double Bend(WindRig rig, int bone, double u, double timeMs)
    {
        double lagMs = LagOf(rig, bone) * u * rig.PeriodMs;
        return rig.AmplitudeRad * rig.Bones[bone].Gain * Math.Pow(Math.Clamp(u, 0, 1), rig.Stiffness) *
               (Gust(timeMs - lagMs, rig.PeriodMs) - Gust(-lagMs, rig.PeriodMs));
    }

    /// <summary>The deformed joints of every bone at <paramref name="timeMs"/> (forward kinematics; the base stays put).</summary>
    public static List<(double X, double Y)[]> PoseAt(WindRig rig, double timeMs) =>
        Enumerable.Range(0, rig.Bones.Count).Select(b => Segments(rig, b, timeMs).Joints).ToList();

    /// <summary>
    /// <paramref name="source"/> (the rest pose) bent to the pose at <paramref name="timeMs"/>. A new buffer; the source
    /// is not changed. At amplitude 0 the result equals the source.
    /// </summary>
    public static PixelBuffer BendCel(WindRig rig, PixelBuffer source, double timeMs)
    {
        int w = source.Width, h = source.Height;
        var result = new PixelBuffer(w, h);
        var segs = new List<Seg>();
        for (int b = 0; b < rig.Bones.Count; b++) segs.AddRange(Segments(rig, b, timeMs).Segs);
        if (segs.Count == 0)
        {
            result.CopyFrom(source);
            return result;
        }

        // Skin: each opaque pixel to its nearest rest segment, or -1 (fixed) near the root or a bone's base.
        var src = source.Pixels;
        var skinSeg = new int[src.Length];
        var skinBone = new int[src.Length];
        double maxMove = 0, maxSkin = 0;
        for (int i = 0; i < src.Length; i++)
        {
            skinSeg[i] = skinBone[i] = -1;
            if (src[i] >> 24 == 0) continue;
            double x = i % w, y = i / w;
            if (Dist(x, y, rig.Root) <= RootRadius) continue;
            int best = -1;
            double bestDist = double.MaxValue;
            for (int s = 0; s < segs.Count; s++)
            {
                double d = segs[s].RestDistance(x, y);
                if (d < bestDist) (best, bestDist) = (s, d);
            }
            var bone = rig.Bones[segs[best].Bone];
            if (Dist(x, y, bone.Points[0]) <= bone.Thickness) continue;
            skinSeg[i] = best;
            skinBone[i] = segs[best].Bone;
            var (dx, dy) = segs[best].Forward(x, y);
            maxMove = Math.Max(maxMove, Math.Abs(dx - x) + Math.Abs(dy - y));
            maxSkin = Math.Max(maxSkin, bestDist);
        }

        var filledBone = new int[src.Length];
        Array.Fill(filledBone, -1);

        if (rig.IntegerOffsets)
        {
            for (int b = 0; b < rig.Bones.Count; b++)
            for (int i = 0; i < src.Length; i++)
            {
                if (skinBone[i] != b) continue;
                double x = i % w, y = i / w;
                var seg = segs[skinSeg[i]];
                var (px, py) = seg.Project(x, y);
                var (qx, qy) = seg.Forward(px, py);
                int tx = (int)x + (int)Math.Round(qx - px, MidpointRounding.AwayFromZero);
                int ty = (int)y + (int)Math.Round(qy - py, MidpointRounding.AwayFromZero);
                if ((uint)tx >= (uint)w || (uint)ty >= (uint)h || filledBone[ty * w + tx] >= 0) continue;
                result.Pixels[ty * w + tx] = src[i];
                filledBone[ty * w + tx] = b;
            }
        }
        else
        {
            // Inverse warp over the bounds of the skinned pixels, grown by the largest move.
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int i = 0; i < src.Length; i++)
            {
                if (skinSeg[i] < 0) continue;
                int x = i % w, y = i / w;
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
            }
            int grow = (int)Math.Ceiling(maxMove) + 2;
            x0 = Math.Max(0, x0 - grow);
            y0 = Math.Max(0, y0 - grow);
            x1 = Math.Min(w - 1, x1 + grow);
            y1 = Math.Min(h - 1, y1 + grow);
            // Only segments within the farthest skin distance (plus rounding) can carry a pixel here.
            double reach = maxSkin + 1.5;
            var order = new List<(double Key, int Seg)>(segs.Count);
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                order.Clear();
                for (int s = 0; s < segs.Count; s++)
                {
                    double d = segs[s].PoseDistance(x, y);
                    if (d <= reach) order.Add((d, s));
                }
                if (order.Count == 0) continue;
                order.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Seg.CompareTo(b.Seg));
                // A sample from the pixel's own segment wins; another segment of the same bone only fills what is left
                // (the outside of a joint), so the inside of a bend does not show the same pixels twice.
                int pick = -1, pickBone = -1;
                foreach (var (_, s) in order)
                {
                    var (sx, sy) = segs[s].Inverse(x, y);
                    int ix = (int)Math.Round(sx, MidpointRounding.AwayFromZero), iy = (int)Math.Round(sy, MidpointRounding.AwayFromZero);
                    if ((uint)ix >= (uint)w || (uint)iy >= (uint)h) continue;
                    int si = iy * w + ix;
                    if (skinSeg[si] == s)
                    {
                        (pick, pickBone) = (si, segs[s].Bone);
                        break;
                    }
                    if (pick < 0 && skinBone[si] == segs[s].Bone && segs[s].Covers(x, y)) (pick, pickBone) = (si, segs[s].Bone);
                }
                if (pick >= 0)
                {
                    result.Pixels[y * w + x] = src[pick];
                    filledBone[y * w + x] = pickBone;
                }
            }

            // One-pixel holes: empty pixels whose four neighbours all came from the same bone, and were not empty at rest.
            var holes = new List<(int Index, uint Color, int Bone)>();
            for (int y = Math.Max(y0, 1); y <= Math.Min(y1, h - 2); y++)
            for (int x = Math.Max(x0, 1); x <= Math.Min(x1, w - 2); x++)
            {
                int i = y * w + x, bone = filledBone[i - 1];
                if (filledBone[i] >= 0 || bone < 0 || src[i] >> 24 == 0 && Enclosed(src, i, w)) continue;
                if (filledBone[i + 1] == bone && filledBone[i - w] == bone && filledBone[i + w] == bone)
                    holes.Add((i, result.Pixels[i - 1], bone));
            }
            foreach (var (i, color, bone) in holes)
            {
                result.Pixels[i] = color;
                filledBone[i] = bone;
            }
        }

        // Fixed pixels (root and bases) stay where they are, over anything that moved there.
        for (int i = 0; i < src.Length; i++)
            if (src[i] >> 24 != 0 && skinSeg[i] < 0) result.Pixels[i] = src[i];
        return result;
    }

    /// <summary>Whether the transparent source pixel <paramref name="i"/> has four opaque neighbours (a hole drawn on purpose).</summary>
    private static bool Enclosed(uint[] src, int i, int w) =>
        src[i - 1] >> 24 != 0 && src[i + 1] >> 24 != 0 && src[i - w] >> 24 != 0 && src[i + w] >> 24 != 0;

    /// <summary>Most pixel x segment tests one bend may take (keeps a bake from stalling the editor).</summary>
    public const long MaxWork = 200_000_000;

    /// <summary>An upper bound of the pixel x segment tests bending a <paramref name="width"/> x <paramref name="height"/> cel takes.</summary>
    public static long Work(WindRig rig, int width, int height) =>
        (long)width * height * Math.Max(1, rig.Bones.Sum(b => b.Points.Count - 1)) * 2;

    private static double Dist(double x, double y, (double X, double Y) p) => Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));

    private static (Seg[] Segs, (double X, double Y)[] Joints) Segments(WindRig rig, int bone, double timeMs)
    {
        var points = rig.Bones[bone].Points;
        var lengths = new double[points.Count - 1];
        double total = 0;
        for (int i = 0; i < lengths.Length; i++)
            total += lengths[i] = Dist(points[i + 1].X, points[i + 1].Y, points[i]);
        var joints = new (double X, double Y)[points.Count];
        joints[0] = points[0];
        var segs = new List<Seg>();
        double s = 0;
        for (int i = 0; i < lengths.Length; i++)
        {
            double len = lengths[i];
            if (len <= 0)
            {
                joints[i + 1] = joints[i];
                continue;
            }
            double u = total > 0 ? (s + len / 2) / total : 0;
            double theta = Bend(rig, bone, u, timeMs);
            double rx = (points[i + 1].X - points[i].X) / len, ry = (points[i + 1].Y - points[i].Y) / len;
            double c = Math.Cos(theta), sn = Math.Sin(theta);
            double qx = rx * c - ry * sn, qy = rx * sn + ry * c;
            joints[i + 1] = (joints[i].X + qx * len, joints[i].Y + qy * len);
            segs.Add(new Seg(bone, points[i], rx, ry, joints[i], qx, qy, len));
            s += len;
        }
        return (segs.ToArray(), joints);
    }

    /// <summary>A bone segment at rest (from P along R) and posed (from Q along D); the posed one is the rest one turned rigidly.</summary>
    private readonly record struct Seg(int Bone, (double X, double Y) P, double Rx, double Ry, (double X, double Y) Q, double Dx, double Dy, double Length)
    {
        public double RestDistance(double x, double y) => SegmentDistance(x, y, P, Rx, Ry);

        public double PoseDistance(double x, double y) => SegmentDistance(x, y, Q, Dx, Dy);

        /// <summary>Whether a posed point lies alongside the posed segment (between its ends).</summary>
        public bool Covers(double x, double y)
        {
            double along = (x - Q.X) * Dx + (y - Q.Y) * Dy;
            return along >= 0 && along <= Length;
        }

        /// <summary>The nearest point of the rest segment.</summary>
        public (double X, double Y) Project(double x, double y)
        {
            double along = Math.Clamp((x - P.X) * Rx + (y - P.Y) * Ry, 0, Length);
            return (P.X + Rx * along, P.Y + Ry * along);
        }

        /// <summary>A rest-pose point moved with the segment.</summary>
        public (double X, double Y) Forward(double x, double y)
        {
            double along = (x - P.X) * Rx + (y - P.Y) * Ry, across = -(x - P.X) * Ry + (y - P.Y) * Rx;
            return (Q.X + Dx * along - Dy * across, Q.Y + Dy * along + Dx * across);
        }

        /// <summary>A posed point taken back to the rest pose.</summary>
        public (double X, double Y) Inverse(double x, double y)
        {
            double along = (x - Q.X) * Dx + (y - Q.Y) * Dy, across = -(x - Q.X) * Dy + (y - Q.Y) * Dx;
            return (P.X + Rx * along - Ry * across, P.Y + Ry * along + Rx * across);
        }

        private double SegmentDistance(double x, double y, (double X, double Y) a, double ux, double uy)
        {
            double along = Math.Clamp((x - a.X) * ux + (y - a.Y) * uy, 0, Length);
            return Dist(x, y, (a.X + ux * along, a.Y + uy * along));
        }
    }
}
