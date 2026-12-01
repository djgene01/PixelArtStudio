using System.Numerics;

namespace PixelArtStudio.Core.Stacking;

/// <summary>A flat one-colour rectangle: four corners, counter-clockwise seen from the side the normal points to.</summary>
public readonly record struct MeshQuad(Vector3 A, Vector3 B, Vector3 C, Vector3 D, Vector3 Normal, uint Color);

public static class VoxelMesher
{
    public const int MaxQuads = 1_000_000;

    /// <summary>
    /// The model's visible surface: faces between two solid voxels are dropped, and neighbouring faces of one colour
    /// are merged into larger rectangles (greedy meshing). Coordinates are in voxels, with the origin at the centre of
    /// the model's base: X and Z are centred, Y runs from 0 to <see cref="VoxelModel.Height"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The surface needs more than <see cref="MaxQuads"/> rectangles.</exception>
    public static List<MeshQuad> Mesh(VoxelModel model)
    {
        var quads = new List<MeshQuad>();
        int[] size = [model.Width, model.SliceCount, model.Depth];
        var scale = new Vector3(1, model.Thickness, 1);
        var origin = new Vector3(model.Width / 2f, 0, model.Depth / 2f);

        Span<int> p = stackalloc int[3];
        // For each axis n, the plane spanned by u and v is chosen so that u x v points along +n.
        for (int n = 0; n < 3; n++)
        {
            int u = (n + 1) % 3, v = (n + 2) % 3;
            var mask = new uint[size[u] * size[v]];
            foreach (int side in (ReadOnlySpan<int>)[1, -1])
            {
                var normal = Axis(n, side);
                for (int layer = 0; layer < size[n]; layer++)
                {
                    p[n] = layer;
                    for (int j = 0; j < size[v]; j++)
                    for (int i = 0; i < size[u]; i++)
                    {
                        (p[u], p[v]) = (i, j);
                        uint color = model.Get(p[0], p[1], p[2]);
                        if (color != 0)
                        {
                            p[n] = layer + side;
                            if (model.Get(p[0], p[1], p[2]) != 0) color = 0;
                            p[n] = layer;
                        }
                        mask[j * size[u] + i] = color;
                    }

                    float plane = side > 0 ? layer + 1 : layer;
                    foreach (var (i, j, w, h, color) in Rectangles(mask, size[u], size[v]))
                    {
                        if (quads.Count >= MaxQuads)
                            throw new InvalidOperationException(
                                $"The model's surface is too detailed (over {MaxQuads:N0} faces). Use a smaller sprite or fewer colours.");
                        Vector3 Corner(int du, int dv) =>
                            (Axis(n, plane) + Axis(u, i + du) + Axis(v, j + dv)) * scale - origin;
                        var a = Corner(0, 0);
                        var b = Corner(w, 0);
                        var c = Corner(w, h);
                        var d = Corner(0, h);
                        quads.Add(side > 0 ? new MeshQuad(a, b, c, d, normal, color) : new MeshQuad(a, d, c, b, normal, color));
                    }
                }
            }
        }
        return quads;
    }

    private static Vector3 Axis(int axis, float value) =>
        axis switch { 0 => new Vector3(value, 0, 0), 1 => new Vector3(0, value, 0), _ => new Vector3(0, 0, value) };

    /// <summary>Covers the non-zero cells of a mask with one-colour rectangles; the mask is cleared on the way.</summary>
    private static IEnumerable<(int X, int Y, int Width, int Height, uint Color)> Rectangles(uint[] mask, int width, int height)
    {
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            uint color = mask[y * width + x];
            if (color == 0) continue;

            int w = 1;
            while (x + w < width && mask[y * width + x + w] == color) w++;
            int h = 1;
            while (y + h < height && mask.AsSpan((y + h) * width + x, w).IndexOfAnyExcept(color) < 0) h++;
            for (int row = y; row < y + h; row++) Array.Clear(mask, row * width + x, w);
            yield return (x, y, w, h, color);
        }
    }
}
