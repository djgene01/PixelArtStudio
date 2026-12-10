using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Mcp.Tools;

/// <summary>Argument validation and formatting shared by the tool classes.</summary>
internal static class ToolHelpers
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>Resolves an optional frame index (default: the active frame) and checks its range.</summary>
    public static int Frame(IStudioEditor editor, int? frame, string argument = "frame") =>
        CheckIndex(frame ?? editor.ActiveFrame, editor.Document.Frames.Count, argument);

    /// <summary>Resolves an optional layer index (default: the active layer) and checks its range.</summary>
    public static int Layer(IStudioEditor editor, int? layer, string argument = "layer") =>
        CheckIndex(layer ?? editor.ActiveLayer, editor.Document.Layers.Count, argument);

    public static int CheckIndex(int index, int count, string argument)
    {
        if ((uint)index >= (uint)count)
            throw new McpException($"{argument} {index} is out of range (0-{count - 1}).");
        return index;
    }

    /// <summary>Parses <c>#RRGGBB</c>, <c>#RRGGBBAA</c> or <c>transparent</c>.</summary>
    public static uint Color(string? text, string argument = "color")
    {
        if (string.Equals(text?.Trim(), "transparent", StringComparison.OrdinalIgnoreCase)) return ColorUtil.Transparent;
        if (ColorUtil.TryParseHex(text, out uint color)) return color;
        throw new McpException(text == null
            ? $"{argument} is required (#RRGGBB, #RRGGBBAA or transparent)."
            : $"{argument} '{text}' is not valid; use #RRGGBB, #RRGGBBAA or transparent.");
    }

    public static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || width > SpriteDocument.MaxSize || height > SpriteDocument.MaxSize)
            throw new McpException($"Canvas size must be 1 to {SpriteDocument.MaxSize} per side (got {width}x{height}).");
    }

    /// <summary>Refuses a document shape over <see cref="SpriteDocument.MaxTotalPixels"/>.</summary>
    public static void CheckBudget(int width, int height, int layers, int frames)
    {
        if (!SpriteDocument.FitsBudget(width, height, layers, frames))
            throw new McpException(SpriteDocument.BudgetMessage(width, height, layers, frames));
    }

    /// <summary>Refuses a change that adds <paramref name="extraCels"/> cels when that would exceed the budget (linked cels count once).</summary>
    public static void CheckBudgetWith(SpriteDocument doc, int extraCels, int layers, int frames)
    {
        if (!doc.FitsBudgetWith(extraCels))
            throw new McpException(SpriteDocument.BudgetMessage(doc.Width, doc.Height, layers, frames));
    }

    public static void CheckAbsolute(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new McpException($"'{path}' is not an absolute path. Pass a full path such as C:\\Sprites\\hero.pxs.");
    }

    public static void RefuseIfDirty(IStudioEditor editor, bool discardChanges)
    {
        if (editor.IsDirty && !discardChanges)
            throw new McpException($"'{editor.DocumentName}' has unsaved changes. Call save first, or pass discard_changes=true to drop them.");
    }

    public static string LayerLabel(IStudioEditor editor, int layer) => $"layer {layer} ({editor.Document.Layers[layer].Name})";

    /// <summary>Refuses pixel edits on a locked layer, as the editor does.</summary>
    public static void RefuseLocked(IStudioEditor editor, int layer)
    {
        if (editor.Document.Layers[layer].Locked)
            throw new McpException($"{LayerLabel(editor, layer)} is locked. Unlock it with set_layer locked=false first.");
    }

    /// <summary>The cycle warnings as text to append to a tool result, or empty when there are none.</summary>
    public static string CycleWarningText(SpriteDocument doc)
    {
        var warnings = doc.CycleWarnings();
        return warnings.Count == 0 ? "" : "\nColour cycle warnings:\n" + string.Join("\n", warnings.Select(w => "- " + w.Message));
    }

    /// <summary>Parses an enum value by name (any case, underscores ignored), or fails listing the valid names.</summary>
    public static T ParseEnum<T>(string? text, string argument, T fallback) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (Enum.TryParse(text.Trim().Replace("_", ""), ignoreCase: true, out T value) && Enum.IsDefined(value)) return value;
        throw new McpException($"{argument} '{text}' is not valid; use {string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant()))}.");
    }

    /// <summary>An optional region from x, y, width and height (all or none), clipped to the canvas.</summary>
    public static RectI? Region(SpriteDocument doc, int? x, int? y, int? width, int? height)
    {
        if (x == null && y == null && width == null && height == null) return null;
        int rx = x ?? 0, ry = y ?? 0;
        var rect = new RectI(rx, ry, width ?? doc.Width - rx, height ?? doc.Height - ry).Intersect(new RectI(0, 0, doc.Width, doc.Height));
        if (rect.IsEmpty) throw new McpException("The region is empty or outside the canvas.");
        return rect;
    }

    public static byte[] EncodePng(PixelBuffer pixels)
    {
        using var stream = new MemoryStream();
        ImageExporter.WritePng(pixels, stream);
        return stream.ToArray();
    }

    /// <summary>Copies <paramref name="pixels"/> over a solid background so transparent areas are visible.</summary>
    public static PixelBuffer OnBackground(PixelBuffer pixels, uint background)
    {
        var result = new PixelBuffer(pixels.Width, pixels.Height);
        result.Clear(background);
        Core.Drawing.Compositor.BlendOnto(result, pixels);
        return result;
    }

    /// <summary>Longest side, in pixels, of a preview sent to the client.</summary>
    public const int MaxPreviewSide = 1024;

    /// <summary>Largest PNG sent to the client. Bridges and chat clients have size limits; bigger previews are shrunk.</summary>
    public const int MaxPreviewBytes = 700 * 1024;

    /// <summary>
    /// The backdrop for a preview: a grey checkerboard by default (so transparent pixels stay visible in any client),
    /// the picture as it is for "transparent", or a solid colour. The text is checked here, before the work starts.
    /// </summary>
    public static Func<PixelBuffer, PixelBuffer> Backdrop(string? background)
    {
        if (background == null) return Checkerboard;
        if (background.Trim().Equals("transparent", StringComparison.OrdinalIgnoreCase)) return pixels => pixels;
        uint colour = Color(background, "background");
        return pixels => OnBackground(pixels, colour);
    }

    /// <summary>The picture over a light grey checkerboard (4 px squares), so transparency shows as a pattern.</summary>
    public static PixelBuffer Checkerboard(PixelBuffer pixels)
    {
        var result = new PixelBuffer(pixels.Width, pixels.Height);
        for (int y = 0; y < pixels.Height; y++)
        for (int x = 0; x < pixels.Width; x++)
            result.Set(x, y, ((x >> 2) + (y >> 2)) % 2 == 0 ? 0xFFC8C8C8u : 0xFFF2F2F2u);
        Core.Drawing.Compositor.BlendOnto(result, pixels);
        return result;
    }

    /// <summary>Keeps every <paramref name="factor"/>-th pixel in each direction (nearest-neighbour shrink).</summary>
    public static PixelBuffer ShrinkNearest(PixelBuffer source, int factor)
    {
        int w = (source.Width + factor - 1) / factor, h = (source.Height + factor - 1) / factor;
        var result = new PixelBuffer(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            result.Set(x, y, source.Get(x * factor, y * factor));
        return result;
    }

    /// <summary>Refuses a save_to that is not an absolute .png path.</summary>
    public static void CheckSavePath(string? path)
    {
        if (path == null) return;
        CheckAbsolute(path);
        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new McpException($"save_to must be an absolute .png path (got '{path}').");
    }

    /// <summary>
    /// The two content blocks of a preview tool: a text block that describes the picture and what was sent, and the PNG.
    /// The PNG is shrunk by a whole factor (nearest-neighbour) when its longest side is over <see cref="MaxPreviewSide"/>
    /// or its PNG is over <see cref="MaxPreviewBytes"/>. With <paramref name="savePath"/> the preview as made (not shrunk)
    /// is also written to that file, creating its folder.
    /// </summary>
    public static ContentBlock[] PreviewBlocks(PixelBuffer preview, string description, string? savePath)
    {
        CheckSavePath(savePath);
        byte[] fullPng = EncodePng(preview);
        if (savePath != null)
        {
            var bytes = fullPng;
            SafeFile.Write(savePath, stream => stream.Write(bytes));
        }

        int factor = Math.Max(1, (Math.Max(preview.Width, preview.Height) + MaxPreviewSide - 1) / MaxPreviewSide);
        var sent = preview;
        byte[] png = fullPng;
        if (factor > 1 || fullPng.Length > MaxPreviewBytes)
        {
            while (true)
            {
                sent = factor == 1 ? preview : ShrinkNearest(preview, factor);
                png = factor == 1 ? fullPng : EncodePng(sent);
                if (png.Length <= MaxPreviewBytes || (sent.Width == 1 && sent.Height == 1)) break;
                factor++;
            }
        }

        string note = factor == 1
            ? "sent at full size"
            : $"sent shrunk to 1/{factor} ({sent.Width}x{sent.Height}) to stay within {MaxPreviewSide} px and {MaxPreviewBytes / 1024} KB";
        string saved = savePath == null ? "" : $"; full preview saved to {savePath}";
        return
        [
            new TextContentBlock { Text = $"{description.TrimEnd('.')}; {preview.Width}x{preview.Height} px, {note}{saved}." },
            ImageContentBlock.FromBytes(png, "image/png"),
        ];
    }

    public static string Json(object value) => JsonSerializer.Serialize(value, JsonOptions);
}
