using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <param name="Scale">Whole-number size multiplier, 1 to <see cref="TextRenderer.MaxScale"/>.</param>
/// <param name="Spacing">Empty font pixels between characters (scaled with the text).</param>
/// <param name="Outline">Colour of a 1-pixel outline around the text (8 neighbours), or none.</param>
/// <param name="Shadow">Colour of a drop shadow offset by (ShadowDx, ShadowDy) pixels, or none.</param>
public readonly record struct TextStyle(uint Color, int Scale = 1, int Spacing = 1, uint? Outline = null, uint? Shadow = null,
    int ShadowDx = 1, int ShadowDy = 1);

/// <summary>Renders text in a <see cref="PixelFont"/> to a buffer. Lines are separated by '\n'.</summary>
public static class TextRenderer
{
    public const int MaxScale = 16;
    public const int MaxShadowOffset = 32;

    /// <summary>The size of <see cref="Render"/>'s result, including outline and shadow.</summary>
    public static (int Width, int Height) Measure(string text, PixelFont font, TextStyle style)
    {
        var layout = Layout(text, font, style);
        return (layout.Width, layout.Height);
    }

    /// <exception cref="ArgumentException">The result would be larger than the largest canvas.</exception>
    public static PixelBuffer Render(string text, PixelFont font, TextStyle style)
    {
        var layout = Layout(text, font, style);
        if (layout.Width > SpriteDocument.MaxSize || layout.Height > SpriteDocument.MaxSize)
            throw new ArgumentException($"The text would be {layout.Width}x{layout.Height} px; the limit is {SpriteDocument.MaxSize} per side.", nameof(text));

        var result = new PixelBuffer(layout.Width, layout.Height);
        int scale = layout.Scale;
        for (int line = 0; line < layout.Lines.Length; line++)
        {
            int top = layout.OriginY + line * (font.Height + 1) * scale;
            for (int i = 0; i < layout.Lines[line].Length; i++)
            {
                int left = layout.OriginX + i * (font.Width + layout.Spacing) * scale;
                var rows = font.Glyph(layout.Lines[line][i]);
                for (int gy = 0; gy < font.Height; gy++)
                for (int gx = 0; gx < font.Width; gx++)
                {
                    if (rows[gy][gx] != '#') continue;
                    for (int sy = 0; sy < scale; sy++)
                    for (int sx = 0; sx < scale; sx++)
                        result.Set(left + gx * scale + sx, top + gy * scale + sy, style.Color);
                }
            }
        }

        if (style.Outline is { } outline) Effects.Outline(result, outline, inner: false, corners: true);
        if (style.Shadow is { } shadow) Effects.DropShadow(result, shadow, style.ShadowDx, style.ShadowDy);
        return result;
    }

    private readonly record struct TextLayout(string[] Lines, int Scale, int Spacing, int Width, int Height, int OriginX, int OriginY);

    private static TextLayout Layout(string text, PixelFont font, TextStyle style)
    {
        int scale = Math.Clamp(style.Scale, 1, MaxScale);
        int spacing = Math.Clamp(style.Spacing, 0, 16);
        int dx = style.Shadow == null ? 0 : Math.Clamp(style.ShadowDx, -MaxShadowOffset, MaxShadowOffset);
        int dy = style.Shadow == null ? 0 : Math.Clamp(style.ShadowDy, -MaxShadowOffset, MaxShadowOffset);
        int pad = style.Outline == null ? 0 : 1;

        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        int longest = lines.Max(l => l.Length);
        int textWidth = longest == 0 ? 0 : (longest * font.Width + (longest - 1) * spacing) * scale;
        int textHeight = (lines.Length * font.Height + (lines.Length - 1)) * scale;

        int width = Math.Max(1, textWidth + 2 * pad + Math.Abs(dx));
        int height = Math.Max(1, textHeight + 2 * pad + Math.Abs(dy));
        return new TextLayout(lines, scale, spacing, width, height, pad + Math.Max(0, -dx), pad + Math.Max(0, -dy));
    }
}
