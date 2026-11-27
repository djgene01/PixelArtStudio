using System.Text.Json;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelArtStudio.Core.IO;

public enum ExportFormat
{
    Png,
    Bmp,
    PngSequence,
    SpriteSheet,
    Gif,
    Apng,
    WebP,

    /// <summary>Windows icon with several sizes (see <see cref="ExportOptions.IcoSizes"/>).</summary>
    Ico,
}

public sealed class ExportOptions
{
    public ExportFormat Format { get; set; } = ExportFormat.Png;

    /// <summary>Integer nearest-neighbour upscale, 1 to 16. Not used by ICO.</summary>
    public int Scale { get; set; } = 1;

    /// <summary>Frame used by the single-image formats (PNG, BMP, ICO).</summary>
    public int CurrentFrame { get; set; }

    /// <summary>First frame of the range for multi-frame formats.</summary>
    public int FirstFrame { get; set; }

    /// <summary>Last frame of the range (inclusive); -1 means the last frame of the document.</summary>
    public int LastFrame { get; set; } = -1;

    /// <summary>Export only this tag's frames (overrides the range). Null exports the range.</summary>
    public string? Tag { get; set; }

    /// <summary>
    /// Multi-frame formats: one output per tag. GIF, APNG, WebP and PNG sequences write <c>{name}_{tag}</c> files;
    /// sprite sheets put each tag on its own row. Untagged frames are skipped. Ignored when the sprite has no tags.
    /// </summary>
    public bool SplitByTags { get; set; }

    public bool Loop { get; set; } = true;

    /// <summary>Sprite sheet columns; 0 means a single row.</summary>
    public int SheetColumns { get; set; }

    /// <summary>Write a JSON file next to the sprite sheet with frame rectangles and durations.</summary>
    public bool WriteJson { get; set; }

    /// <summary>
    /// Multi-frame formats: render colour cycling into the output, adding an image each time a cycle steps,
    /// over one full loop (see <see cref="CycleTimeline"/>).
    /// </summary>
    public bool BakeCycles { get; set; }

    /// <summary>ICO: the sizes to include, 1 to 256 px.</summary>
    public List<int> IcoSizes { get; set; } = [.. IcoExporter.DefaultSizes];

    /// <summary>
    /// ICO: sizes drawn by hand in a frame of their own (size to frame index). That size is the top-left size x size
    /// pixels of the frame instead of a scaled copy of the current frame.
    /// </summary>
    public Dictionary<int, int> IcoOwnFrames { get; set; } = [];
}

public static class ImageExporter
{
    public const int MaxScale = 16;

