using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>Outline and drop shadow around the opaque pixels of a cel or part of it.</summary>
public static class Effects
{
    /// <summary>
    /// Outlines the opaque pixels inside <paramref name="region"/> (default: the whole cel). An outer outline paints
    /// transparent pixels next to them (it may reach one pixel outside the region); an inner outline recolours the
    /// opaque pixels that touch a transparent pixel or the cel edge. <paramref name="corners"/> counts diagonal
    /// neighbours too. Returns the bounds of the changed pixels, or null.
    /// </summary>
    public static RectI? Outline(PixelBuffer cel, uint color, bool inner, bool corners, RectI? region = null, StrokeRecorder? recorder = null)
    {
        var area = region?.Intersect(cel.Bounds) ?? cel.Bounds;
        if (area.IsEmpty) return null;
        var mask = OpaqueMask(cel, area);
        var targets = inner ? area : area.Inflate(1).Intersect(cel.Bounds);
        var changed = new List<(int X, int Y)>();

        for (int y = targets.Y; y < targets.Bottom; y++)
        for (int x = targets.X; x < targets.Right; x++)
        {
            bool opaque = cel.Pixels[y * cel.Width + x] >> 24 != 0;
            if (inner)
            {
                if (!mask[y * cel.Width + x]) continue;
                if (AnyNeighbour(x, y, corners, (nx, ny) => !cel.Contains(nx, ny) || cel.Pixels[ny * cel.Width + nx] >> 24 == 0))
                    changed.Add((x, y));
            }
            else if (!opaque && AnyNeighbour(x, y, corners, (nx, ny) => cel.Contains(nx, ny) && mask[ny * cel.Width + nx]))
            {
                changed.Add((x, y));
            }
        }
        return Paint(cel, changed, color, recorder);
    }

    /// <summary>
    /// Paints <paramref name="color"/> on transparent pixels whose pixel (x - dx, y - dy) is opaque, for the opaque
    /// pixels inside <paramref name="region"/> (default: the whole cel). Returns the bounds of the changed pixels, or null.
    /// </summary>
    public static RectI? DropShadow(PixelBuffer cel, uint color, int dx, int dy, RectI? region = null, StrokeRecorder? recorder = null)
    {
        var area = region?.Intersect(cel.Bounds) ?? cel.Bounds;
        if (area.IsEmpty || (dx == 0 && dy == 0)) return null;
        var mask = OpaqueMask(cel, area);
        var changed = new List<(int X, int Y)>();
        for (int y = area.Y; y < area.Bottom; y++)
        for (int x = area.X; x < area.Right; x++)
        {
            if (!mask[y * cel.Width + x]) continue;
            int tx = x + dx, ty = y + dy;
            if (cel.Contains(tx, ty) && cel.Pixels[ty * cel.Width + tx] >> 24 == 0) changed.Add((tx, ty));
        }
        return Paint(cel, changed, color, recorder);
    }

    /// <summary>Opaque pixels inside <paramref name="area"/>, indexed like the cel.</summary>
    private static bool[] OpaqueMask(PixelBuffer cel, RectI area)
    {
        var mask = new bool[cel.Pixels.Length];
        for (int y = area.Y; y < area.Bottom; y++)
        for (int x = area.X; x < area.Right; x++)
            mask[y * cel.Width + x] = cel.Pixels[y * cel.Width + x] >> 24 != 0;
        return mask;
    }

    private static bool AnyNeighbour(int x, int y, bool corners, Func<int, int, bool> test)
    {
        if (test(x - 1, y) || test(x + 1, y) || test(x, y - 1) || test(x, y + 1)) return true;
        return corners && (test(x - 1, y - 1) || test(x + 1, y - 1) || test(x - 1, y + 1) || test(x + 1, y + 1));
    }

    /// <summary>Writes the pixels found by a pass (only after the pass, so the source pixels are read unchanged).</summary>
    private static RectI? Paint(PixelBuffer cel, List<(int X, int Y)> pixels, uint color, StrokeRecorder? recorder)
    {
        if (recorder != null && !ReferenceEquals(recorder.Cel, cel)) recorder = null;
        var bounds = default(RectI);
        foreach (var (x, y) in pixels)
        {
            if (cel.Pixels[y * cel.Width + x] == color) continue;
            recorder?.BeforeWrite(x, y);
            cel.Pixels[y * cel.Width + x] = color;
            bounds = bounds.Union(new RectI(x, y, 1, 1));
        }
        return bounds.IsEmpty ? null : bounds;
    }
}
