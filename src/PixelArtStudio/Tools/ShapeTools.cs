using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tools;

/// <summary>
/// Drag-to-draw shape, committed on release; Shift constrains. The shape is drawn straight into the cel through the
/// stroke recorder: each move restores only the tiles the last drawing touched and draws again, so it stays fast
/// on big canvases. Ending without a release puts the cel back.
/// </summary>
public abstract class ShapeTool : ITool
{
    private StrokeRecorder? _recorder;
    private int _x0, _y0, _x1, _y1;
    private uint _color;
    private RectI? _lastBounds;

    public abstract ToolKind Kind { get; }
    public abstract string Name { get; }
    public bool Edits => true;

    protected abstract void Draw(PixelBuffer target, int x0, int y0, int x1, int y1, uint color, IToolContext ctx);

    protected virtual (int X, int Y) Constrain(int x0, int y0, int x1, int y1) => Raster.ConstrainSquare(x0, y0, x1, y1);

    /// <summary>The area <see cref="Draw"/> can change for this drag, used to redraw the canvas.</summary>
    protected virtual RectI DrawBounds(IToolContext ctx, int x0, int y0, int x1, int y1)
    {
        var options = ctx.PaintOptions;
        var cel = ctx.ActiveCel;
        return DirtyRegion.WithMirrors(RectI.FromPoints(x0, y0, x1, y1).Inflate(options.BrushSize), options, cel.Width, cel.Height);
    }

    public void OnDown(IToolContext ctx, ToolInput input)
    {
        (_x0, _y0, _x1, _y1) = (input.X, input.Y, input.X, input.Y);
        _color = ctx.ColorFor(input.Button);
        _recorder = ctx.BeginStroke();
        _lastBounds = null;
        Redraw(ctx);
    }

    public void OnMove(IToolContext ctx, ToolInput input)
    {
        if (_recorder == null) return;
        var end = input.Shift ? Constrain(_x0, _y0, input.X, input.Y) : (input.X, input.Y);
        if (end == (_x1, _y1)) return;
        (_x1, _y1) = end;
        Redraw(ctx);
    }

    public void OnUp(IToolContext ctx, ToolInput input)
    {
        if (_recorder == null) return;
        OnMove(ctx, input);
        _recorder = null;
        ctx.Commit(Name);
        OnStrokeEnded();
    }

    public void End(IToolContext ctx)
    {
        if (_recorder == null) return;
        _recorder = null;
        ctx.CancelStroke();
        ctx.Invalidate(_lastBounds);
        OnStrokeEnded();
    }

    /// <summary>Called when a drag is committed or cancelled.</summary>
    protected virtual void OnStrokeEnded() { }

    private void Redraw(IToolContext ctx)
    {
        _recorder!.Restore();
        Draw(ctx.ActiveCel, _x0, _y0, _x1, _y1, _color, ctx);
        var bounds = DrawBounds(ctx, _x0, _y0, _x1, _y1);
        var dirty = _lastBounds is { } previous ? previous.Union(bounds) : bounds;
        _lastBounds = bounds;
        ctx.Invalidate(dirty);
    }
}

public sealed class LineTool : ShapeTool
{
    public override ToolKind Kind => ToolKind.Line;
    public override string Name => "Line";

    protected override void Draw(PixelBuffer target, int x0, int y0, int x1, int y1, uint color, IToolContext ctx) =>
        Raster.Line(target, x0, y0, x1, y1, color, ctx.PaintOptions);

    protected override (int X, int Y) Constrain(int x0, int y0, int x1, int y1) => Raster.ConstrainLine(x0, y0, x1, y1);
}

public sealed class RectangleTool : ShapeTool
{
    public override ToolKind Kind => ToolKind.Rectangle;
    public override string Name => "Rectangle";

    protected override void Draw(PixelBuffer target, int x0, int y0, int x1, int y1, uint color, IToolContext ctx) =>
        Raster.Rectangle(target, x0, y0, x1, y1, color, ctx.ShapeFilled, ctx.PaintOptions);
}

/// <summary>
/// Drag to paint a gradient through the colours of the chosen source. It never mixes colours, so over a colour
/// cycle's slots it paints them in order, ready to animate. Previewed while dragging like the shapes.
/// </summary>
public sealed class GradientTool : ShapeTool
{
    private IReadOnlyList<uint>? _colors;
    private RectI? _painted;

    public override ToolKind Kind => ToolKind.Gradient;
    public override string Name => "Gradient";

    protected override (int X, int Y) Constrain(int x0, int y0, int x1, int y1) => Raster.ConstrainLine(x0, y0, x1, y1);

    protected override void Draw(PixelBuffer target, int x0, int y0, int x1, int y1, uint color, IToolContext ctx)
    {
        _colors ??= ctx.GradientColors();
        _painted = _colors == null ? null : Gradient.Fill(target, _colors, x0, y0, x1, y1, ctx.GradientOptions, ctx.PaintOptions.Recorder);
    }

    protected override RectI DrawBounds(IToolContext ctx, int x0, int y0, int x1, int y1) => _painted ?? default;

    protected override void OnStrokeEnded() => _colors = null;
}

/// <summary>Click to float the text tool's text at the pointer; drag it into place and press Enter.</summary>
public sealed class TextTool : ITool
{
    public ToolKind Kind => ToolKind.Text;
    public string Name => "Text";
    public bool Edits => true;

    public void OnDown(IToolContext ctx, ToolInput input) => ctx.PlaceText(input.X, input.Y);
    public void OnMove(IToolContext ctx, ToolInput input) { }
    public void OnUp(IToolContext ctx, ToolInput input) { }
    public void End(IToolContext ctx) { }
}

public sealed class EllipseTool : ShapeTool
{
    public override ToolKind Kind => ToolKind.Ellipse;
    public override string Name => "Ellipse";

    protected override void Draw(PixelBuffer target, int x0, int y0, int x1, int y1, uint color, IToolContext ctx) =>
        Raster.Ellipse(target, x0, y0, x1, y1, color, ctx.ShapeFilled, ctx.PaintOptions);
}
