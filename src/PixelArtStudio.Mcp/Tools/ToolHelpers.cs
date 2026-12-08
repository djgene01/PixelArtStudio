using System.Text.Json;
using ModelContextProtocol;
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

    public static string Json(object value) => JsonSerializer.Serialize(value, JsonOptions);
}
