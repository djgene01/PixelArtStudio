using System.ComponentModel;
using System.Text;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

/// <summary>One drawing operation of the <c>draw</c> tool. Which fields are used depends on <see cref="Type"/>.</summary>
public sealed class DrawOp
{
    [JsonPropertyName("type")]
    [Description("pixels, line, rect, ellipse, fill or clear.")]
    public string Type { get; set; } = "";

    [JsonPropertyName("color")]
    [Description("#RRGGBB, #RRGGBBAA or transparent. Required for every type except clear.")]
    public string? Color { get; set; }

    [JsonPropertyName("points")]
    [Description("pixels: list of [x, y] pairs.")]
    public int[][]? Points { get; set; }

    [JsonPropertyName("x0")]
    [Description("line/rect/ellipse/clear: first corner or end point.")]
    public int? X0 { get; set; }

    [JsonPropertyName("y0")]
    public int? Y0 { get; set; }

    [JsonPropertyName("x1")]
    [Description("line/rect/ellipse/clear: second corner or end point (inclusive).")]
    public int? X1 { get; set; }

    [JsonPropertyName("y1")]
    public int? Y1 { get; set; }

    [JsonPropertyName("x")]
    [Description("fill: seed pixel.")]
    public int? X { get; set; }

    [JsonPropertyName("y")]
    public int? Y { get; set; }

    [JsonPropertyName("filled")]
    [Description("rect/ellipse: fill the shape instead of drawing its outline. Default false.")]
    public bool? Filled { get; set; }

    [JsonPropertyName("contiguous")]
    [Description("fill: only the connected region (true, default) or every pixel of the seed colour (false).")]
    public bool? Contiguous { get; set; }

    [JsonPropertyName("brush_size")]
    [Description("pixels/line/outlines: square brush size 1-64. Default 1.")]
    public int? BrushSize { get; set; }

    [JsonPropertyName("dither")]
    [Description("Paint only 25, 50 or 75 percent of the pixels in a 4x4 Bayer pattern, keeping what is under the gaps. Default: solid.")]
    public int? Dither { get; set; }
}

[McpServerToolType]
public sealed class DrawingTools(IStudioSession session)
{
    public const int MaxRegion = 128;

    /// <summary>Characters used for colours in <c>get_pixels</c>; '.' is reserved for transparent.</summary>
    private const string LegendChars =
        "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz!#$%&*+-/:;<=>?@^_~|()[]{},'`";

