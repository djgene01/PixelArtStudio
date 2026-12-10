using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

[McpServerToolType]
public sealed class ViewTools(IStudioSession session)
{
    public const int MaxScale = 16;
    public const int TargetFrameSize = 512;
    public const int TargetSheetSize = 1024;
    public const int MaxImageSize = 2048;
    public const int DefaultSheetColumns = 8;

    [McpServerTool(Name = "view_frame", ReadOnly = true)]
    [Description("Returns a PNG of one frame (all visible layers, or one layer) scaled up with nearest-neighbour so you can check your work. " +
                 "For big sprites pass a region (x, y, width, height) to see detail; a preview over 1024 px or 700 KB is shrunk to fit. " +
                 "overlay slots shows which pixels belong to colour cycles (the pixels stay put, only their colours rotate) and counts them per slot.")]
    public async Task<IEnumerable<ContentBlock>> ViewFrame(
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index to view one layer alone. Default: all visible layers.")] int? layer = null,
        [Description("Integer upscale 1-16. Default: about 512 px on the long side.")] int? scale = null,
        [Description("Colour drawn behind transparent pixels, e.g. #FFFFFF; transparent keeps the alpha channel. Default: a grey checkerboard.")] string? background = null,
        [Description("Show colour cycling as it looks this many milliseconds into playback. Default: the stored colours.")] int? cycle_time_ms = null,
        [Description("Region left column. Default 0.")] int? x = null,
        [Description("Region top row. Default 0.")] int? y = null,
        [Description("Region width. Default: to the right edge.")] int? width = null,
        [Description("Region height. Default: to the bottom edge.")] int? height = null,
        [Description("none (default), slots (cycle pixels marked purple, the rest dimmed) or slot_hues (one hue per slot).")] string overlay = "none",
        [Description("With an overlay, mark only this cycle (index). Default: every cycle.")] int? cycle = null,
        [Description("Append a row of each cycle's slot colours as rotated at cycle_time_ms (0 when not given).")] bool swatch_strip = false,
        [Description("Also write the full preview PNG to this absolute .png path (its folder is created). Use it if the image does not show.")] string? save_to = null)
    {
        var backdrop = Backdrop(background);
        CheckSavePath(save_to);
        if (scale is < 1 or > MaxScale) throw new McpException($"scale must be 1 to {MaxScale} (got {scale}).");
        if (cycle_time_ms is < 0) throw new McpException($"cycle_time_ms must be 0 or more (got {cycle_time_ms}).");
        bool hasRegion = x != null || y != null || width != null || height != null;
        bool? perSlotHue = overlay.ToLowerInvariant() switch
        {
            "none" => null,
            "slots" => false,
            "slot_hues" => true,
            _ => throw new McpException($"overlay must be none, slots or slot_hues (got '{overlay}')."),
        };

        var (pixels, label, region, strip) = await session.RunAsync(e =>
        {
            var doc = e.Document;
            int f = Frame(e, frame);
            if (cycle is { } ci && (ci < 0 || ci >= doc.Cycles.Count))
                throw new McpException($"cycle {ci} does not exist (the document has {doc.Cycles.Count} cycle(s)).");
            var lookup = perSlotHue != null ? ColorCycleMap.BuildSlotLookup(doc.Palette, doc.Cycles) : null;
            var map = lookup != null ? null : cycle_time_ms is { } t ? ColorCycleMap.Build(doc.Palette, doc.Cycles, t) : null;
            var rect = new RectI(0, 0, doc.Width, doc.Height);
            if (hasRegion)
            {
                int rx = x ?? 0, ry = y ?? 0;
                if (rx < 0 || ry < 0 || rx >= doc.Width || ry >= doc.Height)
                    throw new McpException($"({rx}, {ry}) is outside the {doc.Width}x{doc.Height} canvas.");
                int rw = Math.Min(width ?? doc.Width - rx, doc.Width - rx), rh = Math.Min(height ?? doc.Height - ry, doc.Height - ry);
                if (rw < 1 || rh < 1) throw new McpException("width and height must be at least 1.");
                rect = new RectI(rx, ry, rw, rh);
            }

            string what;
            PixelBuffer result;
            if (layer is { } requested)
            {
                int l = Layer(e, requested);
                what = $"Frame {f}, {LayerLabel(e, l)}";
                result = Selection.Extract(doc.GetCel(f, l), rect);
                if (map?.ForLayer(l) is { } layerMap)
                    for (int i = 0; i < result.Pixels.Length; i++)
                        result.Pixels[i] = layerMap.MapAt(result.Pixels[i], rect.X + i % result.Width, rect.Y + i / result.Width);
            }
            else
            {
                what = $"Frame {f} of {doc.Frames.Count}, all visible layers";
                result = !hasRegion && Math.Max(doc.Width, doc.Height) > MaxImageSize
                    ? Compositor.FlattenScaled(doc, f, MaxImageSize, map, includeReference: false)
                    : Compositor.FlattenRegion(doc, f, rect, map, includeReference: false);
            }
            if (lookup != null)
            {
                what += $", {(perSlotHue == true ? "slot hues" : "cycle slots")} overlay" + SlotCountText(doc, lookup.Count(result.Pixels), cycle);
                Compositor.ApplySlotOverlay(result.Pixels, lookup, cycle ?? -1, perSlotHue == true);
            }
            else if (cycle_time_ms is { } ms) what += $", colour cycling at {ms} ms";
            var swatches = swatch_strip ? SwatchRows(doc, cycle_time_ms ?? 0) : null;
            return (result, what, rect, swatches);
        });

        int shrink = 1;
        if (Math.Max(pixels.Width, pixels.Height) > MaxImageSize)
        {
            shrink = (Math.Max(pixels.Width, pixels.Height) + MaxImageSize - 1) / MaxImageSize;
            pixels = Shrink(pixels, shrink);
        }
        else if (pixels.Width < region.Width || pixels.Height < region.Height)
        {
            shrink = (Math.Max(region.Width, region.Height) + MaxImageSize - 1) / MaxImageSize;
        }

        int longSide = Math.Max(pixels.Width, pixels.Height);
        int factor = shrink > 1 ? 1 : ChooseScale(scale, longSide, TargetFrameSize);
        var image = await Task.Run(() =>
        {
            var scaled = Compositor.Scale(backdrop(pixels), factor);
            return strip is { Count: > 0 } ? AppendStrip(scaled, strip) : scaled;
        });
        string where = hasRegion ? $" region ({region.X}, {region.Y}) {region.Width}x{region.Height} px" : $" {region.Width}x{region.Height} px";
        string shown = shrink > 1
            ? $"shrunk to 1/{shrink} ({pixels.Width}x{pixels.Height}) to fit {MaxImageSize} px; pass x, y, width and height to see detail"
            : $"shown at {factor}x";
        if (strip is { Count: > 0 }) shown += $"; swatch strip below (one row per cycle, at {cycle_time_ms ?? 0} ms)";
        return PreviewBlocks(image, $"{label}:{where} {shown}", save_to);
    }

