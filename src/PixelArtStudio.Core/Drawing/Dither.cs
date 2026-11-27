namespace PixelArtStudio.Core.Drawing;

public enum DitherKind
{
    None,

    /// <summary>Ordered 4x4 Bayer pattern.</summary>
    Bayer,

    /// <summary>Solid near each colour, a 1-pixel checkerboard in the middle third between two colours.</summary>
    Checker,
}

/// <summary>Ordered dithering with the 4x4 Bayer matrix.</summary>
public static class Dither
{
    /// <summary>Coverage levels in sixteenths: 25%, 50% and 75%.</summary>
    public const int Quarter = 4, Half = 8, ThreeQuarters = 12, Solid = 16;

    private static readonly int[] Bayer4 = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    /// <summary>The Bayer rank of (x, y), 0..15; the pattern repeats every 4 pixels.</summary>
    public static int Rank(int x, int y) => Bayer4[(y & 3) * 4 + (x & 3)];

    /// <summary>The Bayer threshold of (x, y) as a fraction strictly between 0 and 1.</summary>
    public static double Threshold(int x, int y) => (Rank(x, y) + 0.5) / 16;

    /// <summary>Whether (x, y) is painted at a coverage of <paramref name="level16"/> sixteenths (16 or more is solid).</summary>
    public static bool Covers(int x, int y, int level16) => Rank(x, y) < level16;

    /// <summary>Whether a <see cref="PaintOptions.DitherLevel"/> leaves gaps (1 to 15); 0 and 16 paint solid.</summary>
    public static bool IsPartial(int level16) => level16 is > 0 and < Solid;
}