    [McpServerTool(Name = "draw")]
    [Description("Applies a batch of drawing operations to one cel (frame + layer) as a single undo step. " +
                 "Types: pixels {points, color}, line {x0,y0,x1,y1,color}, rect {x0,y0,x1,y1,color,filled}, " +
                 "ellipse {x0,y0,x1,y1,color,filled} (inscribed in the box), fill {x,y,color,contiguous}, " +
                 "clear {x0,y0,x1,y1} (or no coordinates to clear the whole cel). Ops run in order; pixels outside the canvas are ignored. " +
                 "Colours replace pixels (no blending); use transparent to erase. Any op can take dither 25/50/75 for a Bayer pattern. " +
                 "on_error skip (default): the valid ops are drawn as one undo step and each invalid op is reported by index and reason. " +
                 "on_error abort: nothing is drawn if any op is invalid, and the error lists every invalid op.")]
    public Task<string> Draw(
        [Description("Operations to apply, in order.")] DrawOp[] ops,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index (0 is the bottom). Default: the active layer.")] int? layer = null,
        [Description("skip (default): draw the valid ops and report the skipped ones. abort: draw nothing if any op is invalid.")] string on_error = "skip")
    {
        if (ops == null || ops.Length == 0) throw new McpException("ops must contain at least one operation.");
        bool skip = on_error?.Trim().ToLowerInvariant() switch
        {
            null or "" or "skip" => true,
            "abort" => false,
            _ => throw new McpException($"on_error must be 'skip' or 'abort' (got '{on_error}')."),
        };

        var valid = new List<(int Index, Action<PixelBuffer, StrokeRecorder> Apply)>();
        var skipped = new List<SkippedOp>();
        for (int i = 0; i < ops.Length; i++)
        {
            try
            {
                valid.Add((i, Compile(ops[i], i)));
            }
            catch (McpException ex)
            {
                skipped.Add(new SkippedOp(i, ops[i].Type, Reason(ex.Message, i)));
            }
        }
        if (!skip && skipped.Count > 0)
            throw new McpException($"Nothing drawn: {skipped.Count} of {ops.Length} op(s) are invalid. {Describe(skipped, int.MaxValue)}");
        if (valid.Count == 0)
            throw new McpException($"Nothing drawn: every op is invalid. {Describe(skipped, int.MaxValue)}");

        return session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            var failed = new List<SkippedOp>();
            bool changed = e.EditCel(ops.Length == 1 ? $"Draw {ops[0].Type}" : $"Draw ({ops.Length} ops)", f, l, (cel, recorder) =>
            {
                foreach (var (index, apply) in valid)
                {
                    if (!skip)
                    {
                        apply(cel, recorder);
                        continue;
                    }
                    try
                    {
                        apply(cel, recorder);
                    }
                    catch (McpException ex)
                    {
                        failed.Add(new SkippedOp(index, ops[index].Type, Reason(ex.Message, index)));
                    }
                }
            });

            var allSkipped = skipped.Concat(failed).OrderBy(s => s.Index).ToList();
            int drawn = valid.Count - failed.Count;
            string summary = changed
                ? $"Drew {drawn} of {ops.Length} op(s)"
                : $"No pixels changed by {drawn} of {ops.Length} op(s)";
            string where = $"on frame {f}, {LayerLabel(e, l)}";
            return allSkipped.Count == 0
                ? $"{summary} {where}."
                : $"{summary} {where}. Skipped {allSkipped.Count}: {Describe(allSkipped, ReplyLimit)}.";
        });
    }

    private const int ReplyLimit = 20;

    private sealed record SkippedOp(int Index, string Type, string Reason);

    /// <summary>Strips the "ops[i]" prefix that <see cref="Compile"/> puts on its messages, leaving the reason.</summary>
    private static string Reason(string message, int index)
    {
        string prefix = $"ops[{index}]";
        return message.StartsWith(prefix, StringComparison.Ordinal) ? message[prefix.Length..].TrimStart('.', ':', ' ') : message;
    }

    /// <summary>"op 3 (line): reason" entries, separated by semicolons; past <paramref name="limit"/> entries, "and N more".</summary>
    private static string Describe(IReadOnlyList<SkippedOp> items, int limit)
    {
        string text = string.Join("; ", items.Take(limit).Select(s => $"op {s.Index} ({s.Type}): {s.Reason}"));
        return items.Count > limit ? $"{text}; and {items.Count - limit} more" : text;
    }

    [McpServerTool(Name = "paint_rows")]
    [Description("Paints a block of pixels from text rows, one character per pixel, as a single undo step. " +
                 "The legend maps each character to a colour; '.' leaves the pixel unchanged. " +
                 "Example: x=0, y=0, rows=[\".kk.\", \"kyyk\"], legend={\"k\":\"#000000\",\"y\":\"#FFEC27\"}.")]
    public Task<string> PaintRows(
        [Description("Left column of the block.")] int x,
        [Description("Top row of the block.")] int y,
        [Description("Rows of the block, top to bottom.")] string[] rows,
        [Description("Map of single characters to colours (#RRGGBB, #RRGGBBAA or transparent).")] Dictionary<string, string> legend,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index (0 is the bottom). Default: the active layer.")] int? layer = null)
    {
        if (rows == null || rows.Length == 0) throw new McpException("rows must contain at least one row.");
        var colors = new Dictionary<char, uint>();
        foreach (var (key, value) in legend ?? [])
        {
            if (key.Length != 1) throw new McpException($"legend key '{key}' must be a single character.");
            if (key[0] == '.') throw new McpException("'.' is reserved for 'leave unchanged' and cannot be in the legend.");
            colors[key[0]] = Color(value, $"legend '{key}'");
        }
        for (int r = 0; r < rows.Length; r++)
        foreach (char c in rows[r])
            if (c != '.' && !colors.ContainsKey(c))
                throw new McpException($"Row {r} uses '{c}', which is not in the legend.");

        return session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            int painted = 0;
            bool changed = e.EditCel("Paint rows", f, l, (cel, recorder) =>
            {
                for (int r = 0; r < rows.Length; r++)
                for (int i = 0; i < rows[r].Length; i++)
                {
                    char c = rows[r][i];
                    if (c == '.' || !cel.Contains(x + i, y + r)) continue;
                    recorder.BeforeWrite(x + i, y + r);
                    cel.Set(x + i, y + r, colors[c]);
                    painted++;
                }
            });
            return changed
                ? $"Painted {painted} pixel(s) on frame {f}, {LayerLabel(e, l)}."
                : $"No pixels changed on frame {f}, {LayerLabel(e, l)}.";
        });
    }

    [McpServerTool(Name = "get_pixels", ReadOnly = true)]
    [Description("Reads a region as text rows plus a legend (the same format paint_rows takes). '.' is transparent. " +
                 "Without layer it reads the flattened frame (visible layers). Regions are limited to 128x128.")]
    public Task<string> GetPixels(
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index to read one layer. Default: the flattened frame.")] int? layer = null,
        [Description("Left column. Default 0.")] int x = 0,
        [Description("Top row. Default 0.")] int y = 0,
        [Description("Width. Default: to the right edge.")] int? width = null,
        [Description("Height. Default: to the bottom edge.")] int? height = null) =>
        session.RunAsync(e =>
        {
            var doc = e.Document;
            int f = Frame(e, frame);
            if (x < 0 || y < 0 || x >= doc.Width || y >= doc.Height)
                throw new McpException($"({x}, {y}) is outside the {doc.Width}x{doc.Height} canvas.");
            int w = Math.Min(width ?? doc.Width - x, doc.Width - x);
            int h = Math.Min(height ?? doc.Height - y, doc.Height - y);
            if (w < 1 || h < 1) throw new McpException("width and height must be at least 1.");
            if (w > MaxRegion || h > MaxRegion)
                throw new McpException($"The region is {w}x{h}; request at most {MaxRegion}x{MaxRegion} with x, y, width and height.");

            PixelBuffer source;
            string label;
            if (layer is { } requested)
            {
                int l = Layer(e, requested);
                source = Selection.Extract(doc.GetCel(f, l), new RectI(x, y, w, h));
                label = LayerLabel(e, l);
            }
            else
            {
                source = Compositor.FlattenRegion(doc, f, new RectI(x, y, w, h), includeReference: false);
                label = "flattened";
            }

            var legend = new Dictionary<uint, char>();
            var rowText = new List<string>(h);
            var sb = new StringBuilder(w);
            for (int py = y; py < y + h; py++)
            {
                sb.Clear();
                for (int px = x; px < x + w; px++)
                {
                    uint c = source.Get(px - x, py - y);   // source holds just the region
                    if (c >> 24 == 0)
                    {
                        sb.Append('.');
                        continue;
                    }
                    if (!legend.TryGetValue(c, out char ch))
                    {
                        if (legend.Count == LegendChars.Length)
                            throw new McpException($"The region has more than {LegendChars.Length} colours; request a smaller region.");
                        ch = LegendChars[legend.Count];
                        legend[c] = ch;
                    }
                    sb.Append(ch);
                }
                rowText.Add(sb.ToString());
            }

            return Json(new
            {
                Frame = f,
                Source = label,
                X = x,
                Y = y,
                Width = w,
                Height = h,
                Legend = legend.ToDictionary(p => p.Value.ToString(), p => ColorUtil.ToHex(p.Key)),
                Rows = rowText,
            });
        });

    [McpServerTool(Name = "copy_cel")]
    [Description("Copies all pixels of one cel (frame + layer) over another, as a single undo step. Useful to start an animation frame from another.")]
    public Task<string> CopyCel(
        [Description("Source frame.")] int from_frame,
        [Description("Source layer.")] int from_layer,
        [Description("Target frame.")] int to_frame,
        [Description("Target layer.")] int to_layer) =>
        session.RunAsync(e =>
        {
            int ff = Frame(e, from_frame, "from_frame"), fl = Layer(e, from_layer, "from_layer");
            int tf = Frame(e, to_frame, "to_frame"), tl = Layer(e, to_layer, "to_layer");
            RefuseLocked(e, tl);
            var source = e.Document.GetCel(ff, fl).Clone();
            bool changed = e.EditCel("Copy cel", tf, tl, (cel, recorder) =>
            {
                recorder.Touch(cel.Bounds);
                cel.CopyFrom(source);
            });
            return changed
                ? $"Copied frame {ff} {LayerLabel(e, fl)} to frame {tf} {LayerLabel(e, tl)}."
                : "The target cel already matched the source.";
        });

    [McpServerTool(Name = "shift_cel")]
    [Description("Moves every pixel of one cel by (dx, dy), as a single undo step. Pixels moved off the canvas are lost; uncovered pixels become transparent.")]
    public Task<string> ShiftCel(
        [Description("Pixels to move right (negative: left).")] int dx,
        [Description("Pixels to move down (negative: up).")] int dy,
        [Description("Frame index. Default: the active frame.")] int? frame = null,
        [Description("Layer index (0 is the bottom). Default: the active layer.")] int? layer = null) =>
        session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            RefuseLocked(e, l);
            bool changed = e.EditCel("Shift cel", f, l, (cel, recorder) =>
            {
                recorder.Touch(cel.Bounds);
                var pixels = Selection.Extract(cel, cel.Bounds);
                Selection.Clear(cel, cel.Bounds);
                Selection.Paste(cel, pixels, dx, dy, skipTransparent: false);
            });
            return changed
                ? $"Shifted frame {f}, {LayerLabel(e, l)} by ({dx}, {dy})."
                : $"No pixels changed on frame {f}, {LayerLabel(e, l)}.";
        });

    /// <summary>Validates one op and turns it into a drawing action, so bad input fails before anything is drawn.</summary>
    private static Action<PixelBuffer, StrokeRecorder> Compile(DrawOp op, int index)
    {
        string where = $"ops[{index}]";
        string type = (op.Type ?? "").Trim().ToLowerInvariant();
        int brush = op.BrushSize ?? 1;
        if (brush < 1 || brush > Raster.MaxBrushSize)
            throw new McpException($"{where}: brush_size must be 1 to {Raster.MaxBrushSize} (got {brush}).");
        if (op.Dither is { } d && d is not (25 or 50 or 75))
            throw new McpException($"{where}: dither must be 25, 50 or 75 (got {d}).");
        var options = new PaintOptions(brush, DitherLevel: (op.Dither ?? 0) * Core.Drawing.Dither.Solid / 100);

        (int X0, int Y0, int X1, int Y1) Box()
        {
            if (op.X0 is not { } x0 || op.Y0 is not { } y0 || op.X1 is not { } x1 || op.Y1 is not { } y1)
                throw new McpException($"{where}: {type} needs x0, y0, x1 and y1.");
            return (x0, y0, x1, y1);
        }

        switch (type)
        {
            case "pixels":
            {
                uint color = Color(op.Color, $"{where}.color");
                if (op.Points is not { Length: > 0 } points) throw new McpException($"{where}: pixels needs points, e.g. [[0,0],[1,0]].");
                var list = points.Select((p, i) => p is { Length: 2 }
                    ? (X: p[0], Y: p[1])
                    : throw new McpException($"{where}.points[{i}] must be an [x, y] pair.")).ToList();
                return (cel, recorder) =>
                {
                    var o = options with { Recorder = recorder };
                    foreach (var (x, y) in list) Raster.Plot(cel, x, y, color, o);
                };
            }
            case "line":
            {
                uint color = Color(op.Color, $"{where}.color");
                var (x0, y0, x1, y1) = Box();
                return (cel, recorder) => Raster.Line(cel, x0, y0, x1, y1, color, options with { Recorder = recorder });
            }
            case "rect":
            {
                uint color = Color(op.Color, $"{where}.color");
                var (x0, y0, x1, y1) = Box();
                bool filled = op.Filled ?? false;
                return (cel, recorder) => Raster.Rectangle(cel, x0, y0, x1, y1, color, filled, options with { Recorder = recorder });
            }
            case "ellipse":
            {
                uint color = Color(op.Color, $"{where}.color");
                var (x0, y0, x1, y1) = Box();
                bool filled = op.Filled ?? false;
                return (cel, recorder) => Raster.Ellipse(cel, x0, y0, x1, y1, color, filled, options with { Recorder = recorder });
            }
            case "fill":
            {
                uint color = Color(op.Color, $"{where}.color");
                if (op.X is not { } x || op.Y is not { } y) throw new McpException($"{where}: fill needs x and y.");
                bool contiguous = op.Contiguous ?? true;
                return (cel, recorder) => Raster.FloodFill(cel, x, y, color, contiguous, options with { Recorder = recorder });
            }
            case "clear":
            {
                if (op.X0 == null && op.Y0 == null && op.X1 == null && op.Y1 == null)
                {
                    return (cel, recorder) =>
                    {
                        recorder.Touch(cel.Bounds);
                        cel.Clear();
                    };
                }
                var (x0, y0, x1, y1) = Box();
                var rect = RectI.FromPoints(x0, y0, x1, y1);
                return (cel, recorder) =>
                {
                    recorder.Touch(rect);
                    Selection.Clear(cel, rect);
                };
            }
            default:
                throw new McpException($"{where}: type '{op.Type}' is not valid; use pixels, line, rect, ellipse, fill or clear.");
        }
    }
}
