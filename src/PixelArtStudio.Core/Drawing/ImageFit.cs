using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>How a picture is fitted into its box.</summary>
public enum FitMode
{
    /// <summary>Keep the proportions and fit inside the box (the default).</summary>
    Contain,
    /// <summary>Keep the proportions and fill the box; the overflow is cropped, following the anchor.</summary>
    Cover,
    /// <summary>The exact box size; the proportions are ignored.</summary>
    Stretch,
    /// <summary>One source pixel per canvas pixel, cropped to the box.</summary>
    None,
}

/// <summary>Where a fitted picture sits in the canvas, and which part of it is kept when cropped.</summary>
public enum FitAnchor
{
    TopLeft, Top, TopRight,
    Left, Center, Right,
    BottomLeft, Bottom, BottomRight,
}

/// <summary>
/// The result of <see cref="ImageFit.Compute"/>. Shrink the source to ShrinkWidth x ShrinkHeight, keep the part at Crop
/// (in that shrunk picture's pixels), and draw it with its top-left at (CanvasX, CanvasY). Crop is empty (zero width or
/// height) when nothing lands on the canvas. Crop and the canvas position are already clipped to the canvas.
/// </summary>
public readonly record struct ImageFitPlan(int ShrinkWidth, int ShrinkHeight, RectI Crop, int CanvasX, int CanvasY);

/// <summary>Chooses the size, crop and canvas position of a picture pasted by pixelate_image.</summary>
public static class ImageFit
{
    public const string FitNames = "contain, cover, stretch, none";
    public const string AnchorNames = "top_left, top, top_right, left, center, right, bottom_left, bottom, bottom_right";

    public static bool TryParseFit(string? text, out FitMode mode) =>
        Enum.TryParse(text?.Trim(), ignoreCase: true, out mode) && Enum.IsDefined(mode);

    public static bool TryParseAnchor(string? text, out FitAnchor anchor)
    {
        string name = (text ?? "").Trim().Replace("_", "").Replace("-", "").ToLowerInvariant();
        anchor = name switch
        {
            "topleft" => FitAnchor.TopLeft,
            "top" => FitAnchor.Top,
            "topright" => FitAnchor.TopRight,
            "left" => FitAnchor.Left,
            "center" or "centre" => FitAnchor.Center,
            "right" => FitAnchor.Right,
            "bottomleft" => FitAnchor.BottomLeft,
            "bottom" => FitAnchor.Bottom,
            "bottomright" => FitAnchor.BottomRight,
            _ => FitAnchor.Center,
        };
        return name is "topleft" or "top" or "topright" or "left" or "center" or "centre" or "right"
            or "bottomleft" or "bottom" or "bottomright";
    }

    /// <summary>
    /// Plans the fit. <paramref name="boxWidth"/> and <paramref name="boxHeight"/> default to the canvas and are clamped to
    /// it. <paramref name="x"/> and <paramref name="y"/> set the canvas position directly; an axis left out follows the anchor.
    /// With <paramref name="upscale"/> false a picture smaller than the box is not enlarged (for stretch, each axis is capped).
    /// </summary>
    public static ImageFitPlan Compute(int sourceWidth, int sourceHeight, int? boxWidth, int? boxHeight,
        int canvasWidth, int canvasHeight, FitMode fit, FitAnchor anchor, int? x = null, int? y = null, bool upscale = true)
    {
        if (sourceWidth < 1 || sourceHeight < 1) throw new ArgumentOutOfRangeException(nameof(sourceWidth), "The source must be at least 1x1.");
        if (canvasWidth < 1 || canvasHeight < 1) throw new ArgumentOutOfRangeException(nameof(canvasWidth), "The canvas must be at least 1x1.");
        int boxW = Math.Clamp(boxWidth ?? canvasWidth, 1, canvasWidth);
        int boxH = Math.Clamp(boxHeight ?? canvasHeight, 1, canvasHeight);

        int shrinkW, shrinkH;
        switch (fit)
        {
            case FitMode.Stretch:
                shrinkW = upscale ? boxW : Math.Min(boxW, sourceWidth);
                shrinkH = upscale ? boxH : Math.Min(boxH, sourceHeight);
                break;
            case FitMode.Contain:
            {
                double scale = Math.Min((double)boxW / sourceWidth, (double)boxH / sourceHeight);
                if (!upscale) scale = Math.Min(scale, 1.0);
                shrinkW = Math.Clamp((int)Math.Round(sourceWidth * scale), 1, boxW);
                shrinkH = Math.Clamp((int)Math.Round(sourceHeight * scale), 1, boxH);
                break;
            }
            case FitMode.Cover:
            {
                double scale = Math.Max((double)boxW / sourceWidth, (double)boxH / sourceHeight);
                if (!upscale) scale = Math.Min(scale, 1.0);
                shrinkW = Math.Max(1, (int)Math.Round(sourceWidth * scale));
                shrinkH = Math.Max(1, (int)Math.Round(sourceHeight * scale));
                break;
            }
            default:   // None: no resizing; the box only crops
                shrinkW = sourceWidth;
                shrinkH = sourceHeight;
                break;
        }

        // The visible part is at most the box; the anchor decides both which part is kept and where the result sits.
        int visibleW = Math.Min(shrinkW, boxW), visibleH = Math.Min(shrinkH, boxH);
        double fx = HorizontalFraction(anchor), fy = VerticalFraction(anchor);
        int cropX = (int)Math.Floor(fx * (shrinkW - visibleW)), cropY = (int)Math.Floor(fy * (shrinkH - visibleH));
        int canvasX = x ?? (int)Math.Floor(fx * (canvasWidth - visibleW));
        int canvasY = y ?? (int)Math.Floor(fy * (canvasHeight - visibleH));

        // Clip to the canvas: the parts that stick out are dropped from the crop.
        int left = Math.Max(0, -canvasX), top = Math.Max(0, -canvasY);
        int right = Math.Min(visibleW, canvasWidth - canvasX), bottom = Math.Min(visibleH, canvasHeight - canvasY);
        if (right <= left || bottom <= top) return new ImageFitPlan(shrinkW, shrinkH, new RectI(0, 0, 0, 0), 0, 0);

        return new ImageFitPlan(shrinkW, shrinkH,
            new RectI(cropX + left, cropY + top, right - left, bottom - top),
            Math.Max(0, canvasX), Math.Max(0, canvasY));
    }

    /// <summary>Copies the part of <paramref name="image"/> described by <paramref name="crop"/> into a new picture.</summary>
    public static PixelBuffer Crop(PixelBuffer image, RectI crop)
    {
        var result = new PixelBuffer(crop.Width, crop.Height);
        for (int y = 0; y < crop.Height; y++)
        for (int x = 0; x < crop.Width; x++)
            result.Set(x, y, image.Get(crop.X + x, crop.Y + y));
        return result;
    }

    private static double HorizontalFraction(FitAnchor anchor) => anchor switch
    {
        FitAnchor.TopLeft or FitAnchor.Left or FitAnchor.BottomLeft => 0.0,
        FitAnchor.TopRight or FitAnchor.Right or FitAnchor.BottomRight => 1.0,
        _ => 0.5,
    };

    private static double VerticalFraction(FitAnchor anchor) => anchor switch
    {
        FitAnchor.TopLeft or FitAnchor.Top or FitAnchor.TopRight => 0.0,
        FitAnchor.BottomLeft or FitAnchor.Bottom or FitAnchor.BottomRight => 1.0,
        _ => 0.5,
    };
}
