using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace PixelArtStudio.Core.IO;

/// <summary>Windows icon files holding several sizes, each entry stored as a 32-bit PNG.</summary>
public static class IcoExporter
{
    public const int MaxSize = 256;

    public static readonly int[] DefaultSizes = [16, 24, 32, 48, 64, 256];

    /// <summary>Writes an ICO with one entry per image, in the given order. Images must be 1 to 256 px per side.</summary>
    public static void Write(Stream stream, IReadOnlyList<PixelBuffer> images)
    {
        if (images.Count == 0 || images.Count > ushort.MaxValue) throw new ArgumentException("An icon needs 1 or more images.", nameof(images));
        var pngs = images.Select(image =>
        {
            if (image.Width > MaxSize || image.Height > MaxSize)
                throw new ArgumentException($"Icon images can be at most {MaxSize} px per side (got {image.Width}x{image.Height}).", nameof(images));
            using var buffer = new MemoryStream();
            ImageExporter.WritePng(image, buffer);
            return buffer.ToArray();
        }).ToList();

        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write((ushort)0);              // reserved
        writer.Write((ushort)1);              // type: icon
        writer.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        for (int i = 0; i < images.Count; i++)
        {
            writer.Write((byte)(images[i].Width >= MaxSize ? 0 : images[i].Width));    // 0 means 256
            writer.Write((byte)(images[i].Height >= MaxSize ? 0 : images[i].Height));
            writer.Write((byte)0);            // no colour table
            writer.Write((byte)0);            // reserved
            writer.Write((ushort)1);          // planes
            writer.Write((ushort)32);         // bits per pixel
            writer.Write(pngs[i].Length);
            writer.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var png in pngs) writer.Write(png);
    }

    /// <summary>
    /// The square images for an icon: each size is the flattened <paramref name="frame"/> scaled to fit, unless
    /// <paramref name="ownFrames"/> names a frame for that size, whose top-left size x size pixels are used as drawn.
    /// A non-square canvas is centred on a transparent square first.
    /// </summary>
    public static List<PixelBuffer> BuildImages(SpriteDocument doc, int frame, IReadOnlyList<int> sizes, IReadOnlyDictionary<int, int>? ownFrames)
    {
        var square = Square(Compositor.Flatten(doc, frame, includeReference: false));
        var images = new List<PixelBuffer>();
        foreach (int size in sizes.Distinct())
        {
            if (size < 1 || size > MaxSize) throw new ArgumentException($"Icon sizes must be 1 to {MaxSize} (got {size}).", nameof(sizes));
            if (ownFrames != null && ownFrames.TryGetValue(size, out int own))
            {
                if ((uint)own >= (uint)doc.Frames.Count) throw new ArgumentException($"Frame {own} for the {size} px icon does not exist.", nameof(ownFrames));
                images.Add(Selection.Extract(Compositor.Flatten(doc, own, includeReference: false), new RectI(0, 0, size, size)));
            }
            else
            {
                images.Add(Resize(square, size));
            }
        }
        return images;
    }

    private static PixelBuffer Square(PixelBuffer image)
    {
        if (image.Width == image.Height) return image;
        int side = Math.Max(image.Width, image.Height);
        var square = new PixelBuffer(side, side);
        Selection.Paste(square, image, (side - image.Width) / 2, (side - image.Height) / 2, skipTransparent: false);
        return square;
    }

    /// <summary>Nearest-neighbour for whole-number ratios (keeps pixels crisp); otherwise ImageSharp, box-filtered when shrinking.</summary>
    private static PixelBuffer Resize(PixelBuffer square, int size)
    {
        int side = square.Width;
        if (size == side) return square.Clone();
        if (size % side == 0) return Compositor.Scale(square, size / side);
        if (side % size == 0)
        {
            int factor = side / size;
            var small = new PixelBuffer(size, size);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                small.Pixels[y * size + x] = square.Pixels[y * factor * side + x * factor];
            return small;
        }

        using var image = ImageConvert.ToImage(square);
        image.Mutate(c => c.Resize(size, size, size < side ? KnownResamplers.Box : KnownResamplers.NearestNeighbor));
        return ImageConvert.FromFrame(image.Frames.RootFrame);
    }
}