    /// <summary>Most output pixels (images x width x height x scale²) a baked export may render.</summary>
    public const long MaxBakedPixels = 1L << 30;

    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Bmp => ".bmp",
        ExportFormat.Gif => ".gif",
        ExportFormat.WebP => ".webp",
        ExportFormat.Ico => ".ico",
        _ => ".png",
    };

    public static bool IsAnimated(ExportFormat format) => format is ExportFormat.Gif or ExportFormat.Apng or ExportFormat.WebP;

    /// <summary>Whether the format writes a range of frames (and so can bake cycles and split by tags).</summary>
    public static bool IsMultiFrame(ExportFormat format) => format is not (ExportFormat.Png or ExportFormat.Bmp or ExportFormat.Ico);

    /// <summary>Exports the document and returns the paths of all files written.</summary>
    public static IReadOnlyList<string> Export(SpriteDocument doc, string path, ExportOptions options) =>
        Export(doc, path, options, out _);

    /// <summary>Exports the document and returns the paths of all files written.</summary>
    /// <param name="truncated">Set when baked colour cycling was cut short (see <see cref="CycleTimeline"/>).</param>
    /// <exception cref="InvalidOperationException">The tag does not exist, or a baked export would be too big.</exception>
    public static IReadOnlyList<string> Export(SpriteDocument doc, string path, ExportOptions options, out bool truncated)
    {
        truncated = false;
        int scale = Math.Clamp(options.Scale, 1, MaxScale);
        int current = Math.Clamp(options.CurrentFrame, 0, doc.Frames.Count - 1);

        switch (options.Format)
        {
            case ExportFormat.Ico:
            {
                var images = IcoExporter.BuildImages(doc, current, options.IcoSizes, options.IcoOwnFrames);
                SafeFile.Write(path, stream => IcoExporter.Write(stream, images));
                return [path];
            }
            case ExportFormat.Png:
            case ExportFormat.Bmp:
            {
                using var image = ImageConvert.ToImage(Render(doc, new CycleSegment(current, 0, 0), bake: false, scale));
                SaveImage(image, path, EncoderFor(options.Format));
                return [path];
            }
        }

        if (!options.SplitByTags || doc.Tags.Count == 0)
        {
            var (first, last) = FrameRange(doc, options);
            return ExportRange(doc, path, options, first, last, scale, out truncated);
        }
        if (options.Format == ExportFormat.SpriteSheet) return ExportTaggedSheet(doc, path, options, scale, out truncated);

        var written = new List<string>();
        foreach (var tag in doc.Tags)
        {
            written.AddRange(ExportRange(doc, TagPath(path, tag.Name), options, tag.First, tag.Last, scale, out bool cut));
            truncated |= cut;
        }
        return written;
    }

    /// <summary><c>{dir}\{name}_{tag}{ext}</c>, with characters that cannot be in a file name replaced by '_'.</summary>
    public static string TagPath(string path, string tag)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new(tag.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return Path.Combine(Path.GetDirectoryName(path) ?? ".", $"{Path.GetFileNameWithoutExtension(path)}_{safe}{Path.GetExtension(path)}");
    }

    /// <summary>The frames a multi-frame export covers: the tag's when <see cref="ExportOptions.Tag"/> is set, else the range.</summary>
    public static (int First, int Last) FrameRange(SpriteDocument doc, ExportOptions options)
    {
        if (options.Tag != null)
        {
            var tag = doc.FindTag(options.Tag) ?? throw new InvalidOperationException($"The sprite has no tag named '{options.Tag}'.");
            return (tag.First, tag.Last);
        }
        int last = options.LastFrame < 0 ? doc.Frames.Count - 1 : Math.Min(options.LastFrame, doc.Frames.Count - 1);
        return (Math.Clamp(options.FirstFrame, 0, last), last);
    }

    private static IReadOnlyList<string> ExportRange(SpriteDocument doc, string path, ExportOptions options, int first, int last, int scale,
        out bool truncated)
    {
        var range = Segments(doc, options, first, last, scale, out bool bake, out truncated);
        switch (options.Format)
        {
            case ExportFormat.PngSequence:
            {
                string dir = Path.GetDirectoryName(path) ?? ".";
                string name = Path.GetFileNameWithoutExtension(path);
                var written = new List<string>();
                for (int i = 0; i < range.Count; i++)
                {
                    string file = Path.Combine(dir, $"{name}_{i + 1:D4}.png");
                    using var image = ImageConvert.ToImage(Render(doc, range[i], bake, scale));
                    SaveImage(image, file, PngEncoder);
                    written.Add(file);
                }
                return written;
            }

            case ExportFormat.SpriteSheet:
            {
                var frames = range.Select(s => Render(doc, s, bake, scale)).ToList();
                var sheet = SpriteSheet.Build(frames, options.SheetColumns, out var rects);
                using (var image = ImageConvert.ToImage(sheet))
                    SaveImage(image, path, PngEncoder);
                if (!options.WriteJson) return [path];

                string jsonPath = Path.ChangeExtension(path, ".json");
                WriteSheetJson(jsonPath, Path.GetFileName(path), sheet, rects, range.Select(s => s.DurationMs).ToList(), tags: null);
                return [path, jsonPath];
            }

            case ExportFormat.Gif:
            case ExportFormat.Apng:
            case ExportFormat.WebP:
            {
                var frames = range.Select(s => (Pixels: Render(doc, s, bake, scale), s.DurationMs)).ToList();
                // Sub-stepped cycles give segments that are not whole centiseconds, so GIF carries the rounding forward.
                bool carry = bake && doc.Cycles.Any(c => c.Enabled && c.Quanta > 1);
                using var image = BuildAnimation(frames, options.Format, options.Loop, carry);
                SaveImage(image, path, EncoderFor(options.Format));
                return [path];
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(options), options.Format, "Unknown export format.");
        }
    }

    /// <summary>A sprite sheet with one row per tag, and (optionally) JSON listing the frames and the tags.</summary>
    private static IReadOnlyList<string> ExportTaggedSheet(SpriteDocument doc, string path, ExportOptions options, int scale, out bool truncated)
    {
        truncated = false;
        var rows = new List<List<(PixelBuffer Pixels, int DurationMs)>>();
        foreach (var tag in doc.Tags)
        {
            var range = Segments(doc, options, tag.First, tag.Last, scale, out bool bake, out bool cut);
            truncated |= cut;
            rows.Add(range.Select(s => (Render(doc, s, bake, scale), s.DurationMs)).ToList());
        }

        int w = doc.Width * scale, h = doc.Height * scale;
        var sheet = new PixelBuffer(w * rows.Max(r => r.Count), h * rows.Count);
        var rects = new List<RectI>();
        var durations = new List<int>();
        var tags = new List<(string Name, int From, int To)>();
        for (int r = 0; r < rows.Count; r++)
        {
            tags.Add((doc.Tags[r].Name, rects.Count, rects.Count + rows[r].Count - 1));
            for (int c = 0; c < rows[r].Count; c++)
            {
                var rect = new RectI(c * w, r * h, w, h);
                Selection.Paste(sheet, rows[r][c].Pixels, rect.X, rect.Y, skipTransparent: false);
                rects.Add(rect);
                durations.Add(rows[r][c].DurationMs);
            }
        }
        using (var image = ImageConvert.ToImage(sheet))
            SaveImage(image, path, PngEncoder);
        if (!options.WriteJson) return [path];

        string jsonPath = Path.ChangeExtension(path, ".json");
        WriteSheetJson(jsonPath, Path.GetFileName(path), sheet, rects, durations, tags);
        return [path, jsonPath];
    }

    /// <summary>Each image of a multi-frame export: a frame, the cycling time it is rendered at, and its duration.</summary>
    private static List<CycleSegment> Segments(SpriteDocument doc, ExportOptions options, int first, int last, int scale, out bool bake, out bool truncated)
    {
        truncated = false;
        bake = options.BakeCycles && doc.Cycles.Any(c => c.Enabled);
        if (!bake)
            return Enumerable.Range(first, last - first + 1).Select(f => new CycleSegment(f, 0, doc.Frames[f].DurationMs)).ToList();

        var range = CycleTimeline.Build(doc, first, last, out truncated);
        long pixels = range.Count * (long)doc.Width * doc.Height * scale * scale;
        if (pixels > MaxBakedPixels)
            throw new InvalidOperationException(
                $"Baking colour cycling needs {range.Count} images of {doc.Width * scale}x{doc.Height * scale} px, which is too much to render. " +
                "Lower the scale, export fewer frames, or use slower or shorter cycles.");
        return range;
    }

    private static PixelBuffer Render(SpriteDocument doc, CycleSegment segment, bool bake, int scale)
    {
        var cycle = bake ? ColorCycleMap.Build(doc.Palette, doc.Cycles, segment.ElapsedMs) : null;
        return Compositor.Scale(Compositor.Flatten(doc, segment.Frame, cycle: cycle, includeReference: false), scale);
    }


    /// <summary>Encodes a buffer as a 32-bit PNG, e.g. for an in-memory preview.</summary>
    public static void WritePng(PixelBuffer buffer, Stream stream)
    {
        using var image = ImageConvert.ToImage(buffer);
        image.Save(stream, PngEncoder);
    }

    private static void SaveImage(Image image, string path, IImageEncoder encoder) =>
        SafeFile.Write(path, stream => image.Save(stream, encoder));

    private static readonly PngEncoder PngEncoder = new()
    {
        ColorType = PngColorType.RgbWithAlpha,
        BitDepth = PngBitDepth.Bit8,
        TransparentColorMode = PngTransparentColorMode.Preserve,
    };

    private static readonly BmpEncoder BmpEncoder = new()
    {
        BitsPerPixel = BmpBitsPerPixel.Pixel32,
        SupportTransparency = true,
    };

    private static readonly GifEncoder GifEncoder = new() { ColorTableMode = GifColorTableMode.Local };

    private static readonly WebpEncoder WebpEncoder = new() { FileFormat = WebpFileFormatType.Lossless };

    private static Image<Bgra32> BuildAnimation(IReadOnlyList<(PixelBuffer Pixels, int DurationMs)> frames, ExportFormat format, bool loop,
        bool carryGifDelay = false)
    {
        // GIF has 1-bit transparency: threshold alpha at 128.
        PixelBuffer Prepare(PixelBuffer p) => format == ExportFormat.Gif ? ThresholdAlpha(p) : p;

        // GIF delays are whole centiseconds. With carryGifDelay each frame ends at the rounded running total,
        // so the loop keeps its length instead of losing every frame's remainder.
        long elapsedMs = 0, writtenCs = 0;
        int Delay(int durationMs)
        {
            if (!carryGifDelay || format != ExportFormat.Gif) return durationMs;
            elapsedMs += durationMs;
            long cs = Math.Max(2, (elapsedMs + 5) / 10 - writtenCs);
            writtenCs += cs;
            return (int)(cs * 10);
        }

        var image = ImageConvert.ToImage(Prepare(frames[0].Pixels));
        try
        {
            SetFrameMetadata(image.Frames.RootFrame.Metadata, format, Delay(frames[0].DurationMs));
            for (int i = 1; i < frames.Count; i++)
            {
                using var next = ImageConvert.ToImage(Prepare(frames[i].Pixels));
                var added = image.Frames.AddFrame(next.Frames.RootFrame);
                SetFrameMetadata(added.Metadata, format, Delay(frames[i].DurationMs));
            }

            switch (format)
            {
                case ExportFormat.Gif:
                    image.Metadata.GetGifMetadata().RepeatCount = (ushort)(loop ? 0 : 1);
                    break;
                case ExportFormat.Apng:
                    var png = image.Metadata.GetPngMetadata();
                    png.RepeatCount = loop ? 0u : 1u;
                    png.ColorType = PngColorType.RgbWithAlpha;
                    png.BitDepth = PngBitDepth.Bit8;
                    png.AnimateRootFrame = true;
                    break;
                case ExportFormat.WebP:
                    var webp = image.Metadata.GetWebpMetadata();
                    webp.RepeatCount = (ushort)(loop ? 0 : 1);
                    webp.FileFormat = WebpFileFormatType.Lossless;
                    break;
            }
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static void SetFrameMetadata(ImageFrameMetadata metadata, ExportFormat format, int durationMs)
    {
        switch (format)
        {
            case ExportFormat.Gif:
                var gif = metadata.GetGifMetadata();
                gif.FrameDelay = Math.Max(2, durationMs / 10);
                gif.DisposalMethod = GifDisposalMethod.RestoreToBackground;
                break;
            case ExportFormat.Apng:
                var png = metadata.GetPngMetadata();
                png.FrameDelay = new Rational((uint)durationMs, 1000);
                png.DisposalMethod = PngDisposalMethod.DoNotDispose;
                png.BlendMethod = PngBlendMethod.Source;
                break;
            case ExportFormat.WebP:
                var webp = metadata.GetWebpMetadata();
                webp.FrameDelay = (uint)durationMs;
                webp.DisposalMethod = WebpDisposalMethod.DoNotDispose;
                webp.BlendMethod = WebpBlendMethod.Source;
                break;
        }
    }

    private static PixelBuffer ThresholdAlpha(PixelBuffer source)
    {
        var result = source.Clone();
        var px = result.Pixels;
        for (int i = 0; i < px.Length; i++)
            px[i] = px[i] >> 24 < 128 ? 0u : px[i] | 0xFF000000;
        return result;
    }

    private static void WriteSheetJson(string path, string imageName, PixelBuffer sheet, IReadOnlyList<RectI> rects, IReadOnlyList<int> durations,
        IReadOnlyList<(string Name, int From, int To)>? tags)
    {
        var data = new
        {
            image = imageName,
            size = new { w = sheet.Width, h = sheet.Height },
            frames = rects.Select((r, i) => new { index = i, x = r.X, y = r.Y, w = r.Width, h = r.Height, durationMs = durations[i] }),
            tags = tags?.Select(t => new { name = t.Name, from = t.From, to = t.To }),
        };
        var json = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(data, json));
    }

    private static IImageEncoder EncoderFor(ExportFormat format) => format switch
    {
        ExportFormat.Gif => GifEncoder,
        ExportFormat.WebP => WebpEncoder,
        ExportFormat.Bmp => BmpEncoder,
        _ => PngEncoder,
    };
}
