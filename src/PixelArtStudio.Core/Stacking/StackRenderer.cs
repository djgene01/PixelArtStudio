using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

/// <summary>Draws a model the sprite-stacking way, for previews: each level rotated, squashed and lifted.</summary>
public static class StackRenderer
{
    public const double MinPitch = 15, MaxPitch = 90, DefaultPitch = 45;
    public const double DefaultShade = 0.25;

    /// <summary>Side of the square image <see cref="Render"/> returns: large enough for every angle, so it never jumps.</summary>
    public static int ImageSize(VoxelModel model) =>
        (int)Math.Ceiling(Math.Sqrt((double)model.Width * model.Width + (double)model.Depth * model.Depth + (double)model.Height * model.Height)) + 2;

    /// <summary>Renders at one image pixel per voxel; scale it up with nearest-neighbour.</summary>
    /// <param name="yawDegrees">Turn about the vertical axis, clockwise seen from above.</param>
    /// <param name="pitchDegrees">Camera height: 90 looks straight down, small values look from the side.</param>
    /// <param name="shade">How much darker side walls are than tops, 0 to 1.</param>
    public static PixelBuffer Render(VoxelModel model, double yawDegrees, double pitchDegrees = DefaultPitch, double shade = DefaultShade)
    {
        double yaw = yawDegrees * Math.PI / 180;
        double pitch = Math.Clamp(pitchDegrees, MinPitch, MaxPitch) * Math.PI / 180;
        double cos = Snap(Math.Cos(yaw)), sin = Snap(Math.Sin(yaw));
        double squash = Math.Sin(pitch), spacing = Snap(Math.Cos(pitch));
        double keep = 1 - Math.Clamp(shade, 0, 1);

        int size = ImageSize(model);
        var image = new PixelBuffer(size, size);
        // Put the centre on a pixel boundary or middle so an unrotated model lines up with whole pixels.
        double centreX = (size - model.Width) / 2 + model.Width / 2.0;
        double centreY = (size - model.Depth) / 2 + model.Depth / 2.0;
        var lifts = new int[model.Height];
        for (int level = 0; level < model.Height; level++)
            lifts[level] = (int)Math.Round((level + 0.5 - model.Height / 2.0) * spacing, MidpointRounding.AwayFromZero);

        Parallel.For(0, size, py =>
        {
            for (int px = 0; px < size; px++)
            {
                double rx = px + 0.5 - centreX;
                // Higher levels are drawn over lower ones, so the first hit from the top is what shows.
                for (int level = model.Height - 1; level >= 0; level--)
                {
                    double ry = (py + 0.5 - centreY + lifts[level]) / squash;
                    int x = (int)Math.Floor(rx * cos + ry * sin + model.Width / 2.0);
                    int z = (int)Math.Floor(-rx * sin + ry * cos + model.Depth / 2.0);
                    uint color = model.Get(x, level / model.Thickness, z);
                    if (color == 0) continue;
                    bool covered = level + 1 < model.Height && model.Get(x, (level + 1) / model.Thickness, z) != 0;
                    image.Pixels[py * size + px] = covered && spacing > 0 ? Darken(color, keep) : color;
                    break;
                }
            }
        });
        return image;
    }

    /// <summary>Removes the rounding noise of right angles, which would otherwise shift pixel edges.</summary>
    private static double Snap(double value) => Math.Abs(value) < 1e-9 ? 0 : value;

    private static uint Darken(uint color, double keep)
    {
        uint Channel(int shift) => (uint)Math.Round(((color >> shift) & 0xFF) * keep);
        return (color & 0xFF000000) | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }
}
