using System.Windows.Input;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tools;

public enum ToolKind { Pencil, Eraser, Fill, Eyedropper, Line, Rectangle, Ellipse, Select, Dither, Gradient, Text, Flow, Bone }

public enum PointerButton { Left, Right }

public readonly record struct ToolInput(int X, int Y, PointerButton Button, ModifierKeys Modifiers)
{
    public bool Shift => Modifiers.HasFlag(ModifierKeys.Shift);
}

/// <summary>Pixels lifted out of a cel by the select tool (or pasted), not yet merged back.</summary>
public sealed class FloatingSelection(PixelBuffer pixels, int x, int y, int frameIndex, int layerIndex, StrokeRecorder recorder, string name)
{
    public PixelBuffer Pixels { get; } = pixels;
    public int X { get; set; } = x;
    public int Y { get; set; } = y;
    public int FrameIndex { get; } = frameIndex;
    public int LayerIndex { get; } = layerIndex;

    /// <summary>Records the cel's original pixels (from lifting to placing), for the undo entry made on commit.</summary>
    public StrokeRecorder Recorder { get; } = recorder;

    public string Name { get; } = name;
    public RectI Bounds => new(X, Y, Pixels.Width, Pixels.Height);
}

/// <summary>What a tool can see and change. Implemented by the main view model.</summary>
public interface IToolContext
{
    SpriteDocument Document { get; }
    PixelBuffer ActiveCel { get; }
    PaintOptions PaintOptions { get; }
    bool FillContiguous { get; }
    bool ShapeFilled { get; }
    RectI? Selection { get; set; }
    FloatingSelection? Floating { get; }

    uint ColorFor(PointerButton button);
    void PickColor(uint color, PointerButton button);
    uint SampleComposite(int x, int y);

    /// <summary>Coverage of the dither brush in sixteenths (4, 8 or 12).</summary>
    int DitherLevel { get; }

    /// <summary>Shape, dither, repeat and region for the gradient tool, clipped to the selection.</summary>
    GradientOptions GradientOptions { get; }

    /// <summary>
    /// The colours for a gradient from the chosen source (primary to secondary, the selected swatches or the
    /// selected cycle), or null with a status message when the source has nothing to offer.
    /// </summary>
    IReadOnlyList<uint>? GradientColors();

    /// <summary>Starts a flow guide at (x, y), or carries the last one on from there when <paramref name="continueLast"/> is set.</summary>
    void BeginFlowStroke(int x, int y, bool continueLast);

    /// <summary>Adds (x, y) to the flow guide being drawn.</summary>
    void ExtendFlowStroke(int x, int y);

    /// <summary>Starts a wind bone at (x, y) (its base), or carries the last one on when <paramref name="continueLast"/> is set.</summary>
    void BeginBoneStroke(int x, int y, bool continueLast);

    /// <summary>Adds (x, y) to the wind bone being drawn.</summary>
    void ExtendBoneStroke(int x, int y);

    /// <summary>Renders the text tool's text and floats it at (x, y), ready to drag and place.</summary>
    void PlaceText(int x, int y);

    /// <summary>The active cel changed inside <paramref name="region"/> (null = anywhere).</summary>
    void Invalidate(RectI? region);

    /// <summary>
    /// Starts recording the active cel for one undo step. Until <see cref="Commit"/> or <see cref="CancelStroke"/>,
    /// <see cref="PaintOptions"/> carries the recorder, so raster operations on the active cel are recorded.
    /// </summary>
    StrokeRecorder BeginStroke();

    /// <summary>Ends the stroke and records an undo entry if the active cel changed.</summary>
    void Commit(string name);

    /// <summary>Ends the stroke and puts back the cel as it was before it.</summary>
    void CancelStroke();

    void LiftSelection();
    void MoveFloating(int dx, int dy);
    void CommitFloating();
}

internal static class DirtyRegion
{
    /// <summary><paramref name="rect"/> plus its mirror images when Mirror X/Y is on.</summary>
    public static RectI WithMirrors(RectI rect, in PaintOptions options, int width, int height)
    {
        var result = rect;
        var mirroredX = rect with { X = width - rect.Right };
        var mirroredY = rect with { Y = height - rect.Bottom };
        if (options.MirrorX) result = result.Union(mirroredX);
        if (options.MirrorY) result = result.Union(mirroredY);
        if (options.MirrorX && options.MirrorY) result = result.Union(mirroredX with { Y = mirroredY.Y });
        return result;
    }
}

public interface ITool
{
    ToolKind Kind { get; }
    string Name { get; }

    /// <summary>Whether the tool changes the active cel (and so needs a visible layer).</summary>
    bool Edits { get; }

    void OnDown(IToolContext ctx, ToolInput input);
    void OnMove(IToolContext ctx, ToolInput input);
    void OnUp(IToolContext ctx, ToolInput input);

    /// <summary>Ends any operation in progress: finished strokes are kept, unfinished previews are dropped.</summary>
    void End(IToolContext ctx);
}