    [McpServerTool(Name = "view_animation", ReadOnly = true)]
    [Description("Returns every frame side by side in one PNG (left to right, then top to bottom), plus the frame durations, so you can check an animation.")]
    public async Task<IEnumerable<ContentBlock>> ViewAnimation(
        [Description("Frames per row. Default: up to 8.")] int? columns = null,
        [Description("Integer upscale 1-16. Default: about 1024 px on the long side (never over 2048).")] int? scale = null,
        [Description("Colour drawn behind transparent pixels, e.g. #FFFFFF; transparent keeps the alpha channel. Default: a grey checkerboard.")] string? background = null,
        [Description("Also write the full preview PNG to this absolute .png path (its folder is created).")] string? save_to = null)
    {
        if (columns is < 1) throw new McpException($"columns must be at least 1 (got {columns}).");
        var backdrop = Backdrop(background);
        CheckSavePath(save_to);
        var (frames, durations) = await session.RunAsync(e =>
        {
            var doc = e.Document;
            var flat = Enumerable.Range(0, doc.Frames.Count).Select(f => Compositor.Flatten(doc, f, includeReference: false)).ToList();
            return (flat, doc.Frames.Select(f => f.DurationMs).ToList());
        });

        int cols = Math.Min(columns ?? DefaultSheetColumns, frames.Count);
        int rows = (frames.Count + cols - 1) / cols;
        int sheetW = frames[0].Width * cols, sheetH = frames[0].Height * rows;
        int longSide = Math.Max(sheetW, sheetH);
        if (longSide > MaxImageSize)
            throw new McpException($"The sheet would be {sheetW}x{sheetH} px even at 1x (limit {MaxImageSize}). " +
                                   "Use fewer columns, or view_frame for single frames.");
        int factor = ChooseScale(scale, longSide, TargetSheetSize);

        var sheet = await Task.Run(() =>
        {
            var tiles = frames.Select(p => Compositor.Scale(backdrop(p), factor)).ToList();
            return SpriteSheet.Build(tiles, cols, out _);
        });
        string timing = string.Join(", ", durations.Select((d, i) => $"{i}: {d} ms"));
        return PreviewBlocks(sheet,
            $"{frames.Count} frame(s) of {frames[0].Width}x{frames[0].Height} px, {cols} per row, shown at {factor}x. " +
            $"Durations: {timing}. Total {durations.Sum()} ms.",
            save_to);
    }

