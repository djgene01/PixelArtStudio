using System.Numerics;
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
        var camera = Camera.For(model, yawDegrees, pitchDegrees);
        double keep = 1 - Math.Clamp(shade, 0, 1);
        int size = camera.Size;
        var image = new PixelBuffer(size, size);
        var lifts = new int[model.Height];
        for (int level = 0; level < model.Height; level++)
            lifts[level] = (int)Math.Round((level + 0.5 - model.Height / 2.0) * camera.Spacing, MidpointRounding.AwayFromZero);

        Parallel.For(0, size, py =>
        {
            for (int px = 0; px < size; px++)
            {
                double rx = px + 0.5 - camera.CentreX;
                // Higher levels are drawn over lower ones, so the first hit from the top is what shows.
                for (int level = model.Height - 1; level >= 0; level--)
                {
                    double ry = (py + 0.5 - camera.CentreY + lifts[level]) / camera.Squash;
                    int x = (int)Math.Floor(rx * camera.Cos + ry * camera.Sin + model.Width / 2.0);
                    int z = (int)Math.Floor(-rx * camera.Sin + ry * camera.Cos + model.Depth / 2.0);
                    uint color = model.Get(x, level / model.Thickness, z);
                    if (color == 0) continue;
                    bool covered = level + 1 < model.Height && model.Get(x, (level + 1) / model.Thickness, z) != 0;
                    image.Pixels[py * size + px] = covered && camera.Spacing > 0 ? Darken(color, keep) : color;
                    break;
                }
            }
        });
        return image;
    }

    /// <summary>
    /// Where a point of the model lands in the image <see cref="Render"/> makes for the same yaw and pitch. The point is in
    /// the model's cell coordinates: voxel (x, y, z) covers x to x+1, y to y+1 and z to z+1, with y in voxels (slices times
    /// thickness). The result is continuous image coordinates: pixel (px, py) covers px to px+1 and py to py+1.
    /// </summary>
    public static (double X, double Y) Project(VoxelModel model, Vector3 point, double yawDegrees, double pitchDegrees = DefaultPitch)
    {
        var camera = Camera.For(model, yawDegrees, pitchDegrees);
        double u = point.X - model.Width / 2.0, v = point.Z - model.Depth / 2.0;
        double rx = u * camera.Cos - v * camera.Sin;
        double ry = u * camera.Sin + v * camera.Cos;
        // Unrounded, so this is exact to the sub-pixel; Render rounds each level's lift to whole pixels.
        double lift = (point.Y - model.Height / 2.0) * camera.Spacing;
        return (rx + camera.CentreX, ry * camera.Squash - lift + camera.CentreY);
    }

    /// <summary>The camera of one view: the rotation, squash and centre that both <see cref="Render"/> and <see cref="Project"/> use.</summary>
    private readonly record struct Camera(int Size, double Cos, double Sin, double Squash, double Spacing, double CentreX, double CentreY)
    {
        public static Camera For(VoxelModel model, double yawDegrees, double pitchDegrees)
        {
            double yaw = yawDegrees * Math.PI / 180;
            double pitch = Math.Clamp(pitchDegrees, MinPitch, MaxPitch) * Math.PI / 180;
            int size = ImageSize(model);
            // Put the centre on a pixel boundary or middle so an unrotated model lines up with whole pixels.
            return new Camera(
                size,
                Snap(Math.Cos(yaw)), Snap(Math.Sin(yaw)),
                Math.Sin(pitch), Snap(Math.Cos(pitch)),
                (size - model.Width) / 2 + model.Width / 2.0,
                (size - model.Depth) / 2 + model.Depth / 2.0);
        }
    }

    /// <summary>Removes the rounding noise of right angles, which would otherwise shift pixel edges.</summary>
    private static double Snap(double value) => Math.Abs(value) < 1e-9 ? 0 : value;

    private static uint Darken(uint color, double keep)
    {
        uint Channel(int shift) => (uint)Math.Round(((color >> shift) & 0xFF) * keep);
        return (color & 0xFF000000) | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }
}
