using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.History;

/// <summary>
/// Before/after copies of the part of one cel a stroke changed. Only the bounding rectangle of the changed pixels
/// is stored, so <paramref name="after"/> may be the live cel.
/// </summary>
public sealed class CelEdit : IUndoEntry
{
    private readonly PixelBuffer? _before;
    private readonly PixelBuffer? _after;
    private readonly int _celWidth, _celHeight;

    public CelEdit(string name, int frameIndex, int layerIndex, PixelBuffer before, PixelBuffer after)
    {
        Name = name;
        FrameIndex = frameIndex;
        LayerIndex = layerIndex;
        (_celWidth, _celHeight) = (after.Width, after.Height);
        if (before.DiffBounds(after) is not { } bounds) return;
        Bounds = bounds;
        _before = Selection.Extract(before, bounds);
        _after = Selection.Extract(after, bounds);
    }

    private CelEdit(string name, int frameIndex, int layerIndex, PixelBuffer cel, RectI? bounds, PixelBuffer? before)
    {
        Name = name;
        FrameIndex = frameIndex;
        LayerIndex = layerIndex;
        (_celWidth, _celHeight) = (cel.Width, cel.Height);
        if (bounds is not { } b || before == null) return;
        Bounds = b;
        _before = before;
        _after = Selection.Extract(cel, b);
    }

    /// <summary>
    /// The edit a stroke made, from the tiles <paramref name="recorder"/> saved and the live cel. Only saved tiles
    /// are compared, so the cost follows the area the stroke touched, not the cel size.
    /// </summary>
    public static CelEdit FromRecorder(string name, int frameIndex, int layerIndex, StrokeRecorder recorder)
    {
        var cel = recorder.Cel;
        var tiles = recorder.SavedTiles().ToList();
        var bounds = default(RectI);
        foreach (var (rect, pixels) in tiles)
            if (DiffBounds(cel, rect, pixels) is { } diff) bounds = bounds.Union(diff);
        if (bounds.IsEmpty) return new CelEdit(name, frameIndex, layerIndex, cel, null, null);

        // Tiles that were never saved are unchanged, so the live cel already holds their "before" pixels.
        var before = Selection.Extract(cel, bounds);
        foreach (var (rect, pixels) in tiles)
        {
            var area = rect.Intersect(bounds);
            for (int y = area.Y; y < area.Bottom; y++)
                Array.Copy(pixels, (y - rect.Y) * rect.Width + area.X - rect.X, before.Pixels, (y - bounds.Y) * before.Width + area.X - bounds.X, area.Width);
        }
        return new CelEdit(name, frameIndex, layerIndex, cel, bounds, before);
    }

    private static RectI? DiffBounds(PixelBuffer cel, RectI rect, uint[] original)
    {
        int top = -1, bottom = -1, left = rect.Right, right = -1;
        for (int y = 0; y < rect.Height; y++)
        {
            var a = cel.Pixels.AsSpan((rect.Y + y) * cel.Width + rect.X, rect.Width);
            var b = original.AsSpan(y * rect.Width, rect.Width);
            int first = a.CommonPrefixLength(b);
            if (first == rect.Width) continue;
            int last = rect.Width - 1;
            while (a[last] == b[last]) last--;
            if (top < 0) top = rect.Y + y;
            bottom = rect.Y + y;
            left = Math.Min(left, rect.X + first);
            right = Math.Max(right, rect.X + last);
        }
        return top < 0 ? null : new RectI(left, top, right - left + 1, bottom - top + 1);
    }

    public string Name { get; }
    public int FrameIndex { get; }
    public int LayerIndex { get; }

    /// <summary>The changed rectangle of the cel; empty when nothing changed.</summary>
    public RectI Bounds { get; }

    /// <summary>True when before and after were equal; such an entry should not be pushed.</summary>
    public bool IsEmpty => _before == null;

    public long SizeBytes => 2L * Bounds.Width * Bounds.Height * sizeof(uint) + 64;

    public void Undo(SpriteDocument doc) => Apply(doc, _before);

    public void Redo(SpriteDocument doc) => Apply(doc, _after);

    private void Apply(SpriteDocument doc, PixelBuffer? pixels)
    {
        // Skip if the layout changed under the entry (it should not, but never write out of range).
        if (pixels == null || FrameIndex >= doc.Frames.Count || LayerIndex >= doc.Layers.Count) return;
        var cel = doc.GetCel(FrameIndex, LayerIndex);
        if (cel.Width != _celWidth || cel.Height != _celHeight) return;
        Selection.Paste(cel, pixels, Bounds.X, Bounds.Y, skipTransparent: false);
    }
}