    public const int SwatchSize = 16;

    /// <summary>The per-slot pixel counts as text, for every cycle or only <paramref name="only"/>.</summary>
    private static string SlotCountText(SpriteDocument doc, int[][] counts, int? only)
    {
        var parts = new List<string>();
        for (int i = 0; i < counts.Length; i++)
        {
            if (only is { } o && o != i) continue;
            var c = doc.Cycles[i];
            parts.Add(counts[i].Length == 0
                ? $"cycle {i} '{c.Name}': not active"
                : $"cycle {i} '{c.Name}': {counts[i].Sum()} px (slots {string.Join(", ", counts[i].Select((n, k) => $"{c.First + k}: {n}"))})");
        }
        return parts.Count == 0 ? " (no cycles)" : " (" + string.Join("; ", parts) + ")";
    }

    /// <summary>For each active cycle, its slot colours as shown at <paramref name="timeMs"/>.</summary>
    private static List<uint[]> SwatchRows(SpriteDocument doc, int timeMs)
    {
        var map = ColorCycleMap.Build(doc.Palette, doc.Cycles, timeMs);
        var lookup = ColorCycleMap.BuildSlotLookup(doc.Palette, doc.Cycles);
        var rows = new List<uint[]>();
        for (int i = 0; i < doc.Cycles.Count; i++)
        {
            var c = doc.Cycles[i];
            if (lookup.LengthOf(i) == 0) continue;
            rows.Add(Enumerable.Range(c.First, c.Length).Select(s => map?.Map(doc.Palette.Colors[s]) ?? doc.Palette.Colors[s]).ToArray());
        }
        return rows;
    }

    /// <summary>The image with a row of <see cref="SwatchSize"/> px swatches per cycle appended below.</summary>
    private static PixelBuffer AppendStrip(PixelBuffer image, List<uint[]> rows)
    {
        int width = Math.Min(MaxImageSize, Math.Max(image.Width, rows.Max(r => r.Length) * SwatchSize));
        var result = new PixelBuffer(width, image.Height + rows.Count * SwatchSize);
        for (int y = 0; y < image.Height; y++)
            Array.Copy(image.Pixels, y * image.Width, result.Pixels, y * width, image.Width);
        for (int r = 0; r < rows.Count; r++)
        for (int y = 0; y < SwatchSize; y++)
        for (int x = 0; x < width; x++)
        {
            int k = x / SwatchSize;
            bool edge = x % SwatchSize == SwatchSize - 1 || y == SwatchSize - 1;
            if (k < rows[r].Length)
                result.Pixels[(image.Height + r * SwatchSize + y) * width + x] = edge ? 0xFF000000 : rows[r][k] | 0xFF000000;
        }
        return result;
    }

    /// <summary>Nearest-neighbour shrink by a whole factor.</summary>
    private static PixelBuffer Shrink(PixelBuffer source, int factor)
    {
        int w = (source.Width + factor - 1) / factor, h = (source.Height + factor - 1) / factor;
        var result = new PixelBuffer(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            result.Pixels[y * w + x] = source.Pixels[y * factor * source.Width + x * factor];
        return result;
    }

    /// <summary>The requested scale, or one that brings the long side near <paramref name="target"/>; never above <see cref="MaxImageSize"/>.</summary>
    private static int ChooseScale(int? requested, int longSide, int target)
    {
        if (requested is < 1 or > MaxScale) throw new McpException($"scale must be 1 to {MaxScale} (got {requested}).");
        int factor = requested ?? Math.Clamp(target / longSide, 1, MaxScale);
        return Math.Max(1, Math.Min(factor, MaxImageSize / longSide));
    }
}
