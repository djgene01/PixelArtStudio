using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

/// <summary>Text, gradients, outlines and shadows: the effects that otherwise need hand-written code.</summary>
[McpServerToolType]
public sealed class ArtTools(IStudioSession session)
{
    public const int MaxTextLength = 2000;
    public const int MaxGradientColors = 256;

    [McpServerTool(Name = "draw_text")]
    [Description("Writes text in a built-in pixel font (small 3x5, regular 5x7, bold 9x11) with optional scale, outline and drop shadow, " +
                 "as one undo step. (x, y) is the top-left of the text box including outline and shadow. Use \\n for new lines. " +
                 "Returns the size of the text box. Lower-case letters fall back to capitals in the small and bold fonts.")]
    public Task<string> DrawText(
        [Description("The text.")] string text,
        [Description("Left column of the text box.")] int x,
        [Description("Top row of the text box.")] int y,
        [Description("Text colour.")] string color,
        [Description("small, regular or bold. Default regular.")] string font = "regular",
        [Description("Whole-number scale 1-16. Default 1.")] int scale = 1,
        [Description("Empty font pixels between characters, 0-16. Default 1.")] int spacing = 1,
        [Description("Colour of a 1-pixel outline around the letters. Default none.")] string? outline = null,
        [Description("Colour of a drop shadow. Default none.")] string? shadow = null,
        [Description("Shadow offset right in pixels. Default 1.")] int shadow_dx = 1,
        [Description("Shadow offset down in pixels. Default 1.")] int shadow_dy = 1,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null)
    {
        if (string.IsNullOrEmpty(text)) throw new McpException("text must not be empty.");
        if (text.Length > MaxTextLength) throw new McpException($"text can be at most {MaxTextLength} characters.");
        var pixelFont = PixelFont.Find(font) ?? throw new McpException($"font '{font}' is not valid; use small, regular or bold.");
        if (scale < 1 || scale > TextRenderer.MaxScale) throw new McpException($"scale must be 1 to {TextRenderer.MaxScale} (got {scale}).");
        if (spacing < 0 || spacing > 16) throw new McpException($"spacing must be 0 to 16 (got {spacing}).");
        if (Math.Abs(shadow_dx) > TextRenderer.MaxShadowOffset || Math.Abs(shadow_dy) > TextRenderer.MaxShadowOffset)
            throw new McpException($"shadow_dx and shadow_dy must be -{TextRenderer.MaxShadowOffset} to {TextRenderer.MaxShadowOffset}.");
        var style = new TextStyle(Color(color), scale, spacing, outline == null ? null : Color(outline, "outline"),
            shadow == null ? null : Color(shadow, "shadow"), shadow_dx, shadow_dy);
        PixelBuffer pixels;
        try
        {
            pixels = TextRenderer.Render(text.Replace("\\n", "\n"), pixelFont, style);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }

        return session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            e.EditCel("Text", f, l, (cel, recorder) =>
            {
                recorder.Touch(new RectI(x, y, pixels.Width, pixels.Height));
                Selection.Paste(cel, pixels, x, y, skipTransparent: true);
            });
            return $"Wrote {pixelFont.Name} text at ({x}, {y}), {pixels.Width}x{pixels.Height} px, on frame {f}, {LayerLabel(e, l)}.";
        });
    }

    [McpServerTool(Name = "gradient_fill")]
    [Description("Paints a gradient from (x0, y0) towards (x1, y1) using only the given colours (never mixes), so it stays in the palette " +
                 "and works with colour cycling: with cycle (or palette_first/palette_last) the cycle's slots are painted in order, ready to animate. " +
                 "Shapes: linear (along the drag), radial (out from x0,y0; the drag length is the radius), distance (inward from the region's edge). " +
                 "repeat wraps past the end: radial + repeat over a cycle gives rings (auras, ripples). Dither: none, bayer or checker. " +
                 "Region: all, contiguous (same-colour area under x0,y0) or opaque (non-transparent pixels). One undo step.")]
    public Task<string> GradientFill(
        [Description("Start column.")] int x0,
        [Description("Start row.")] int y0,
        [Description("End column (equal to x0 with distance shape: use the deepest point).")] int x1,
        [Description("End row.")] int y1,
        [Description("Colours in order, e.g. [\"#000000\", \"#FFFFFF\"]. Or use cycle or palette_first/palette_last.")] string[]? colors = null,
        [Description("Colour cycle index: paint its palette slots in order.")] int? cycle = null,
        [Description("First palette slot of a ramp.")] int? palette_first = null,
        [Description("Last palette slot of a ramp (inclusive).")] int? palette_last = null,
        [Description("linear, radial or distance. Default linear.")] string shape = "linear",
        [Description("none, bayer or checker. Default bayer.")] string dither = "bayer",
        [Description("Wrap round after the last colour. Default false.")] bool repeat = false,
        [Description("all, contiguous or opaque. Default all.")] string region = "all",
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null)
    {
        int sources = (colors != null ? 1 : 0) + (cycle != null ? 1 : 0) + (palette_first != null || palette_last != null ? 1 : 0);
        if (sources != 1) throw new McpException("Pass exactly one of colors, cycle, or palette_first with palette_last.");
        if (colors is { Length: 0 or > MaxGradientColors }) throw new McpException($"colors must have 1 to {MaxGradientColors} entries.");
        var given = colors?.Select((c, i) => Color(c, $"colors[{i}]")).ToList();
        var gradientShape = ParseEnum(shape, "shape", GradientShape.Linear);
        if (gradientShape == GradientShape.Flow) throw new McpException("shape flow needs flow lines; use flow_fill.");
        var options = new GradientOptions(
            gradientShape,
            ParseEnum(dither, "dither", DitherKind.Bayer),
            repeat,
            ParseEnum(region, "region", GradientRegion.All));

        return session.RunAsync(e =>
        {
            var doc = e.Document;
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            string source;
            IReadOnlyList<uint> ramp;
            if (given != null)
            {
                ramp = given;
                source = $"{given.Count} colour(s)";
            }
            else if (cycle is { } c)
            {
                CheckIndex(c, doc.Cycles.Count, "cycle");
                var cc = doc.Cycles[c];
                ramp = doc.Palette.Range(cc.First, cc.Last);
                source = $"colour cycle {c} '{cc.Name}' (slots {cc.First}-{cc.Last})";
            }
            else
            {
                if (palette_first is not { } first || palette_last is not { } last) throw new McpException("Pass both palette_first and palette_last.");
                CheckIndex(first, doc.Palette.Colors.Count, "palette_first");
                CheckIndex(last, doc.Palette.Colors.Count, "palette_last");
                ramp = doc.Palette.Range(first, last);
                source = $"palette slots {Math.Min(first, last)}-{Math.Max(first, last)}";
            }

            RectI? painted = null;
            e.EditCel("Gradient", f, l, (cel, recorder) => painted = Gradient.Fill(cel, ramp, x0, y0, x1, y1, options, recorder));
            return painted is { } p
                ? $"Painted a {options.Shape.ToString().ToLowerInvariant()} gradient of {source} over ({p.X}, {p.Y}) {p.Width}x{p.Height} on frame {f}, {LayerLabel(e, l)}."
                : "Nothing was painted: the region is empty (check region and the start point).";
        });
    }

    [McpServerTool(Name = "flow_fill")]
    [Description("Gives colour-cycled water (or lava, energy...) a direction: paints a colour cycle's slots along drawn flow lines, so the " +
                 "cycle's forward rotation runs downstream along them, round bends too. strokes are polylines [x0, y0, x1, y1, ...] drawn " +
                 "from upstream to downstream (e.g. down a fall, then sideways along the river). band_length is the pixels of flow per trip " +
                 "through all the slots; speeds (one per stroke) make some guides faster, e.g. the fall faster than the river. jitter breaks " +
                 "up the bands. Paints only the region (default opaque pixels) inside the optional clip. Use a dither cycle (interpolation dither) " +
                 "for a smooth glide that stays in the palette. Check the guides first with view_flow_field. One undo step.")]
    public Task<string> FlowFill(
        [Description("Colour cycle index whose palette slots are painted.")] int cycle,
        [Description("Flow lines, each [x0, y0, x1, y1, ...] in canvas pixels, upstream first.")] int[][] strokes,
        [Description("Speed of each stroke, 0.05-20. Default 1 for all.")] double[]? speeds = null,
        [Description("Pixels of flow for one trip through all the slots, 1-4096. Default 12.")] double band_length = 12,
        [Description("Noise added to the bands, in slots, 0-8. Default 0.")] double jitter = 0,
        [Description("Seed of the jitter noise. Default 0.")] int seed = 0,
        [Description("Extra cost of spreading across the flow away from the guides, 0-32. Default 4.")] double anisotropy = 4,
        [Description("none, bayer or checker. Default bayer.")] string dither = "bayer",
        [Description("all, contiguous or opaque. Default opaque.")] string region = "opaque",
        [Description("Start pixel column for region contiguous. Default: the first stroke point.")] int? seed_x = null,
        [Description("Start pixel row for region contiguous.")] int? seed_y = null,
        [Description("Clip left column. Default: the whole cel.")] int? x = null,
        [Description("Clip top row.")] int? y = null,
        [Description("Clip width.")] int? w = null,
        [Description("Clip height.")] int? h = null,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null)
    {
        if (!double.IsFinite(band_length) || band_length < 1 || band_length > 4096) throw new McpException("band_length must be 1 to 4096.");
        if (!double.IsFinite(jitter) || jitter < 0 || jitter > 8) throw new McpException("jitter must be 0 to 8.");
        if (!double.IsFinite(anisotropy) || anisotropy < 0 || anisotropy > 32) throw new McpException("anisotropy must be 0 to 32.");
        var field = BuildField(strokes, speeds, band_length, jitter, seed, anisotropy);
        var ditherKind = ParseEnum(dither, "dither", DitherKind.Bayer);
        var gradientRegion = ParseEnum(region, "region", GradientRegion.Opaque);
        var start = field.GuidePoints(0)[0];

        return session.RunAsync(e =>
        {
            var doc = e.Document;
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            CheckIndex(cycle, doc.Cycles.Count, "cycle");
            var cc = doc.Cycles[cycle];
            if (cc.First < 0 || cc.Last >= doc.Palette.Colors.Count || cc.Length < 2)
                throw new McpException($"Colour cycle {cycle} '{cc.Name}' does not cover two or more palette slots.");
            var clip = Region(doc, x, y, w, h) ?? new RectI(0, 0, doc.Width, doc.Height);
            if ((long)clip.Width * clip.Height > FlowField.MaxPixels)
                throw new McpException($"A flow fill covers at most {FlowField.MaxPixels} pixels; pass a smaller x, y, w, h clip.");
            int px = seed_x ?? (int)Math.Round(start.X), py = seed_y ?? (int)Math.Round(start.Y);
            if (gradientRegion == GradientRegion.Contiguous && !clip.Contains(px, py))
                throw new McpException($"The contiguous start ({px}, {py}) is outside the canvas or clip; pass seed_x and seed_y.");
            var ramp = doc.Palette.Range(cc.First, cc.Last);
            var options = new GradientOptions(GradientShape.Flow, ditherKind, true, gradientRegion, clip, field);

            RectI? painted = null;
            int count = 0;
            e.EditCel("Flow fill", f, l, (cel, recorder) =>
            {
                painted = Gradient.Fill(cel, ramp, px, py, px, py, options, recorder, out count);
            });
            return painted is { } p
                ? $"Flow-filled colour cycle {cycle} '{cc.Name}' (slots {cc.First}-{cc.Last}) along {strokes.Length} stroke(s) over ({p.X}, {p.Y}) {p.Width}x{p.Height}, " +
                  $"{count} pixel(s), on frame {f}, {LayerLabel(e, l)}. Forward rotation runs downstream (reverse flips it); one trip through the slots is {band_length:0.##} px of flow."
                : "Nothing was painted: the region is empty (region opaque needs painted pixels; check region and the clip).";
        });
    }

    [McpServerTool(Name = "view_flow_field", ReadOnly = true)]
    [Description("Previews flow_fill guides without painting: returns a PNG of the frame dimmed, with the strokes in cyan and the flow " +
                 "direction as yellow arrows every few pixels. Pass the same strokes and speeds you plan to give flow_fill.")]
    public async Task<IEnumerable<ContentBlock>> ViewFlowField(
        [Description("Flow lines, each [x0, y0, x1, y1, ...] in canvas pixels, upstream first.")] int[][] strokes,
        [Description("Speed of each stroke, 0.05-20. Default 1 for all.")] double[]? speeds = null,
        [Description("Arrow spacing in canvas pixels, 2-64. Default 6.")] int spacing = 6,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Also write the full preview PNG to this absolute .png path (its folder is created).")] string? save_to = null)
    {
        if (spacing < 2 || spacing > 64) throw new McpException("spacing must be 2 to 64.");
        CheckSavePath(save_to);
        var field = BuildField(strokes, speeds, 12, 0, 0, 4);
        var (pixels, f) = await session.RunAsync(e =>
        {
            int fi = Frame(e, frame);
            var doc = e.Document;
            if (Math.Max(doc.Width, doc.Height) > FlowPreview.MaxCanvas)
                throw new McpException($"view_flow_field supports canvases up to {FlowPreview.MaxCanvas} px on the long side.");
            return (Compositor.FlattenRegion(doc, fi, new RectI(0, 0, doc.Width, doc.Height), includeReference: false), fi);
        });
        var image = await Task.Run(() => FlowPreview.Render(pixels, field, spacing));
        return PreviewBlocks(image,
            $"Flow field over frame {f} ({pixels.Width}x{pixels.Height}): {field.GuideCount} guide(s) in cyan, flow arrows every {spacing} px.",
            save_to);
    }

    private static FlowField BuildField(int[][]? strokes, double[]? speeds, double bandLength, double jitter, int seed, double anisotropy)
    {
        if (strokes is not { Length: > 0 }) throw new McpException("Pass at least one stroke [x0, y0, x1, y1, ...].");
        if (speeds != null && speeds.Length != strokes.Length) throw new McpException($"speeds must have one entry per stroke ({strokes.Length}).");
        var guides = new List<FlowGuide>();
        for (int i = 0; i < strokes.Length; i++)
        {
            var s = strokes[i];
            if (s == null || s.Length < 4 || s.Length % 2 != 0) throw new McpException($"strokes[{i}] must be [x0, y0, x1, y1, ...] with at least two points.");
            var points = new (double X, double Y)[s.Length / 2];
            for (int k = 0; k < points.Length; k++) points[k] = (s[2 * k], s[2 * k + 1]);
            guides.Add(new FlowGuide(points, speeds?[i] ?? 1));
        }
        try
        {
            return new FlowField(guides, bandLength, jitter, seed, anisotropy);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "outline")]
    [Description("Outlines the opaque pixels of a layer (or of a region of it) in a colour, as one undo step. Outer paints the transparent " +
                 "pixels around them; inner recolours their edge pixels. corners includes diagonal neighbours.")]
    public Task<string> Outline(
        [Description("Outline colour.")] string color,
        [Description("Recolour the edge pixels instead of painting around them. Default false.")] bool inner = false,
        [Description("Use 8 neighbours (rounder, thicker corners). Default false.")] bool corners = false,
        [Description("Region left column. Default: the whole cel.")] int? x = null,
        [Description("Region top row.")] int? y = null,
        [Description("Region width.")] int? width = null,
        [Description("Region height.")] int? height = null,
        [Description("Apply to this layer in every frame (one undo step).")] bool all_frames = false,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null)
    {
        uint c = Color(color);
        return ApplyEffect(inner ? "Inner outline" : "Outline", all_frames, frame, layer, x, y, width, height,
            (cel, region, recorder) => Effects.Outline(cel, c, inner, corners, region, recorder));
    }

    [McpServerTool(Name = "drop_shadow")]
    [Description("Adds a hard drop shadow of a layer's opaque pixels (or of a region of them), offset by (dx, dy), painted only where the layer is transparent. One undo step.")]
    public Task<string> DropShadow(
        [Description("Shadow colour, e.g. #000000 or #00000080.")] string color,
        [Description("Offset right in pixels. Default 1.")] int dx = 1,
        [Description("Offset down in pixels. Default 1.")] int dy = 1,
        [Description("Region left column. Default: the whole cel.")] int? x = null,
        [Description("Region top row.")] int? y = null,
        [Description("Region width.")] int? width = null,
        [Description("Region height.")] int? height = null,
        [Description("Apply to this layer in every frame (one undo step).")] bool all_frames = false,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index. Default: the active layer.")] int? layer = null)
    {
        uint c = Color(color);
        if (dx == 0 && dy == 0) throw new McpException("dx and dy cannot both be 0.");
        return ApplyEffect("Drop shadow", all_frames, frame, layer, x, y, width, height,
            (cel, region, recorder) => Effects.DropShadow(cel, c, dx, dy, region, recorder));
    }

    [McpServerTool(Name = "pixelate_image")]
    [Description("Turns a picture file into pixel art on a cel: shrinks it to fit the box (keeping its proportions) by averaging, " +
                 "optionally cuts out a plain background, and limits it to a small palette. Use it to start from a reference image " +
                 "instead of drawing a complex subject from memory, then refine the result with draw and view_frame. " +
                 "fit: contain (default) keeps the proportions inside the box; cover keeps the proportions and fills the box, cropping " +
                 "the overflow; stretch gives the exact box size; none keeps one source pixel per canvas pixel. anchor (default center) " +
                 "sets where the result sits in the canvas and which part is kept when cropping. x and y place the top-left corner " +
                 "directly (the overflow past the canvas is cut). upscale false leaves a smaller picture at its size. " +
                 "Transparent pixels (a removed background) leave the cel unchanged. " +
                 "With set_palette it also replaces the palette (a second undo step), sorted dark to light.")]
    public async Task<string> PixelateImage(
        [Description("Absolute path of a PNG, BMP, GIF or WebP image (the first frame is used).")] string path,
        [Description("Largest width of the result in pixels. Default and limit: the canvas width.")] int? width = null,
        [Description("Largest height of the result in pixels. Default and limit: the canvas height.")] int? height = null,
        [Description("Number of colours to reduce to, 1-256. Default 16. Ignored with use_current_palette.")] int max_colors = 16,
        [Description("Match the current palette instead of building a new one. Default false.")] bool use_current_palette = false,
        [Description("Bayer dither 0 (none), 25, 50 or 75 while matching colours. Default 0: flat bands look cleaner.")] int dither = 0,
        [Description("Make the plain background transparent: the colour that fills the picture's edge, wherever it touches the edge. Default false.")] bool remove_background = false,
        [Description("How far a pixel's colour may differ from the background colour (0-255 per channel) and still be removed. Default 40.")] int background_tolerance = 40,
        [Description("Replace the palette with the result's colours. Default true; ignored with use_current_palette. Refused when colour cycles exist.")] bool set_palette = true,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index (0 is the bottom). Default: the active layer.")] int? layer = null,
        [Description("How the picture fits the box: contain (default), cover, stretch or none. See the tool description.")] string fit = "contain",
        [Description("Where the result sits and which part is kept when cropping: top_left, top, top_right, left, center (default), " +
                     "right, bottom_left, bottom or bottom_right.")] string anchor = "center",
        [Description("Canvas column of the result's top-left pixel. Default: from anchor. May be negative or past the edge (cut off).")] int? x = null,
        [Description("Canvas row of the result's top-left pixel. Default: from anchor. May be negative or past the edge (cut off).")] int? y = null,
        [Description("false: a picture smaller than the box keeps its size instead of being enlarged. Default true.")] bool upscale = true)
    {
        CheckAbsolute(path);
        if (!File.Exists(path)) throw new McpException($"File not found: {path}");
        if (max_colors < 1 || max_colors > Pixelate.MaxColors) throw new McpException($"max_colors must be 1 to {Pixelate.MaxColors}.");
        if (dither is not (0 or 25 or 50 or 75)) throw new McpException($"dither must be 0, 25, 50 or 75 (got {dither}).");
        if (background_tolerance is < 0 or > 255) throw new McpException("background_tolerance must be 0 to 255.");
        if (width is < 1 || height is < 1) throw new McpException("width and height must be at least 1.");
        if (!ImageFit.TryParseFit(fit, out var fitMode))
            throw new McpException($"fit must be one of: {ImageFit.FitNames} (got '{fit}').");
        if (!ImageFit.TryParseAnchor(anchor, out var anchorPosition))
            throw new McpException($"anchor must be one of: {ImageFit.AnchorNames} (got '{anchor}').");

        PixelBuffer source;
        try
        {
            source = await Task.Run(() => ImageImporter.LoadPixels(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new McpException($"Could not load {path}: {ex.Message}", ex);
        }

        var (f, l, canvasWidth, canvasHeight, current) = await session.RunAsync(e =>
        {
            int fi = Frame(e, frame), li = Layer(e, layer);
            RefuseLocked(e, li);
            if (set_palette && !use_current_palette && e.Document.Cycles.Count > 0)
                throw new McpException("The sprite has colour cycles, which refer to palette slots. Use use_current_palette or set_palette=false.");
            return (fi, li, e.Document.Width, e.Document.Height, e.Document.Palette.Colors.Select(c => c | 0xFF000000).ToList());
        });
        if (use_current_palette && current.Count == 0) throw new McpException("The palette is empty.");

        var plan = ImageFit.Compute(source.Width, source.Height, width, height, canvasWidth, canvasHeight, fitMode, anchorPosition, x, y, upscale);
        if (plan.Crop.Width == 0 || plan.Crop.Height == 0)
            throw new McpException($"The picture would land entirely outside the {canvasWidth}x{canvasHeight} canvas. Check x and y.");

        int removed = 0;
        var (result, palette) = await Task.Run(() =>
        {
            var shrunk = plan.ShrinkWidth == source.Width && plan.ShrinkHeight == source.Height
                ? source : Pixelate.Shrink(source, plan.ShrinkWidth, plan.ShrinkHeight);
            if (remove_background) removed = Pixelate.RemoveBackground(shrunk, background_tolerance);
            var image = ImageFit.Crop(shrunk, plan.Crop);
            var colors = use_current_palette ? current : Pixelate.BuildPalette(image, max_colors);
            if (colors.Count == 0) throw new McpException("The picture has no visible pixels.");
            return (image, Pixelate.Remap(image, colors, dither));
        });

        int w = result.Width, h = result.Height, x0 = plan.CanvasX, y0 = plan.CanvasY;
        return await session.RunAsync(e =>
        {
            RefuseLocked(e, l);
            int painted = 0;
            e.EditCel("Pixelate image", f, l, (cel, recorder) =>
            {
                for (int cy = 0; cy < h; cy++)
                for (int cx = 0; cx < w; cx++)
                {
                    uint p = result.Pixels[cy * w + cx];
                    if (p >> 24 == 0) continue;
                    recorder.BeforeWrite(x0 + cx, y0 + cy);
                    cel.Set(x0 + cx, y0 + cy, p);
                    painted++;
                }
            });
            bool paletteSet = set_palette && !use_current_palette;
            if (paletteSet)
            {
                var replacement = new Palette();
                replacement.Colors.AddRange(palette);
                e.EditMeta("Set palette", doc => doc.Palette = replacement);
            }
            return $"Pixelated {Path.GetFileName(path)} ({source.Width}x{source.Height}) to {w}x{h} at ({x0}, {y0}) on frame {f}, {LayerLabel(e, l)}: " +
                   $"{painted} pixel(s), {palette.Count} colour(s)" + (removed > 0 ? $", {removed} background pixel(s) removed" : "") +
                   (paletteSet ? ", palette replaced" : "") + ". Palette: " + string.Join(" ", palette.Select(c => $"#{c & 0xFFFFFF:X6}")) + ".";
        });
    }

    private Task<string> ApplyEffect(string name, bool allFrames, int? frame, int? layer, int? x, int? y, int? width, int? height,
        Func<PixelBuffer, RectI?, StrokeRecorder?, RectI?> effect) =>
        session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            var region = Region(e.Document, x, y, width, height);
            if (allFrames)
            {
                int changed = 0;
                e.EditDocument(name, doc =>
                {
                    foreach (var cel in doc.Frames.Select(fr => fr.Cels[l]).Distinct(ReferenceEqualityComparer.Instance).Cast<PixelBuffer>())
                        if (effect(cel, region, null) != null) changed++;
                });
                return $"{name}: changed {changed} cel(s) of {LayerLabel(e, l)}.";
            }
            RectI? bounds = null;
            e.EditCel(name, f, l, (cel, recorder) => bounds = effect(cel, region, recorder));
            return bounds is { } b
                ? $"{name} on frame {f}, {LayerLabel(e, l)}: changed ({b.X}, {b.Y}) {b.Width}x{b.Height}."
                : $"{name}: nothing to change on frame {f}, {LayerLabel(e, l)} (no opaque pixels there).";
        });
}
